using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ReviewTool.Core.Standards;

public sealed class StandardsMapFile
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("note")]
    public string Note { get; set; } = string.Empty;

    [JsonPropertyName("rules")]
    public List<string>? Rules { get; set; }

    [JsonPropertyName("standards")]
    public Dictionary<string, MappedStandardEntry> Standards { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class MappedStandardEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("issued")]
    public string? Issued { get; set; }

    [JsonPropertyName("implemented")]
    public string? Implemented { get; set; }

    [JsonPropertyName("replaces")]
    public string? Replaces { get; set; }

    [JsonPropertyName("local_pdf")]
    public string? LocalPdf { get; set; }

    [JsonPropertyName("pdf_url")]
    public string? PdfUrl { get; set; }

    [JsonPropertyName("pdf_backup_url")]
    public string? PdfBackupUrl { get; set; }

    [JsonPropertyName("html_toc")]
    public string? HtmlToc { get; set; }

    [JsonPropertyName("html_backup")]
    public string? HtmlBackup { get; set; }

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("clauses")]
    public Dictionary<string, MappedClauseEntry> Clauses { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class MappedClauseEntry
{
    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("pdf_page")]
    public int? PdfPage { get; set; }

    [JsonPropertyName("table_page")]
    public int? TablePage { get; set; }

    [JsonPropertyName("html")]
    public string? Html { get; set; }
}

public sealed class StandardJumpResolution
{
    public bool FoundStandard { get; set; }
    public string NormalizedCode { get; set; } = string.Empty;
    public string NormalizedClause { get; set; } = string.Empty;
    public bool FoundClause { get; set; }
    public int PdfPage { get; set; } = 1;
    public string? LocalPdfPath { get; set; }
    public string? LocalPdfTargetUrl { get; set; }
    public string? OnlinePdfUrl { get; set; }
    public string? OnlineBackupPdfUrl { get; set; }
    public string? OnlineHtmlClauseUrl { get; set; }
    public string? OnlineHtmlTocUrl { get; set; }
    public string? OnlineHtmlTextFallbackUrl { get; set; }
    public string? OnlineBackupHtmlUrl { get; set; }
    public string? PrimaryOnlineUrl { get; set; }
    public bool IsFallbackJump { get; set; }
    public string? FallbackNotice { get; set; }
    public MappedStandardEntry? Standard { get; set; }
    public MappedClauseEntry? Clause { get; set; }
}

