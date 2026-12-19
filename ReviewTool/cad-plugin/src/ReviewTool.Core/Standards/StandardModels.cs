using System.Text.Json.Serialization;

namespace ReviewTool.Core.Standards;

public sealed class StandardSourcesConfigFile
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("cache_dir")]
    public string CacheDir { get; set; } = string.Empty;

    [JsonPropertyName("known_pdf_urls")]
    public Dictionary<string, string> KnownPdfUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("sources")]
    public List<StandardSourceConfig> Sources { get; set; } = new();
}

public sealed class StandardSourceConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("priority")]
    public int Priority { get; set; } = 100;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("is_third_party")]
    public bool IsThirdParty { get; set; }

    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = string.Empty;

    [JsonPropertyName("search_url_template")]
    public string SearchUrlTemplate { get; set; } = string.Empty;

    [JsonPropertyName("detail_url_template")]
    public string DetailUrlTemplate { get; set; } = string.Empty;

    [JsonPropertyName("timeout_seconds")]
    public int TimeoutSeconds { get; set; } = 15;

    [JsonPropertyName("retry_count")]
    public int RetryCount { get; set; } = 2;

    [JsonPropertyName("requires_login_for_download")]
    public bool RequiresLoginForDownload { get; set; }

    [JsonPropertyName("rules")]
    public Dictionary<string, string> Rules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class StandardRecord
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = "未知";

    [JsonPropertyName("publish_date")]
    public string PublishDate { get; set; } = string.Empty;

    [JsonPropertyName("implement_date")]
    public string ImplementDate { get; set; } = string.Empty;

    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = string.Empty;

    [JsonPropertyName("source_name")]
    public string SourceName { get; set; } = string.Empty;

    [JsonPropertyName("is_third_party")]
    public bool IsThirdParty { get; set; }

    [JsonPropertyName("online_url")]
    public string OnlineUrl { get; set; } = string.Empty;

    [JsonPropertyName("pdf_url")]
    public string PdfUrl { get; set; } = string.Empty;

    [JsonPropertyName("local_pdf_path")]
    public string LocalPdfPath { get; set; } = string.Empty;

    [JsonPropertyName("downloaded_at")]
    public string DownloadedAt { get; set; } = string.Empty;

    [JsonIgnore]
    public bool HasLocalPdf => !string.IsNullOrWhiteSpace(LocalPdfPath) && File.Exists(LocalPdfPath);
}

public sealed class StandardSearchResponse
{
    public List<StandardRecord> Records { get; set; } = new();
    public string UsedSourceName { get; set; } = string.Empty;
    public bool IsFromCache { get; set; }
    public List<string> Notices { get; set; } = new();
}
