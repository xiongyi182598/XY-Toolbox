using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReviewTool.Core.Contracts;

namespace ReviewTool.Core.Client;

public sealed class LlmConfigView
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = "https://apihub.agnes-ai.com/v1";

    [JsonPropertyName("model")]
    public string Model { get; set; } = "agnes-3.0-flash";

    [JsonPropertyName("has_api_key")]
    public bool HasApiKey { get; set; }

    [JsonPropertyName("api_key_masked")]
    public string ApiKeyMasked { get; set; } = string.Empty;

    [JsonPropertyName("config_path")]
    public string ConfigPath { get; set; } = string.Empty;
}

public sealed class LlmConfigUpdateRequest
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = "https://apihub.agnes-ai.com/v1";

    [JsonPropertyName("api_key")]
    public string? ApiKey { get; set; }

    [JsonPropertyName("model")]
    public string Model { get; set; } = "agnes-3.0-flash";
}

public sealed class LlmTestResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;
}

/// <summary>
/// 与 review-engine FastAPI 服务通信的轻量客户端。
/// </summary>
public sealed class ReviewEngineClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = null,
        WriteIndented = false,
    };

    public ReviewEngineClient(string baseUrl = "http://127.0.0.1:8765")
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(180),
        };
    }

    public async Task<bool> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync("health", ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ReviewResult> ReviewAsync(
        DrawingSnapshot snapshot,
        IEnumerable<ExemptionRecord>? exemptions = null,
        CancellationToken ct = default)
    {
        var payload = new ReviewRequestPayload
        {
            Snapshot = snapshot,
            Exemptions = exemptions?.ToList() ?? new List<ExemptionRecord>(),
        };

        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("v1/review", content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<ReviewResult>(body, _jsonOptions)
               ?? throw new InvalidOperationException("审查引擎返回空响应。");
    }

    public async Task UpsertProjectSnapshotAsync(
        string projectId,
        DrawingSnapshot snapshot,
        CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(snapshot, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"v1/projects/{Uri.EscapeDataString(projectId)}/snapshots", content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<ReviewResult> ReviewProjectSessionAsync(
        string projectId,
        string? profileId = null,
        IEnumerable<ExemptionRecord>? exemptions = null,
        CancellationToken ct = default)
    {
        var payload = new
        {
            profile_id = profileId,
            exemptions = exemptions?.ToList() ?? new List<ExemptionRecord>(),
        };
        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"v1/projects/{Uri.EscapeDataString(projectId)}/review", content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<ReviewResult>(body, _jsonOptions)
               ?? throw new InvalidOperationException("跨文件审查引擎返回空响应。");
    }

    public async Task ClearProjectSessionAsync(string projectId, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"v1/projects/{Uri.EscapeDataString(projectId)}", ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<LlmConfigView> GetLlmConfigAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync("v1/llm-config", ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<LlmConfigView>(body, _jsonOptions) ?? new LlmConfigView();
    }

    public async Task<LlmConfigView> SaveLlmConfigAsync(LlmConfigUpdateRequest req, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(req, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("v1/llm-config", content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<LlmConfigView>(body, _jsonOptions) ?? new LlmConfigView();
    }

    public async Task<LlmTestResponse> TestLlmConfigAsync(LlmConfigUpdateRequest req, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(req, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("v1/llm-config/test", content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<LlmTestResponse>(body, _jsonOptions) ?? new LlmTestResponse();
    }

    public async Task<StandardLookupResult> LookupStandardAsync(string standardRef, string issueContext = "", CancellationToken ct = default)
    {
        var payload = new { standard_ref = standardRef, issue_context = issueContext };
        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("v1/standard-lookup", content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<StandardLookupResult>(body, _jsonOptions) ?? new StandardLookupResult();
    }

    public void Dispose() => _http.Dispose();
}

public sealed class StandardLookupResult
{
    [JsonPropertyName("standard_ref")]
    public string StandardRef { get; set; } = string.Empty;

    [JsonPropertyName("standard_code")]
    public string StandardCode { get; set; } = string.Empty;

    [JsonPropertyName("clause_hint")]
    public string ClauseHint { get; set; } = string.Empty;

    [JsonPropertyName("standard_title")]
    public string StandardTitle { get; set; } = string.Empty;

    [JsonPropertyName("status_note")]
    public string StatusNote { get; set; } = string.Empty;

    [JsonPropertyName("clause_text")]
    public string ClauseText { get; set; } = string.Empty;

    [JsonPropertyName("related_clauses")]
    public string RelatedClauses { get; set; } = string.Empty;

    [JsonPropertyName("openstd_url")]
    public string OpenStdUrl { get; set; } = string.Empty;

    [JsonPropertyName("search_url")]
    public string SearchUrl { get; set; } = string.Empty;

    [JsonPropertyName("from_ai")]
    public bool FromAi { get; set; }
}
