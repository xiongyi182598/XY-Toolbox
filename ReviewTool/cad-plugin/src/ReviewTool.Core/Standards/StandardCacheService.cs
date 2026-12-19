using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReviewTool.Core.Standards;

/// <summary>
/// 规范本地缓存与元数据索引服务（支持断网离线检索与 PDF 文件头校验）。
/// </summary>
public sealed class StandardCacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _sync = new();
    private readonly string _cacheDir;
    private readonly string _indexPath;

    public StandardCacheService(string? cacheDir = null)
    {
        _cacheDir = ResolveCacheDir(cacheDir);
        Directory.CreateDirectory(_cacheDir);
        _indexPath = Path.Combine(_cacheDir, "standards_cache_index.json");
    }

    public string CacheDirectory => _cacheDir;

    public static string NormalizeCodeKey(string code) =>
        Regex.Replace(code ?? string.Empty, @"[\s\-－_/]", string.Empty).ToUpperInvariant();

    public List<StandardRecord> LoadAll()
    {
        lock (_sync)
        {
            if (!File.Exists(_indexPath))
                return new List<StandardRecord>();
            try
            {
                var json = File.ReadAllText(_indexPath);
                return JsonSerializer.Deserialize<List<StandardRecord>>(json, JsonOptions) ?? new List<StandardRecord>();
            }
            catch
            {
                return new List<StandardRecord>();
            }
        }
    }

    public List<StandardRecord> SearchOffline(string query)
    {
        var all = LoadAll();
        var clean = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean))
            return all;

        var normQuery = NormalizeCodeKey(clean);
        return all
            .Where(r =>
                NormalizeCodeKey(r.Code).Contains(normQuery) ||
                (!string.IsNullOrWhiteSpace(r.Title) && r.Title.IndexOf(clean, StringComparison.OrdinalIgnoreCase) >= 0))
            .ToList();
    }

    public void UpsertRecord(StandardRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Code))
            return;

        lock (_sync)
        {
            var list = LoadAll();
            var key = NormalizeCodeKey(record.Code);
            var existing = list.FirstOrDefault(r => NormalizeCodeKey(r.Code) == key);
            if (existing is null)
            {
                list.Add(record);
            }
            else
            {
                existing.Title = string.IsNullOrWhiteSpace(record.Title) ? existing.Title : record.Title;
                existing.Status = record.Status != "未知" ? record.Status : existing.Status;
                existing.PublishDate = string.IsNullOrWhiteSpace(record.PublishDate) ? existing.PublishDate : record.PublishDate;
                existing.ImplementDate = string.IsNullOrWhiteSpace(record.ImplementDate) ? existing.ImplementDate : record.ImplementDate;
                existing.SourceId = string.IsNullOrWhiteSpace(record.SourceId) ? existing.SourceId : record.SourceId;
                existing.SourceName = string.IsNullOrWhiteSpace(record.SourceName) ? existing.SourceName : record.SourceName;
                existing.IsThirdParty = record.IsThirdParty;
                existing.OnlineUrl = string.IsNullOrWhiteSpace(record.OnlineUrl) ? existing.OnlineUrl : record.OnlineUrl;
                existing.PdfUrl = string.IsNullOrWhiteSpace(record.PdfUrl) ? existing.PdfUrl : record.PdfUrl;
                if (!string.IsNullOrWhiteSpace(record.LocalPdfPath) && File.Exists(record.LocalPdfPath))
                {
                    existing.LocalPdfPath = record.LocalPdfPath;
                    existing.DownloadedAt = record.DownloadedAt;
                }
            }

            File.WriteAllText(_indexPath, JsonSerializer.Serialize(list, JsonOptions));
        }
    }

    public void EnrichWithCache(StandardRecord record)
    {
        var key = NormalizeCodeKey(record.Code);
        var cached = LoadAll().FirstOrDefault(r => NormalizeCodeKey(r.Code) == key);
        if (cached is null)
            return;

        if (string.IsNullOrWhiteSpace(record.LocalPdfPath) && cached.HasLocalPdf)
        {
            record.LocalPdfPath = cached.LocalPdfPath;
            record.DownloadedAt = cached.DownloadedAt;
        }
    }

    public async Task<string> DownloadAndCachePdfAsync(
        HttpClient http,
        StandardRecord record,
        int retryCount,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(record.PdfUrl))
            throw new InvalidOperationException("当前规范未提供可直接下载的 PDF 链接，请使用在线阅读跳转。");

        Directory.CreateDirectory(_cacheDir);
        var safeFileName = MakeSafeFileName(record.Code, record.Title) + ".pdf";
        var finalPath = Path.Combine(_cacheDir, safeFileName);
        var tmpPath = finalPath + ".tmp";

        Exception? lastErr = null;
        int attempts = Math.Max(1, retryCount + 1);
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                using var resp = await http.GetAsync(record.PdfUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await netStream.CopyToAsync(fs, 81920, ct).ConfigureAwait(false);
                }

                if (!IsValidPdfFile(tmpPath))
                    throw new InvalidOperationException("下载内容不是有效的 PDF 文件（可能需要登录或图形验证码）。");

                if (File.Exists(finalPath))
                    File.Delete(finalPath);
                File.Move(tmpPath, finalPath);

                record.LocalPdfPath = finalPath;
                record.DownloadedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                UpsertRecord(record);
                return finalPath;
            }
            catch (Exception ex) when (i < attempts - 1)
            {
                lastErr = ex;
                TryDelete(tmpPath);
                await Task.Delay(400 * (i + 1), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lastErr = ex;
                TryDelete(tmpPath);
            }
        }

        throw new InvalidOperationException($"PDF 下载失败（已重试 {attempts} 次）：{lastErr?.Message}", lastErr);
    }

    private static bool IsValidPdfFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 128)
                return false;
            var header = new byte[5];
            using var fs = File.OpenRead(path);
            int read = fs.Read(header, 0, 5);
            return read == 5 && header[0] == '%' && header[1] == 'P' && header[2] == 'D' && header[3] == 'F' && header[4] == '-';
        }
        catch
        {
            return false;
        }
    }

    private static string MakeSafeFileName(string code, string title)
    {
        var raw = string.IsNullOrWhiteSpace(title) ? code : $"{code}_{title}";
        foreach (var ch in Path.GetInvalidFileNameChars())
            raw = raw.Replace(ch, '_');
        raw = raw.Replace('/', '_').Replace('\\', '_').Trim();
        return raw.Length > 80 ? raw.Substring(0, 80) : raw;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static string ResolveCacheDir(string? configuredDir)
    {
        if (!string.IsNullOrWhiteSpace(configuredDir))
            return configuredDir.Trim();

        var asmDir = Path.GetDirectoryName(typeof(StandardCacheService).Assembly.Location) ?? AppContext.BaseDirectory;
        var pluginCache = Path.Combine(asmDir, "StandardsCache");
        if (Directory.Exists(pluginCache) || File.Exists(Path.Combine(asmDir, "standard_sources.json")))
            return pluginCache;

        var parentCache = Path.GetFullPath(Path.Combine(asmDir, "..", "StandardsCache"));
        if (Directory.Exists(parentCache) || File.Exists(Path.GetFullPath(Path.Combine(asmDir, "..", "standard_sources.json"))))
            return parentCache;

        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var stdDirCfg = Path.Combine(localApp, "XY_ReviewTool", "standards_dir.txt");
        if (File.Exists(stdDirCfg))
        {
            var userDir = File.ReadAllText(stdDirCfg).Trim();
            if (!string.IsNullOrWhiteSpace(userDir) && Directory.Exists(userDir))
                return Path.Combine(userDir, "StandardsCache");
        }

        return Path.Combine(localApp, "XY_ReviewTool", "standards_cache");
    }
}
