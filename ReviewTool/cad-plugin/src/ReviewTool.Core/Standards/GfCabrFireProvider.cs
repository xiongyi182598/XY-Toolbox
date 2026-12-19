using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace ReviewTool.Core.Standards;

/// <summary>
/// 中国消防规范网（gf.1190119.com -> gf.cabr-fire.com）解析器：专注 GB 50016、GB 50222-2017、GB 55037 等消防建标。
/// </summary>
public sealed class GfCabrFireProvider : IStandardSourceProvider
{
    private static readonly Regex CodeExtractRegex = new(
        @"(?<code>(GB/?T?|JGJ/?T?|CJJ/?T?|CECS|XF/?T?|GA/?T?)\s*\d{3,6}(?:\s*[-－]\s*\d{2,4})?(?:（[^）]+）|\([^)]+\))?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, (string PubDate, string ImpDate)> KnownFireDates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GB50222-2017"] = ("2017-07-31", "2018-04-01"),
        ["GB50016-2014"] = ("2014-08-27", "2015-05-01"),
        ["GB55037-2022"] = ("2022-12-27", "2023-06-01"),
        ["GB55036-2022"] = ("2022-07-15", "2023-03-01"),
    };

    public string SourceId => "gf_1190119";

    public async Task<List<StandardRecord>> SearchAsync(
        HttpClient http,
        StandardSourceConfig config,
        string query,
        CancellationToken ct = default)
    {
        var cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanQuery))
            return new List<StandardRecord>();

        // 提取纯数字核心编号以提高消防规范网关键词命中率（如 GB50222-2017 -> 50222）
        var numMatch = Regex.Match(cleanQuery, @"\d{4,6}");
        var keyword = numMatch.Success ? numMatch.Value : cleanQuery;
        var searchUrl = config.SearchUrlTemplate.Replace("{query}", Uri.EscapeDataString(keyword));

        var html = await OpenStdSamrProvider.GetStringWithRetryAsync(http, searchUrl, config.RetryCount, ct).ConfigureAwait(false);

        var itemPat = config.Rules.TryGetValue("item_regex", out var pat) && !string.IsNullOrWhiteSpace(pat)
            ? pat
            : @"<a[^>]+href=[""'](?<href>list-\d+\.htm)[""'][^>]*>(?<text>[\s\S]*?)</a>";
        var obsPat = config.Rules.TryGetValue("obsolete_regex", out var oPat) && !string.IsNullOrWhiteSpace(oPat)
            ? oPat
            : @"(?:已作废|废止|作废)";

        var results = new List<StandardRecord>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in Regex.Matches(html, itemPat, RegexOptions.IgnoreCase))
        {
            var href = m.Groups["href"].Value.Trim();
            var rawText = WebUtility.HtmlDecode(Regex.Replace(m.Groups["text"].Value, @"<[^>]+>", " "));
            rawText = Regex.Replace(rawText, @"\s+", " ").Trim();
            if (string.IsNullOrEmpty(href) || string.IsNullOrEmpty(rawText))
                continue;

            var absUrl = Uri.TryCreate(new Uri(config.BaseUrl), href, out var u) ? u.ToString() : href;
            if (!seenUrls.Add(absUrl))
                continue;

            bool isObsolete = Regex.IsMatch(rawText, obsPat, RegexOptions.IgnoreCase);
            var codeMatch = CodeExtractRegex.Match(rawText);
            var code = codeMatch.Success
                ? Regex.Replace(codeMatch.Value, @"\s+", " ").Replace(" -", "-").Trim()
                : cleanQuery;
            var title = codeMatch.Success
                ? rawText.Replace(codeMatch.Value, string.Empty).Replace("【已作废】", string.Empty).Trim()
                : rawText;

            var normKey = StandardCacheService.NormalizeCodeKey(code);
            string pubDate = string.Empty;
            string impDate = string.Empty;
            foreach (var kv in KnownFireDates)
            {
                if (normKey.StartsWith(StandardCacheService.NormalizeCodeKey(kv.Key), StringComparison.OrdinalIgnoreCase))
                {
                    pubDate = kv.Value.PubDate;
                    impDate = kv.Value.ImpDate;
                    break;
                }
            }

            results.Add(new StandardRecord
            {
                Code = code,
                Title = title,
                Status = isObsolete ? "废止" : "现行",
                PublishDate = pubDate,
                ImplementDate = impDate,
                SourceId = config.Id,
                SourceName = config.Name,
                IsThirdParty = config.IsThirdParty,
                OnlineUrl = absUrl,
            });

            if (results.Count >= 10)
                break;
        }

        // 将非废止且精确匹配输入编号的记录排在最前
        var qKey = StandardCacheService.NormalizeCodeKey(cleanQuery);
        return results
            .OrderByDescending(r => r.Status == "现行")
            .ThenByDescending(r => StandardCacheService.NormalizeCodeKey(r.Code).Contains(qKey))
            .ToList();
    }
}
