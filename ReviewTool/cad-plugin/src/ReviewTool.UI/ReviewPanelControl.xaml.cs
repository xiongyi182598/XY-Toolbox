using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ReviewTool.Abstractions;
using ReviewTool.Core.Client;
using ReviewTool.Core.Contracts;
using ReviewTool.Core.Export;

namespace ReviewTool.UI;

public partial class ReviewPanelControl : UserControl
{
    private const int MaxDisplayItems = 300;

    private readonly ICadHostAdapter _cad;
    private readonly ReviewEngineClient _client = new();
    private readonly ExemptionStore _exemptionStore = new();
    private List<ReviewIssue> _activeIssues = new();
    private Dictionary<string, string> _lastEntityHashes = new();
    private string _lastDocId = string.Empty;
    private string _lastDocName = string.Empty;
    private readonly Dictionary<string, string> _crossFileDocPaths = new(StringComparer.OrdinalIgnoreCase);
    private int _exemptedCount;
    private bool _suppressSelectionFocus;

    public ReviewPanelControl(ICadHostAdapter cad)
    {
        InitializeComponent();
        _cad = cad;
        RuleFilterCombo.Items.Add(new ComboBoxItem { Content = "全部问题 (0)", Tag = string.Empty });
        RuleFilterCombo.SelectedIndex = 0;
        SuggestionCopyHelper.Attach(this);
    }

    public Task TriggerReviewAsync() => ExecuteReviewAsync();

    private async void OnRunReviewClick(object sender, RoutedEventArgs e)
    {
        await ExecuteReviewAsync();
    }

