using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace ReviewTool.Core.Standards;

public interface IStandardSourceProvider
{
    string SourceId { get; }

    Task<List<StandardRecord>> SearchAsync(
        HttpClient http,
        StandardSourceConfig config,
        string query,
        CancellationToken ct = default);
}

/// <summary>
/// 国家标准全文公开系统（openstd.samr.gov.cn）官方源解析器。
/// </summary>
public sealed class OpenStdSamrProvider : IStandardSourceProvider
{
    private static readonly Regex RowAnchorRegex = new(
        @"showInfo\('(?<id>[^']+)'\);\s*""[^>]*>(?<code>[^<]+)</a>.*?onclick=""showInfo\('\k<id>'\);""[^>]*>(?<title>[^<]+)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public string SourceId => "openstd_samr";

    public async Task<List<StandardRecord>> SearchAsync(
        HttpClient http,
        StandardSourceConfig config,
        string query,
        CancellationToken ct = default)
    {
        var cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanQuery))
            return new List<StandardRecord>();

        var searchUrl = config.SearchUrlTemplate.Replace("{query}", Uri.EscapeDataString(cleanQuery));
        var listHtml = await GetStringWithRetryAsync(http, searchUrl, config.RetryCount, ct).ConfigureAwait(false);

        var results = new List<StandardRecord>();
        var matches = RowAnchorRegex.Matches(listHtml);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in matches)
        {
            var hcno = m.Groups["id"].Value.Trim();
            if (string.IsNullOrEmpty(hcno) || !seenIds.Add(hcno))
                continue;

            var code = WebUtility.HtmlDecode(m.Groups["code"].Value).Trim();
            var title = WebUtility.HtmlDecode(m.Groups["title"].Value).Trim();
            var detailUrl = string.IsNullOrWhiteSpace(config.DetailUrlTemplate)
                ? searchUrl
                : config.DetailUrlTemplate.Replace("{id}", Uri.EscapeDataString(hcno));

            var record = new StandardRecord
            {
                Code = code,
                Title = title,
                SourceId = config.Id,
                SourceName = config.Name,
                IsThirdParty = config.IsThirdParty,
                OnlineUrl = detailUrl,
            };

            // 仅对前 3 条匹配结果抓取详情页以补充现行状态、发布日期和实施日期
            if (results.Count < 3 && !string.IsNullOrWhiteSpace(config.DetailUrlTemplate))
            {
                await PopulateDetailAsync(http, config, detailUrl, record, ct).ConfigureAwait(false);
            }

            results.Add(record);
            if (results.Count >= 10)
                break;
        }

        return results;
    }

    internal static async Task PopulateDetailAsync(
        HttpClient http,
        StandardSourceConfig config,
        string detailUrl,
        StandardRecord record,
        CancellationToken ct)
    {
        try
        {
            var html = await GetStringWithRetryAsync(http, detailUrl, config.RetryCount, ct).ConfigureAwait(false);
            ParseDetailHtml(html, config, record);
        }
        catch
        {
            // 详情页抓取失败时保留列表页基础信息，不阻断主流程
        }
    }

    internal static void ParseDetailHtml(string html, StandardSourceConfig config, StandardRecord record)
    {
        if (string.IsNullOrEmpty(html))
            return;

        if (config.Rules.TryGetValue("publish_date_regex", out var pubPat) && !string.IsNullOrWhiteSpace(pubPat))
        {
            var pm = Regex.Match(html, pubPat, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (pm.Success)
                record.PublishDate = pm.Groups[1].Value.Trim();
        }

        if (config.Rules.TryGetValue("implement_date_regex", out var impPat) && !string.IsNullOrWhiteSpace(impPat))
        {
            var im = Regex.Match(html, impPat, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (im.Success)
                record.ImplementDate = im.Groups[1].Value.Trim();
        }

        if (config.Rules.TryGetValue("status_regex", out var stPat) && !string.IsNullOrWhiteSpace(stPat))
        {
            var sm = Regex.Match(html, stPat, RegexOptions.IgnoreCase);
            if (sm.Success)
                record.Status = sm.Groups[1].Value.Trim();
        }

        if (!config.RequiresLoginForDownload &&
            config.Rules.TryGetValue("pdf_url_regex", out var pdfPat) &&
            !string.IsNullOrWhiteSpace(pdfPat))
        {
            var pdfMatch = Regex.Match(html, pdfPat, RegexOptions.IgnoreCase);
            if (pdfMatch.Success)
            {
                var rawHref = pdfMatch.Groups[1].Value.Trim();
                if (Uri.TryCreate(new Uri(config.BaseUrl), rawHref, out var absUri))
                    record.PdfUrl = absUri.ToString();
            }
        }
    }

    internal static async Task<string> GetStringWithRetryAsync(
        HttpClient http,
        string url,
        int retryCount,
        CancellationToken ct)
    {
        int attempts = Math.Max(1, retryCount + 1);
        Exception? lastErr = null;
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) XYToolbox-ReviewTool/1.0");
                using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (i < attempts - 1)
            {
                lastErr = ex;
                await Task.Delay(350 * (i + 1), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }
        throw lastErr ?? new HttpRequestException($"请求失败：{url}");
    }
}
