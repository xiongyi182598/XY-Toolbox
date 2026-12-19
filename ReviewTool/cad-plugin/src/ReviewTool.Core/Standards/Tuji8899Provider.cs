using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace ReviewTool.Core.Standards;

/// <summary>
/// 图集规范大全（tuji8899.com）备用源解析器：按标准号段索引检索并提供详情/下载入口。
/// </summary>
public sealed class Tuji8899Provider : IStandardSourceProvider
{
    public string SourceId => "tuji8899";

    public async Task<List<StandardRecord>> SearchAsync(
        HttpClient http,
        StandardSourceConfig config,
        string query,
        CancellationToken ct = default)
    {
        var cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanQuery))
            return new List<StandardRecord>();

        var normQuery = StandardCacheService.NormalizeCodeKey(cleanQuery);
        var numMatch = Regex.Match(cleanQuery, @"\d{4,6}");
        var coreNum = numMatch.Success ? numMatch.Value : cleanQuery;

        var html = await OpenStdSamrProvider.GetStringWithRetryAsync(http, config.SearchUrlTemplate, config.RetryCount, ct).ConfigureAwait(false);
        var itemPat = config.Rules.TryGetValue("item_regex", out var pat) && !string.IsNullOrWhiteSpace(pat)
            ? pat
            : @"<a[^>]+href=[""'](?<href>https?://[^""']*tuji8899\.com/post/\d+\.html)[""'][^>]*>(?<text>[^<]+)</a>";

        var results = new List<StandardRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in Regex.Matches(html, itemPat, RegexOptions.IgnoreCase))
        {
            var href = m.Groups["href"].Value.Trim();
            var text = WebUtility.HtmlDecode(m.Groups["text"].Value).Trim();
            if (string.IsNullOrEmpty(href) || string.IsNullOrEmpty(text))
                continue;

            var normText = StandardCacheService.NormalizeCodeKey(text);
            if (!normText.Contains(normQuery) && !text.Contains(coreNum))
                continue;

            if (!seen.Add(href))
                continue;

            var parts = text.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
            var code = parts.Length > 0 ? parts[0].Trim() : cleanQuery;
            var title = parts.Length > 1 ? parts[1].Trim() : text;

            var record = new StandardRecord
            {
                Code = code,
                Title = title,
                Status = "现行",
                SourceId = config.Id,
                SourceName = config.Name,
                IsThirdParty = config.IsThirdParty,
                OnlineUrl = href,
            };

            results.Add(record);
            if (results.Count >= 8)
                break;
        }

        return results;
    }
}