    private async Task ExecuteReviewAsync()
    {
        RunReviewBtn.IsEnabled = false;
        StatusText.Text = "正在检测本地审查内核...";
        try
        {
            var (ready, msg) = await ReviewEngineLauncher.EnsureRunningAsync(_client);
            if (!ready)
            {
                StatusText.Text = msg;
                MessageBox.Show(msg, "审图助手", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            StatusText.Text = "正在提取图纸并执行审查...";
            var profileId = (ProfileCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            var snapshot = _cad.ExtractActiveDocument(profileId);
            _lastDocId = snapshot.DocId;
            _lastDocName = snapshot.DocName;
            _lastEntityHashes = snapshot.Entities.ToDictionary(e => e.Uid, e => e.GeometryHash);

            var exemptions = _exemptionStore.LoadForDocument(snapshot.DocId);
            var result = await _client.ReviewAsync(snapshot, exemptions);

            _exemptedCount = result.Summary.ExemptedCount;
            _activeIssues = result.Issues
                .Where(i => !i.IsExempted)
                .OrderBy(i => SeverityRank(i.Severity))
                .ToList();

            RebuildFilterOptions();
            RefreshIssueList();

            StatusText.Text = $"审查完成（耗时 {result.ElapsedMs:F0} ms，抽取 {snapshot.Entities.Count} 个图元，识别图幅 {snapshot.Sheets.Count} 张）";
        }
        catch (Exception ex)
        {
            StatusText.Text = "审查失败：" + ex.Message;
            MessageBox.Show(ex.Message, "审图助手", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            RunReviewBtn.IsEnabled = true;
            CrossFileReviewBtn.IsEnabled = true;
        }
    }

    private async void OnCrossFileReviewClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择需要跨文件联合审查的 DWG 图纸（支持多选）",
            Filter = "AutoCAD 图纸 (*.dwg)|*.dwg",
            Multiselect = true,
        };
        var activePath = _cad.GetActiveDocumentPath();
        if (!string.IsNullOrWhiteSpace(activePath))
        {
            var dir = Path.GetDirectoryName(activePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0)
            return;

        RunReviewBtn.IsEnabled = false;
        CrossFileReviewBtn.IsEnabled = false;
        StatusText.Text = "正在检测本地审查内核...";
        var projectId = "proj-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            var (ready, msg) = await ReviewEngineLauncher.EnsureRunningAsync(_client);
            if (!ready)
            {
                StatusText.Text = msg;
                MessageBox.Show(msg, "跨文件审图", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var profileId = (ProfileCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            _crossFileDocPaths.Clear();
            int totalFiles = dlg.FileNames.Length;
            int totalEntities = 0;
            int totalSheets = 0;

            for (int idx = 0; idx < totalFiles; idx++)
            {
                var filePath = dlg.FileNames[idx];
                var fileName = Path.GetFileName(filePath);
                StatusText.Text = $"正在抽取并上传 ({idx + 1}/{totalFiles})：{fileName}...";
                var snapshot = _cad.ExtractFromFile(filePath, profileId);
                _crossFileDocPaths[snapshot.DocId] = filePath;
                totalEntities += snapshot.Entities.Count;
                totalSheets += snapshot.Sheets.Count;
                await _client.UpsertProjectSnapshotAsync(projectId, snapshot);
            }

            StatusText.Text = $"正在执行 {totalFiles} 个文件的跨图联合审查...";
            var result = await _client.ReviewProjectSessionAsync(projectId, profileId);

            _lastDocId = projectId;
            _lastDocName = $"跨文件联合审图_{totalFiles}个文件";
            _lastEntityHashes = new Dictionary<string, string>();
            _exemptedCount = result.Summary.ExemptedCount;
            _activeIssues = result.Issues
                .Where(i => !i.IsExempted)
                .OrderBy(i => SeverityRank(i.Severity))
                .ToList();

            RebuildFilterOptions();
            RefreshIssueList();

            StatusText.Text = $"跨文件审查完成（{totalFiles} 个文件，耗时 {result.ElapsedMs:F0} ms，共 {totalEntities} 图元 / {totalSheets} 图幅）";
        }
        catch (Exception ex)
        {
            StatusText.Text = "跨文件审查失败：" + ex.Message;
            MessageBox.Show(ex.Message, "跨文件审图", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            try { await _client.ClearProjectSessionAsync(projectId); } catch { }
            RunReviewBtn.IsEnabled = true;
            CrossFileReviewBtn.IsEnabled = true;
        }
    }

    private void RebuildFilterOptions()
    {
        var previousRule = (RuleFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        RuleFilterCombo.SelectionChanged -= OnRuleFilterChanged;
        RuleFilterCombo.Items.Clear();

        RuleFilterCombo.Items.Add(new ComboBoxItem
        {
            Content = $"全部问题 ({_activeIssues.Count})",
            Tag = string.Empty,
        });

        int restoreIndex = 0;
        foreach (var grp in _activeIssues.GroupBy(i => i.RuleId).OrderBy(g => g.Min(x => SeverityRank(x.Severity))).ThenBy(g => g.Key))
        {
            var sample = grp.First();
            var idx = RuleFilterCombo.Items.Add(new ComboBoxItem
            {
                Content = $"[{grp.Key}] {sample.Title} ({grp.Count()})",
                Tag = grp.Key,
            });
            if (grp.Key == previousRule)
                restoreIndex = idx;
        }

        RuleFilterCombo.SelectedIndex = restoreIndex;
        RuleFilterCombo.SelectionChanged += OnRuleFilterChanged;
    }

    private List<ReviewIssue> GetFilteredIssues()
    {
        var selectedRule = (RuleFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        return string.IsNullOrEmpty(selectedRule)
            ? _activeIssues
            : _activeIssues.Where(i => i.RuleId == selectedRule).ToList();
    }

    private void RefreshIssueList()
    {
        var filtered = GetFilteredIssues();

        int errCount = _activeIssues.Count(i => i.Severity == "error");
        int warnCount = _activeIssues.Count(i => i.Severity == "warning");
        int infoCount = _activeIssues.Count(i => i.Severity == "info");

        SummaryText.Text = $"错误: {errCount}  |  警告: {warnCount}  |  提示: {infoCount}  |  已忽略: {_exemptedCount}";

        IssueList.ItemsSource = filtered
            .Take(MaxDisplayItems)
            .Select(i => new IssueViewItem(i))
            .ToList();
        SuggestionCopyHelper.Attach(this);
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var issuesToExport = GetFilteredIssues();
        if (issuesToExport.Count == 0)
        {
            MessageBox.Show("当前列表暂无可导出的问题，请先点击“开始审图”。", "导出审图表格", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var safeDocName = string.IsNullOrWhiteSpace(_lastDocName)
            ? "施工图"
            : Path.GetFileNameWithoutExtension(_lastDocName);
        foreach (var ch in Path.GetInvalidFileNameChars())
            safeDocName = safeDocName.Replace(ch, '_');

        var dlg = new SaveFileDialog
        {
            Title = "导出审图问题清单",
            Filter = "Excel 表格 (*.xlsx)|*.xlsx|CSV 表格（Excel/WPS通用） (*.csv)|*.csv",
            DefaultExt = ".xlsx",
            FileName = $"{safeDocName}_审图问题清单_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
        };
        if (dlg.ShowDialog() != true)
            return;

        try
        {
            IssueSpreadsheetExporter.Export(dlg.FileName, issuesToExport, _lastDocName);
            StatusText.Text = $"已导出 {issuesToExport.Count} 条问题至：{dlg.FileName}";
            if (MessageBox.Show(
                    $"已成功导出 {issuesToExport.Count} 条问题至：\n{dlg.FileName}\n\n是否立即打开查看？",
                    "导出成功",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information) == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("导出表格失败：" + ex.Message, "导出审图表格", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRuleFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshIssueList();
    }

    private void OnAnchorButtonPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _suppressSelectionFocus = true;
    }

    private void OnAnchorJumpClick(object sender, RoutedEventArgs e)
    {
        _suppressSelectionFocus = false;
        if (sender is not FrameworkElement { DataContext: AnchorViewItem anchor })
            return;
        if (anchor.BBox is not { Length: 4 } box)
            return;

        try
        {
            var uids = string.IsNullOrWhiteSpace(anchor.Uid) ? null : new[] { anchor.Uid! };
            _cad.FocusAndHighlight(new[] { box }, uids);
            StatusText.Text = $"已跳转定位：{anchor.DisplayText}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "定位失败：" + ex.Message;
        }
    }

    private void OnStandardLookupClick(object sender, RoutedEventArgs e)
    {
        _suppressSelectionFocus = false;
        if (sender is not FrameworkElement { DataContext: StandardLinkViewItem link })
            return;

        try
        {
            var dlg = new StandardReferenceWindow(_client, link.StandardRef, link.IssueContext);
            dlg.Owner = Window.GetWindow(this);
            dlg.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开规范条文溯源失败：" + ex.Message, "规范查阅", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnIssueSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionFocus)
        {
            _suppressSelectionFocus = false;
            return;
        }
        if (IssueList.SelectedItem is not IssueViewItem item)
            return;

        try
        {
            if (item.Issue.DocId is { } targetDocId &&
                !string.IsNullOrWhiteSpace(targetDocId) &&
                _crossFileDocPaths.TryGetValue(targetDocId, out var targetPath))
            {
                if (!_cad.TryActivateDocument(targetPath))
                {
                    StatusText.Text = $"该问题位于 [{item.Issue.DocName ?? Path.GetFileName(targetPath)}]，请先在 CAD 中打开该图纸后定位";
                    return;
                }
            }
            _cad.FocusAndHighlight(item.Issue.HighlightBBoxes, item.Issue.TargetUids);
        }
        catch (Exception ex)
        {
            StatusText.Text = "定位失败：" + ex.Message;
        }
    }

    private void OnFixSelectedClick(object sender, RoutedEventArgs e)
    {
        if (IssueList.SelectedItem is not IssueViewItem item)
            return;

        ExecuteFixesForIssues(new[] { item.Issue });
    }

    private void OnFixBatchClick(object sender, RoutedEventArgs e)
    {
        var selectedRule = (RuleFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (string.IsNullOrEmpty(selectedRule) && IssueList.SelectedItem is IssueViewItem item)
            selectedRule = item.Issue.RuleId;

        if (string.IsNullOrEmpty(selectedRule))
        {
            MessageBox.Show("请先在上方筛选框选择要批量处理的规则，或选中一条具体问题。", "审图助手");
            return;
        }

        var targets = _activeIssues
            .Where(i => i.RuleId == selectedRule && i.FixActions.Any(a => a.ActionType != "manual_guide"))
            .ToList();

        if (targets.Count == 0)
        {
            MessageBox.Show($"规则 [{selectedRule}] 当前没有可自动修复的项目。", "审图助手");
            return;
        }

        if (MessageBox.Show(
                $"确定批量修复全部 [{selectedRule}] 共 {targets.Count} 处问题吗？（支持单次 Ctrl+Z 撤回）",
                "批量原位修复确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        ExecuteFixesForIssues(targets);
    }

    private void OnExemptSelectedClick(object sender, RoutedEventArgs e)
    {
        if (IssueList.SelectedItem is not IssueViewItem item)
            return;

        if (!string.IsNullOrEmpty(_lastDocId))
            _exemptionStore.AddExemption(_lastDocId, item.Issue, _lastEntityHashes);

        _activeIssues.RemoveAll(i => i.IssueId == item.Issue.IssueId);
        _exemptedCount++;
        _cad.ClearHighlights();
        RebuildFilterOptions();
        RefreshIssueList();
        StatusText.Text = $"已忽略 [{item.Issue.RuleId}]（下次复审自动跳过，若图元修改将重新检测）";
    }

    private void ExecuteFixesForIssues(IReadOnlyList<ReviewIssue> targetIssues)
    {
        var actions = targetIssues
            .SelectMany(i => i.FixActions)
            .Where(a => a.ActionType != "manual_guide")
            .ToList();

        if (actions.Count == 0)
        {
            MessageBox.Show("当前问题暂无自动修复指令，请按提示人工处理。", "审图助手");
            return;
        }

        var summary = _cad.ExecuteFixes(actions);
        _cad.ClearHighlights();

        if (summary.AppliedCount > 0)
        {
            var fixedIds = new HashSet<string>(targetIssues.Select(i => i.IssueId));
            _activeIssues.RemoveAll(i => fixedIds.Contains(i.IssueId));
            RebuildFilterOptions();
            RefreshIssueList();
        }

        var reasonTip = summary.Messages.Count > 0 ? $"（{summary.Messages[0]}）" : string.Empty;
        StatusText.Text = $"修复完成：成功 {summary.AppliedCount}，锁定跳过 {summary.SkippedLockedCount}，缺失 {summary.SkippedMissingCount}{reasonTip}";
    }

    private void OnClearHighlightClick(object sender, RoutedEventArgs e) => _cad.ClearHighlights();

    private static int SeverityRank(string severity) => severity switch
    {
        "error" => 0,
        "warning" => 1,
        _ => 2,
    };

    private sealed class IssueViewItem
    {
        public IssueViewItem(ReviewIssue issue)
        {
            Issue = issue;
            ExtraInfo = BuildExtraInfo(issue);
            StandardLinks = BuildStandardLinks(issue);
            Anchors = BuildAnchors(issue);
        }

        public ReviewIssue Issue { get; }
        public string HeaderLine => string.IsNullOrWhiteSpace(Issue.DocName)
            ? $"[{Issue.RuleId}] {Issue.Title}"
            : $"[{Issue.RuleId}] {Issue.Title}（{Issue.DocName}）";
        public string Description => Issue.Description;
        public string ExtraInfo { get; }
        public Visibility ExtraInfoVisibility => string.IsNullOrEmpty(ExtraInfo) ? Visibility.Collapsed : Visibility.Visible;
        public List<StandardLinkViewItem> StandardLinks { get; }
        public Visibility StandardLinksVisibility => StandardLinks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<AnchorViewItem> Anchors { get; }
        public Visibility AnchorsVisibility => Anchors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private static string BuildExtraInfo(ReviewIssue issue)
        {
            var parts = new List<string>();
            if (issue.Suggestion is { } suggestion && !string.IsNullOrWhiteSpace(suggestion))
                parts.Add("整改建议：" + suggestion.Trim());
            if (issue.CodeReference is { } codeRef && !string.IsNullOrWhiteSpace(codeRef))
                parts.Add("参考规范：" + codeRef.Trim());
            return string.Join(" ｜ ", parts);
        }

        private static List<StandardLinkViewItem> BuildStandardLinks(ReviewIssue issue)
        {
            var list = new List<StandardLinkViewItem>();
            if (issue.CodeReference is not { } raw || string.IsNullOrWhiteSpace(raw))
                return list;

            var parts = raw.Split(new[] { '；', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                var trimmed = part.Trim();
                if (trimmed.Length < 4)
                    continue;
                var shortText = trimmed.Length > 44 ? trimmed.Substring(0, 44) + "..." : trimmed;
                list.Add(new StandardLinkViewItem(
                    trimmed,
                    $"📖 查阅外部规范条文：{shortText}",
                    $"点击打开规范《{trimmed}》条文说明与外部权威出处（支持国家标准网及本地规范PDF）",
                    $"{issue.Title} — {issue.Description}"));
            }
            return list;
        }

        private static List<AnchorViewItem> BuildAnchors(ReviewIssue issue)
        {
            var list = new List<AnchorViewItem>();
            // 单处错误点击卡片本身即可跳转，仅当存在 >=2 处涉及/对照条文时才显示分条定位按钮，避免冗余
            if (issue.HighlightBBoxes.Count < 2 && issue.SourceAnchors.Count < 2)
                return list;

            if (issue.SourceAnchors.Count >= 2)
            {
                foreach (var a in issue.SourceAnchors)
                {
                    if (a.BBox is not { Length: 4 } box)
                        continue;
                    var excerpt = a.Excerpt?.Trim() ?? string.Empty;
                    var shortExcerpt = excerpt.Length > 34 ? excerpt.Substring(0, 34) + "..." : excerpt;
                    var text = string.IsNullOrEmpty(shortExcerpt)
                        ? $"📍 对比位置：{a.Label}"
                        : $"📍 {a.Label}：{shortExcerpt}";
                    var tooltip = string.IsNullOrEmpty(excerpt)
                        ? $"点击在图纸中高亮定位 {a.Label}"
                        : $"点击单独定位至该处文字：\n{excerpt}";
                    list.Add(new AnchorViewItem(text, tooltip, a.Uid, box));
                }
                return list;
            }

            for (int idx = 0; idx < issue.HighlightBBoxes.Count && idx < 4; idx++)
            {
                var box = issue.HighlightBBoxes[idx];
                if (box.Length != 4)
                    continue;
                var uid = idx < issue.TargetUids.Count ? issue.TargetUids[idx] : issue.TargetUids.FirstOrDefault();
                list.Add(new AnchorViewItem($"📍 对比位置 {idx + 1}", "点击单独定位至该处图元", uid, box));
            }
            return list;
        }
    }

    private sealed class StandardLinkViewItem
    {
        public StandardLinkViewItem(string standardRef, string displayText, string tooltipText, string issueContext)
        {
            StandardRef = standardRef;
            DisplayText = displayText;
            TooltipText = tooltipText;
            IssueContext = issueContext;
        }

        public string StandardRef { get; }
        public string DisplayText { get; }
        public string TooltipText { get; }
        public string IssueContext { get; }
    }

    private sealed class AnchorViewItem
    {
        public AnchorViewItem(string displayText, string tooltipText, string? uid, double[] bbox)
        {
            DisplayText = displayText;
            TooltipText = tooltipText;
            Uid = uid;
            BBox = bbox;
        }

        public string DisplayText { get; }
        public string TooltipText { get; }
        public string? Uid { get; }
        public double[] BBox { get; }
    }
}