/// <summary>
/// 精确规范跳转查表服务：严格按照 StandardsMap.json 归一化后查表，绝不搜索、绝不猜 URL。
/// </summary>
public sealed class StandardsMapService
{
    private static readonly Regex StdCodeExtractRegex = new(
        @"(?<prefix>GB/?T?|JGJ/?T?|CJJ/?T?|CECS|DB\d+/?T?)\s*[—\-－]?\s*(?<num>\d{3,6})(?:\s*[—\-－]\s*(?<year>\d{2,4}))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ClauseExtractRegex = new(
        @"(?:第\s*)?(?<clause>\d+(?:\.\d+){1,2})(?:\s*[章节条款])?|表\s*(?<tableClause>\d+(?:\.\d+){1,2})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string _mapPath;

    public StandardsMapService(string? mapPath = null)
    {
        _mapPath = ResolveMapPath(mapPath);
    }

    public StandardsMapFile LoadMap()
    {
        if (!File.Exists(_mapPath))
            return new StandardsMapFile();

        var json = File.ReadAllText(_mapPath);
        return JsonSerializer.Deserialize<StandardsMapFile>(json) ?? new StandardsMapFile();
    }

    /// <summary>
    /// 归一化标准号：去掉《》、空格、全角横杠，统一成如 GB55037-2022 的格式。
    /// </summary>
    public static string NormalizeStandardCode(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return string.Empty;

        var cleaned = rawInput!
            .Replace("《", " ")
            .Replace("》", " ")
            .Replace("—", "-")
            .Replace("－", "-")
            .Trim();

        var m = StdCodeExtractRegex.Match(cleaned);
        if (!m.Success)
            return Regex.Replace(cleaned, @"\s+", string.Empty).ToUpperInvariant();

        var prefix = Regex.Replace(m.Groups["prefix"].Value, @"\s+", string.Empty).ToUpperInvariant();
        var num = m.Groups["num"].Value.Trim();
        var year = m.Groups["year"].Value.Trim();
        return string.IsNullOrEmpty(year) ? $"{prefix}{num}" : $"{prefix}{num}-{year}";
    }

    /// <summary>
    /// 从引用文本中提取条文号（如 "第 6.5.1 条" -> "6.5.1"，"表 5.1.1" -> "5.1.1"）。
    /// </summary>
    public static string ExtractClauseNumber(string? rawRef)
    {
        if (string.IsNullOrWhiteSpace(rawRef))
            return string.Empty;

        // 先去掉标准号本身，避免把年份或标准数字误认成条文号
        var stripped = StdCodeExtractRegex.Replace(rawRef!, " ");
        var m = ClauseExtractRegex.Match(stripped);
        if (!m.Success)
            return string.Empty;

        if (m.Groups["tableClause"].Success && !string.IsNullOrEmpty(m.Groups["tableClause"].Value))
            return m.Groups["tableClause"].Value.Trim();
        return m.Groups["clause"].Value.Trim();
    }

    public StandardJumpResolution Resolve(string rawStandardRef, string? explicitClause = null, string? localDir = null)
    {
        var normCode = NormalizeStandardCode(rawStandardRef);
        var rawClause = !string.IsNullOrWhiteSpace(explicitClause)
            ? ExtractClauseNumber(explicitClause)
            : ExtractClauseNumber(rawStandardRef);

        var map = LoadMap();
        if (string.IsNullOrEmpty(normCode) || !map.Standards.TryGetValue(normCode, out var std))
        {
            return new StandardJumpResolution
            {
                FoundStandard = false,
                NormalizedCode = normCode,
                NormalizedClause = rawClause,
                FallbackNotice = "未配置跳转地址",
            };
        }

        // 条文号查表：先按章（如 6.5）定位，再按具体条（如 6.5.1 / 6.5.5）精确覆盖
        MappedClauseEntry? clauseEntry = null;
        string matchedClauseKey = rawClause;
        string chapterKey = string.Empty;
        if (!string.IsNullOrEmpty(rawClause))
        {
            var parts = rawClause.Split('.');
            if (parts.Length >= 2)
                chapterKey = $"{parts[0]}.{parts[1]}";

            MappedClauseEntry? chapterEntry = !string.IsNullOrEmpty(chapterKey) && std.Clauses.TryGetValue(chapterKey, out var ch) ? ch : null;
            MappedClauseEntry? exactEntry = std.Clauses.TryGetValue(rawClause, out var ex) ? ex : null;

            if (exactEntry is not null && chapterEntry is not null)
            {
                clauseEntry = new MappedClauseEntry
                {
                    Label = exactEntry.Label ?? chapterEntry.Label,
                    PdfPage = exactEntry.PdfPage ?? chapterEntry.PdfPage,
                    TablePage = exactEntry.TablePage ?? chapterEntry.TablePage,
                    Html = !string.IsNullOrWhiteSpace(exactEntry.Html) ? exactEntry.Html : chapterEntry.Html,
                };
            }
            else if (exactEntry is not null)
            {
                clauseEntry = exactEntry;
            }
            else if (chapterEntry is not null)
            {
                clauseEntry = chapterEntry;
                matchedClauseKey = chapterKey;
            }
        }

        int? exactPdfPage = clauseEntry?.PdfPage;
        bool hasExactPdfPage = exactPdfPage.HasValue && exactPdfPage.Value > 0;
        int pdfPage = hasExactPdfPage ? exactPdfPage!.Value : 1;
        bool foundClause = clauseEntry is not null && (hasExactPdfPage || !string.IsNullOrWhiteSpace(clauseEntry.Html));

        // 构造 PDF 锚点：有精确 pdf_page 用 #page=N；无精确页码但有条文号时，使用 #search=条文号 让阅读器定位
        string pdfAnchor = hasExactPdfPage
            ? $"#page={pdfPage}"
            : (!string.IsNullOrEmpty(rawClause) ? $"#search={Uri.EscapeDataString(rawClause)}" : "#page=1");

        // 1. 本地规范库 PDF（严格按映射表 local_pdf 文件名匹配；支持分号分隔的多目录，如 用户目录;插件StandardsCache）
        string? localPdfPath = null;
        string? localPdfUrl = null;
        if (!string.IsNullOrWhiteSpace(std.LocalPdf) && !string.IsNullOrWhiteSpace(localDir))
        {
            foreach (var candidateDir in localDir!.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmedDir = candidateDir.Trim();
                if (string.IsNullOrEmpty(trimmedDir) || !Directory.Exists(trimmedDir))
                    continue;

                var exactLocal = Path.Combine(trimmedDir, std.LocalPdf);
                if (File.Exists(exactLocal))
                {
                    localPdfPath = exactLocal;
                    break;
                }

                localPdfPath = Directory.EnumerateFiles(trimmedDir, std.LocalPdf!, SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(localPdfPath))
                    break;
            }

            if (!string.IsNullOrEmpty(localPdfPath))
            {
                localPdfUrl = new Uri(localPdfPath).AbsoluteUri + pdfAnchor;
            }
        }

        // 2. 在线 PDF 直链 + #page= 或 #search=
        string? onlinePdfUrl = !string.IsNullOrWhiteSpace(std.PdfUrl)
            ? $"{std.PdfUrl!.Trim()}{pdfAnchor}"
            : null;
        string? backupPdfUrl = !string.IsNullOrWhiteSpace(std.PdfBackupUrl)
            ? $"{std.PdfBackupUrl!.Trim()}{pdfAnchor}"
            : null;

        // 3. HTML 单章地址 -> 4. HTML 总目录 / HTML 单页 #:~:text= 兜底
        string? htmlClauseUrl = clauseEntry?.Html;
        string? htmlTocUrl = std.HtmlToc;
        string? htmlTextFallbackUrl = !string.IsNullOrWhiteSpace(htmlTocUrl) && !string.IsNullOrEmpty(rawClause)
            ? $"{htmlTocUrl!.Split('#')[0]}#:~:text={Uri.EscapeDataString(rawClause)}"
            : null;

        // 通用优先级：
        // 第1级：若有精确 pdf_page -> PDF#page= > HTML单章
        // 第1级：若无精确 pdf_page 但有 HTML单章 -> HTML单章
        // 第2级兜底：PDF#search= > HTML单页#:~:text= > HTML总目录
        string? primaryOnlineUrl;
        bool isFallback = false;
        if (hasExactPdfPage)
        {
            primaryOnlineUrl = onlinePdfUrl ?? htmlClauseUrl ?? htmlTocUrl;
        }
        else if (!string.IsNullOrWhiteSpace(htmlClauseUrl))
        {
            primaryOnlineUrl = htmlClauseUrl;
        }
        else
        {
            isFallback = true;
            primaryOnlineUrl = onlinePdfUrl ?? htmlTextFallbackUrl ?? htmlTocUrl;
        }

        string? notice = null;
        if (!string.IsNullOrEmpty(rawClause) && !hasExactPdfPage && string.IsNullOrWhiteSpace(htmlClauseUrl))
        {
            var chapHint = !string.IsNullOrEmpty(chapterKey) ? chapterKey : rawClause;
            notice = onlinePdfUrl is not null
                ? $"未配置精确页码，已使用兜底 #search={rawClause}"
                : $"未精确定位，已在目录/全文中定位第 {chapHint} 章";
        }

        return new StandardJumpResolution
        {
            FoundStandard = true,
            NormalizedCode = normCode,
            NormalizedClause = matchedClauseKey,
            FoundClause = foundClause,
            PdfPage = pdfPage,
            LocalPdfPath = localPdfPath,
            LocalPdfTargetUrl = localPdfUrl,
            OnlinePdfUrl = onlinePdfUrl,
            OnlineBackupPdfUrl = backupPdfUrl,
            OnlineHtmlClauseUrl = htmlClauseUrl,
            OnlineHtmlTocUrl = htmlTocUrl,
            OnlineHtmlTextFallbackUrl = htmlTextFallbackUrl,
            OnlineBackupHtmlUrl = std.HtmlBackup,
            PrimaryOnlineUrl = primaryOnlineUrl,
            IsFallbackJump = isFallback,
            FallbackNotice = notice,
            Standard = std,
            Clause = clauseEntry,
        };
    }

    public void SaveStandardToMap(string normalizedCode, MappedStandardEntry entry)
    {
        var map = LoadMap();
        map.Standards[normalizedCode] = entry;
        map.Version = DateTime.Now.ToString("yyyy-MM-dd");
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        var dir = Path.GetDirectoryName(_mapPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(_mapPath, JsonSerializer.Serialize(map, options));
    }

    /// <summary>
    /// 第 3 级通用自动入库：按数据源路由检索标准并解析章节链接，生成标准 JSON 条目（不写死任何标准号）。
    /// </summary>
    public async Task<(bool Success, string NormalizedCode, MappedStandardEntry? Entry, string Message)> AutoIngestStandardAsync(
        string rawStandardRef,
        string? sourceConfigPath = null,
        CancellationToken ct = default)
    {
        var normCode = NormalizeStandardCode(rawStandardRef);
        if (string.IsNullOrEmpty(normCode))
            return (false, string.Empty, null, "无法识别的标准编号格式。");

        using var mgr = new StandardSourceManager(sourceConfigPath);
        var resp = await mgr.SearchAsync(normCode, ct).ConfigureAwait(false);
        if (resp.Records.Count == 0)
        {
            // 若带年份未命中（如 GB50016-2014），尝试去掉年份再精确检索一次
            var noYear = normCode.Split('-')[0];
            if (!string.Equals(noYear, normCode, StringComparison.OrdinalIgnoreCase))
                resp = await mgr.SearchAsync(noYear, ct).ConfigureAwait(false);
        }

        if (resp.Records.Count == 0)
        {
            var reason = resp.Notices.Count > 0 ? string.Join("；", resp.Notices) : "未在数据源中检索到该标准";
            return (false, normCode, null, reason);
        }

        // GB55xxx 强制规范优先采用非 openstd 的工程建设源记录
        StandardRecord? best = resp.Records.FirstOrDefault(r =>
            StandardCacheService.NormalizeCodeKey(r.Code).Contains(StandardCacheService.NormalizeCodeKey(normCode.Split('-')[0])))
            ?? resp.Records[0];

        var entry = new MappedStandardEntry
        {
            Name = string.IsNullOrWhiteSpace(best.Title) ? normCode : best.Title,
            Issued = string.IsNullOrWhiteSpace(best.PublishDate) ? null : best.PublishDate,
            Implemented = string.IsNullOrWhiteSpace(best.ImplementDate) ? null : best.ImplementDate,
            LocalPdf = $"{normCode}.pdf",
            PdfUrl = string.IsNullOrWhiteSpace(best.PdfUrl) ? null : best.PdfUrl,
            HtmlToc = string.IsNullOrWhiteSpace(best.OnlineUrl) ? null : best.OnlineUrl,
            Note = $"自动入库自：{best.SourceName}",
        };

        // 若抓取到总目录页（如 gf.cabr-fire.com/list-xxxx.htm），自动解析章节 article-xxxxx.htm 映射
        if (!string.IsNullOrWhiteSpace(entry.HtmlToc) &&
            entry.HtmlToc!.IndexOf("list-", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            try
            {
                var html = await mgr.FetchStringAsync(entry.HtmlToc!, ct).ConfigureAwait(false);
                var linkRegex = new Regex(
                    @"<a[^>]+href=[""'](?<href>article-\d+\.htm)[""'][^>]*>(?<text>[\s\S]*?)</a>",
                    RegexOptions.IgnoreCase);
                var chapRegex = new Regex(@"^(?<chap>\d+(?:\.\d+){1,2})\s+(?<title>.+)$");
                foreach (Match m in linkRegex.Matches(html))
                {
                    var href = m.Groups["href"].Value.Trim();
                    var text = WebUtility.HtmlDecode(Regex.Replace(m.Groups["text"].Value, @"<[^>]+>", " "));
                    text = Regex.Replace(text, @"\s+", " ").Trim();
                    var cm = chapRegex.Match(text);
                    if (!cm.Success)
                        continue;

                    var chapKey = cm.Groups["chap"].Value.Trim();
                    if (!entry.Clauses.ContainsKey(chapKey))
                    {
                        var absUrl = Uri.TryCreate(new Uri(entry.HtmlToc!), href, out var u) ? u.ToString() : href;
                        entry.Clauses[chapKey] = new MappedClauseEntry
                        {
                            Html = absUrl,
                            Label = text,
                        };
                    }
                }
            }
            catch
            {
                // 章节解析失败时仍保留 html_toc 总目录兜底
            }
        }

        return (true, normCode, entry, $"已从 [{best.SourceName}] 解析 {entry.Clauses.Count} 个章节。");
    }

    private static string ResolveMapPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath!;

        var asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        var direct = Path.Combine(asmDir, "StandardsMap.json");
        if (File.Exists(direct))
            return direct;

        var parent = Path.GetFullPath(Path.Combine(asmDir, "..", "StandardsMap.json"));
        if (File.Exists(parent))
            return parent;

        return direct;
    }
}
