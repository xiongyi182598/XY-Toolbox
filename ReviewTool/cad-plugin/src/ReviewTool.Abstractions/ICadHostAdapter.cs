using ReviewTool.Core.Contracts;

namespace ReviewTool.Abstractions;

/// <summary>
/// 宿主平台无关的图纸抽取、瞬态高亮与原位修复抽象接口，
/// 用于隔离 AutoCAD 各版本及中望/浩辰国产 CAD。
/// </summary>
public interface ICadHostAdapter
{
    string HostName { get; }

    /// <summary>
    /// 从当前激活文档抽取标准化 DrawingSnapshot。
    /// </summary>
    DrawingSnapshot ExtractActiveDocument(string? profileId = null);

    /// <summary>
    /// 从指定 DWG 文件路径抽取标准化 DrawingSnapshot（支持后台静默读取未打开图纸）。
    /// </summary>
    DrawingSnapshot ExtractFromFile(string dwgPath, string? profileId = null);

    /// <summary>
    /// 获取当前活动文档路径。
    /// </summary>
    string? GetActiveDocumentPath();

    /// <summary>
    /// 尝试切换到指定路径的已打开文档；若未打开则返回 false。
    /// </summary>
    bool TryActivateDocument(string dwgPath);

    /// <summary>
    /// 将视口定位到目标包围盒并使用瞬态图形高亮（不污染图纸数据库）。
    /// </summary>
    void FocusAndHighlight(IEnumerable<double[]> bboxes, IEnumerable<string>? targetUids = null);

    /// <summary>
    /// 清除所有审图瞬态高亮图形。
    /// </summary>
    void ClearHighlights();

    /// <summary>
    /// 在单次原子 Undo 事务组内执行一批修复动作，返回成功/跳过统计。
    /// </summary>
    FixExecutionSummary ExecuteFixes(IEnumerable<FixAction> actions);
}

public sealed class FixExecutionSummary
{
    public FixExecutionSummary(
        int appliedCount,
        int skippedLockedCount,
        int skippedMissingCount,
        IReadOnlyList<string> messages)
    {
        AppliedCount = appliedCount;
        SkippedLockedCount = skippedLockedCount;
        SkippedMissingCount = skippedMissingCount;
        Messages = messages;
    }

    public int AppliedCount { get; }
    public int SkippedLockedCount { get; }
    public int SkippedMissingCount { get; }
    public IReadOnlyList<string> Messages { get; }
}
