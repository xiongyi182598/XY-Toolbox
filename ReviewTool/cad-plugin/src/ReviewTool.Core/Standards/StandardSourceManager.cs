using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace ReviewTool.Core.Standards;

/// <summary>
/// 多规范数据源统一调度器：按优先级自动故障切换，断网自动降级至本地缓存。
/// </summary>
public sealed class StandardSourceManager : IDisposable
{
    private readonly string _configPath;
    private readonly HttpClient _http;
    private readonly Dictionary<string, IStandardSourceProvider> _providers;
    private StandardCacheService _cache;

    static StandardSourceManager()
    {
#if NET47 || NET48
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        ServicePointManager.Expect100Continue = false;
#endif
    }

    public StandardSourceManager(string? configPath = null, string? cacheDirOverride = null)
    {
        _configPath = ResolveConfigPath(configPath);
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _providers = new Dictionary<string, IStandardSourceProvider>(StringComparer.OrdinalIgnoreCase)
        {
            ["openstd_samr"] = new OpenStdSamrProvider(),
            ["gf_1190119"] = new GfCabrFireProvider(),
            ["tuji8899"] = new Tuji8899Provider(),
        };
        var cfg = LoadConfig();
        _cache = new StandardCacheService(cacheDirOverride ?? cfg.CacheDir);
    }

    public StandardCacheService Cache => _cache;

    public StandardSourcesConfigFile LoadConfig()
    {
        if (!File.Exists(_configPath))
        {
            return new StandardSourcesConfigFile
            {
                Sources = new List<StandardSourceConfig>
                {
                    new()
                    {
                        Id = "openstd_samr",
                        Name = "国家标准全文公开系统",
                        Priority = 1,
                        Enabled = true,
                        IsThirdParty = false,
                        BaseUrl = "https://openstd.samr.gov.cn",
                        SearchUrlTemplate = "https://openstd.samr.gov.cn/bzgk/gb/std_list?p.p2={query}",
                        DetailUrlTemplate = "https://openstd.samr.gov.cn/bzgk/gb/newGbInfo?hcno={id}",
                        RequiresLoginForDownload = true,
                    },
                },
            };
        }

        var json = File.ReadAllText(_configPath);
        return JsonSerializer.Deserialize<StandardSourcesConfigFile>(json) ?? new StandardSourcesConfigFile();
    }

    public async Task<StandardSearchResponse> SearchAsync(string query, CancellationToken ct = default)
    {
        var cfg = LoadConfig();
        var response = new StandardSearchResponse();
        var normQuery = StandardsMapService.NormalizeStandardCode(query);
        bool skipOpenStd = normQuery.StartsWith("GB55", StringComparison.OrdinalIgnoreCase);

        var activeSources = cfg.Sources
            .Where(s => s.Enabled && _providers.ContainsKey(s.Id))
            .Where(s => !(skipOpenStd && string.Equals(s.Id, "openstd_samr", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.Priority)
            .ToList();

        foreach (var src in activeSources)
        {
            var provider = _providers[src.Id];
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, src.TimeoutSeconds)));

                var records = await provider.SearchAsync(_http, src, query, timeoutCts.Token).ConfigureAwait(false);
                if (records.Count > 0)
                {
                    foreach (var rec in records)
                    {
                        ApplyKnownPdfUrl(cfg, rec);
                        _cache.EnrichWithCache(rec);
                        _cache.UpsertRecord(rec);
                    }
                    response.Records = records;
                    response.UsedSourceName = src.Name;
                    if (src.IsThirdParty)
                    {
                        response.Notices.Add($"当前结果来自第三方网站（{src.Name}），正式使用前请核对官方版。");
                    }
                    return response;
                }

                response.Notices.Add($"[{src.Name}] 未检索到匹配标准（提示：住建部工程建设标准可能未收录于通用国标公开库）。");
            }
            catch (Exception ex)
            {
                response.Notices.Add($"[{src.Name}] 访问异常已跳过：{ex.Message}");
            }
        }

        var offlineHits = _cache.SearchOffline(query);
        if (offlineHits.Count > 0)
        {
            response.Records = offlineHits;
            response.UsedSourceName = "本地离线缓存";
            response.IsFromCache = true;
            response.Notices.Add("当前在线源未命中或处于离线状态，已返回本地缓存记录。");
        }

        return response;
    }

    private static void ApplyKnownPdfUrl(StandardSourcesConfigFile cfg, StandardRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.PdfUrl) || cfg.KnownPdfUrls.Count == 0)
            return;

        var normCode = StandardCacheService.NormalizeCodeKey(record.Code);
        foreach (var kv in cfg.KnownPdfUrls)
        {
            if (string.IsNullOrWhiteSpace(kv.Value))
                continue;
            var normKey = StandardCacheService.NormalizeCodeKey(kv.Key);
            if (!string.IsNullOrEmpty(normKey) && normCode.Contains(normKey))
            {
                record.PdfUrl = kv.Value.Trim();
                break;
            }
        }
    }

    public Task<string> FetchStringAsync(string url, CancellationToken ct = default) =>
        OpenStdSamrProvider.GetStringWithRetryAsync(_http, url, 1, ct);

    public async Task<bool> IsUrlReachableAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
                return true;

            using var getReq = new HttpRequestMessage(HttpMethod.Get, url);
            using var getResp = await _http.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            return getResp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public Task<string> DownloadDirectPdfAsync(StandardRecord record, CancellationToken ct = default) =>
        _cache.DownloadAndCachePdfAsync(_http, record, 1, ct);

    public Task<string> DownloadPdfAsync(StandardRecord record, CancellationToken ct = default)
    {
        var cfg = LoadConfig();
        ApplyKnownPdfUrl(cfg, record);
        var src = cfg.Sources.FirstOrDefault(s => string.Equals(s.Id, record.SourceId, StringComparison.OrdinalIgnoreCase));
        if (src is not null && src.RequiresLoginForDownload && string.IsNullOrWhiteSpace(record.PdfUrl))
        {
            throw new InvalidOperationException($"[{src.Name}] 下载全文需登录/验证码，请点击“在线阅读”前往官网查看。");
        }
        return _cache.DownloadAndCachePdfAsync(_http, record, src?.RetryCount ?? 1, ct);
    }

    private static string ResolveConfigPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath!;

        var asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        var direct = Path.Combine(asmDir, "standard_sources.json");
        if (File.Exists(direct))
            return direct;

        var parent = Path.GetFullPath(Path.Combine(asmDir, "..", "standard_sources.json"));
        if (File.Exists(parent))
            return parent;

        return direct;
    }

    public void Dispose() => _http.Dispose();
}
