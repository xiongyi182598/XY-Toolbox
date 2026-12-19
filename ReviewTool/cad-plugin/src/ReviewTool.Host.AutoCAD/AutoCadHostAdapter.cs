using Autodesk.AutoCAD.ApplicationServices;
using ReviewTool.Abstractions;
using ReviewTool.Core.Contracts;

namespace ReviewTool.Host.AutoCAD;

/// <summary>
/// AutoCAD 宿主适配器聚合实现。
/// </summary>
public sealed class AutoCadHostAdapter : ICadHostAdapter
{
    private readonly AutoCadEntityExtractor _extractor = new();
    private readonly AutoCadHighlightService _highlighter = new();
    private readonly AutoCadFixExecutor _fixer = new();

    public string HostName => "AutoCAD";

    private static Document RequireActiveDocument() =>
        Application.DocumentManager.MdiActiveDocument
        ?? throw new InvalidOperationException("当前没有已打开的 AutoCAD 图纸文档。");

    public DrawingSnapshot ExtractActiveDocument(string? profileId = null) =>
        _extractor.Extract(RequireActiveDocument(), profileId);

    public DrawingSnapshot ExtractFromFile(string dwgPath, string? profileId = null) =>
        _extractor.ExtractFromFile(dwgPath, profileId);

    public string? GetActiveDocumentPath() =>
        Application.DocumentManager.MdiActiveDocument?.Name;

    public bool TryActivateDocument(string dwgPath)
    {
        if (string.IsNullOrWhiteSpace(dwgPath))
            return false;

        var targetFull = Path.GetFullPath(dwgPath);
        foreach (Document doc in Application.DocumentManager)
        {
            if (!string.IsNullOrWhiteSpace(doc.Name) &&
                string.Equals(Path.GetFullPath(doc.Name), targetFull, StringComparison.OrdinalIgnoreCase))
            {
                if (Application.DocumentManager.MdiActiveDocument != doc)
                    Application.DocumentManager.MdiActiveDocument = doc;
                return true;
            }
        }
        return false;
    }

    public void FocusAndHighlight(IEnumerable<double[]> bboxes, IEnumerable<string>? targetUids = null)
    {
        var targetLayout = ExtractTargetLayout(targetUids);
        _highlighter.FocusAndHighlight(RequireActiveDocument(), bboxes, targetLayout);
    }

    private static string? ExtractTargetLayout(IEnumerable<string>? targetUids)
    {
        if (targetUids is null)
            return null;

        foreach (var uid in targetUids)
        {
            if (string.IsNullOrWhiteSpace(uid))
                continue;
            var firstSep = uid.IndexOf(':');
            var lastSep = uid.LastIndexOf(':');
            if (firstSep >= 0 && lastSep > firstSep + 1)
                return uid.Substring(firstSep + 1, lastSep - firstSep - 1);
        }
        return null;
    }

    public void ClearHighlights() => _highlighter.Clear();

    public FixExecutionSummary ExecuteFixes(IEnumerable<FixAction> actions) =>
        _fixer.Execute(RequireActiveDocument(), actions);
}
