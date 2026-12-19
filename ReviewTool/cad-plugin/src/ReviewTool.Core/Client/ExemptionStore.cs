using System.Text.Json;
using ReviewTool.Core.Contracts;

namespace ReviewTool.Core.Client;

/// <summary>
/// 本地误报豁免持久化存储：记录用户点击“忽略此项”的构件与几何哈希，
/// 下次审图自动过滤，若后续图元发生位移或改字则自动失效重审。
/// </summary>
public sealed class ExemptionStore
{
    private readonly string _storePath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public ExemptionStore(string? storePath = null)
    {
        if (!string.IsNullOrWhiteSpace(storePath))
        {
            _storePath = storePath!;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(appData, "XY_ReviewTool");
            Directory.CreateDirectory(dir);
            _storePath = Path.Combine(dir, "exemptions.json");
        }
    }

    public List<ExemptionRecord> LoadForDocument(string docId)
    {
        var all = LoadAll();
        return all.Where(r => string.Equals(r.ProjectId, docId, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public void AddExemption(string docId, ReviewIssue issue, IReadOnlyDictionary<string, string> hashesByUid, string reason = "用户确认忽略")
    {
        var all = LoadAll();
        foreach (var uid in issue.TargetUids)
        {
            if (!hashesByUid.TryGetValue(uid, out var hash))
                continue;

            all.RemoveAll(r => r.ProjectId == docId && r.RuleId == issue.RuleId && r.TargetUid == uid);
            all.Add(new ExemptionRecord
            {
                ExemptionId = "ex-" + Guid.NewGuid().ToString("N").Substring(0, 10),
                ProjectId = docId,
                RuleId = issue.RuleId,
                TargetUid = uid,
                GeometryHash = hash,
                Reason = reason,
            });
        }
        SaveAll(all);
    }

    private List<ExemptionRecord> LoadAll()
    {
        try
        {
            if (!File.Exists(_storePath))
                return new List<ExemptionRecord>();
            var json = File.ReadAllText(_storePath);
            return JsonSerializer.Deserialize<List<ExemptionRecord>>(json) ?? new List<ExemptionRecord>();
        }
        catch
        {
            return new List<ExemptionRecord>();
        }
    }

    private void SaveAll(List<ExemptionRecord> records)
    {
        var dir = Path.GetDirectoryName(_storePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(_storePath, JsonSerializer.Serialize(records, _jsonOptions));
    }
}
