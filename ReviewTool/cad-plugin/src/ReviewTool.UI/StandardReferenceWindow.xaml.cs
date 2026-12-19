using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using ReviewTool.Core.Client;
using ReviewTool.Core.Standards;

namespace ReviewTool.UI;

public partial class StandardReferenceWindow : Window
{
    private static readonly string StandardsDirConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "XY_ReviewTool",
        "standards_dir.txt");

    private readonly ReviewEngineClient _client;
    private readonly string _standardRef;
    private readonly string _issueContext;
    private readonly StandardsMapService _mapService = new();
    private StandardLookupResult? _lookup;
    private StandardJumpResolution? _jumpResolution;
    private string? _matchedLocalPdf;

    public StandardReferenceWindow(ReviewEngineClient client, string standardRef, string issueContext)
    {
        InitializeComponent();
        _client = client;
        _standardRef = standardRef;
        _issueContext = issueContext;

        TitleText.Text = standardRef;
        QuickSearchBox.Text = standardRef;
        StatusNoteText.Text = "正在查询规范条文与出处...";
        ContextText.Text = string.IsNullOrWhiteSpace(issueContext) ? "正在加载关联审图说明..." : $"关联审图问题：{issueContext}";
        ClauseText.Text = "正在检索条文内容，请稍候...";
        RefreshLocalPdfMatch(standardRef);

        Loaded += OnLoadedAsync;
        StandardWindowEnhancer.Enhance(this);
    }

    private async void OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            var res = await _client.LookupStandardAsync(_standardRef, _issueContext);
            _lookup = res;
            TitleText.Text = string.IsNullOrWhiteSpace(res.StandardTitle) ? _standardRef : res.StandardTitle;
            StatusNoteText.Text = string.IsNullOrWhiteSpace(res.StatusNote)
                ? (res.FromAi ? "AI 规范溯源（请对照正式发布文本核验）" : "离线规范速查")
                : res.StatusNote;
            ClauseText.Text = string.IsNullOrWhiteSpace(res.ClauseText) ? "暂无正文详情，可点击下方按钮跳转到精确规范页面。" : res.ClauseText;
            RelatedText.Text = string.IsNullOrWhiteSpace(res.RelatedClauses) ? "无补充说明" : res.RelatedClauses;
            RefreshLocalPdfMatch(string.IsNullOrWhiteSpace(res.StandardCode) ? _standardRef : res.StandardCode, _issueContext);
        }
        catch (Exception ex)
        {
            StatusNoteText.Text = "规范详情在线查询未完成（仍可直接点击下方按钮按映射表精确跳转）";
            ClauseText.Text = "未能从本地内核拉取规范摘要：" + ex.Message;
            RefreshLocalPdfMatch(_standardRef, _issueContext);
        }
    }

    private void RefreshLocalPdfMatch(string codeOrRef, string? clauseHintContext = null)
    {
        _matchedLocalPdf = null;
        var dir = GetCombinedSearchDirs();
        _jumpResolution = _mapService.Resolve(codeOrRef, clauseHintContext ?? _standardRef, dir);

        if (!_jumpResolution.FoundStandard)
        {
            OpenLocalPdfBtn.Content = "📂 本地未命中该规范PDF";
            DownloadCacheBtn.Content = "⬇ 未配置下载";
            DownloadCacheBtn.IsEnabled = false;
            LocalPdfHintText.Text = $"映射表未配置标准 [{_jumpResolution.NormalizedCode}] 的跳转地址。";
            return;
        }

        if (!string.IsNullOrWhiteSpace(_jumpResolution.FallbackNotice))
        {
            StatusNoteText.Text = $"【映射提示：{_jumpResolution.FallbackNotice}】\n" + StatusNoteText.Text;
        }

        if (!string.IsNullOrEmpty(_jumpResolution.LocalPdfPath) && File.Exists(_jumpResolution.LocalPdfPath))
        {
            _matchedLocalPdf = _jumpResolution.LocalPdfPath;
            OpenLocalPdfBtn.Content = $"📂 本地PDF：第 {_jumpResolution.PdfPage} 页";
            DownloadCacheBtn.Content = "✅ 已下载到本地";
            DownloadCacheBtn.IsEnabled = false;
            LocalPdfHintText.Text = $"已命中本地规范原件（优先使用）：{_jumpResolution.LocalPdfTargetUrl}";
        }
        else
        {
            OpenLocalPdfBtn.Content = "📂 本地未命中该规范PDF";
            var hasDownloadUrl = !string.IsNullOrWhiteSpace(_jumpResolution.OnlinePdfUrl) || !string.IsNullOrWhiteSpace(_jumpResolution.OnlineBackupPdfUrl);
            DownloadCacheBtn.Content = hasDownloadUrl ? "⬇ 一键下载到本地" : "⬇ 暂无PDF直链";
            DownloadCacheBtn.IsEnabled = hasDownloadUrl;
            var targetDesc = _jumpResolution.PrimaryOnlineUrl ?? "未配置在线地址";
            var backupDesc = string.IsNullOrWhiteSpace(_jumpResolution.OnlineBackupPdfUrl)
                ? string.Empty
                : $"\n备用 PDF：{_jumpResolution.OnlineBackupPdfUrl}";
            LocalPdfHintText.Text = $"本地未命中（{_jumpResolution.Standard?.LocalPdf ?? "无"}）｜精确跳转地址：{targetDesc}{backupDesc}";
        }
    }

    private static string? GetCombinedSearchDirs()
    {
        var dirs = new List<string>();
        var primary = LoadStandardsDir();
        if (!string.IsNullOrWhiteSpace(primary))
            dirs.Add(primary!);
        try
        {
            using var mgr = new StandardSourceManager();
            var pluginCache = mgr.Cache.CacheDirectory;
            if (!string.IsNullOrWhiteSpace(pluginCache) &&
                !dirs.Any(d => string.Equals(d, pluginCache, StringComparison.OrdinalIgnoreCase)))
            {
                dirs.Add(pluginCache);
            }
        }
        catch
        {
        }
        return dirs.Count > 0 ? string.Join(";", dirs) : null;
    }

    private static string? LoadStandardsDir()
    {
        try
        {
            if (File.Exists(StandardsDirConfigPath))
            {
                var customDir = File.ReadAllText(StandardsDirConfigPath).Trim();
                if (!string.IsNullOrWhiteSpace(customDir) && Directory.Exists(customDir))
                    return customDir;
            }
            using var mgr = new StandardSourceManager();
            return mgr.Cache.CacheDirectory;
        }
        catch
        {
            return null;
        }
    }

    private void OnSearchWebClick(object sender, RoutedEventArgs e)
    {
        var url = _lookup?.SearchUrl;
        if (string.IsNullOrWhiteSpace(url))
            url = $"https://www.baidu.com/s?wd={Uri.EscapeDataString(_standardRef + " 条文 原文")}";
        OpenExternalUrl(url!);
    }

    private async void OnOpenStdClick(object sender, RoutedEventArgs e)
    {
        var res = _jumpResolution ?? _mapService.Resolve(_standardRef, _issueContext, LoadStandardsDir());
        if (!res.FoundStandard)
        {
            await HandleUnconfiguredStandardAsync(res.NormalizedCode, res.NormalizedClause);
            return;
        }

        await ExecuteResolvedJumpAsync(res);
    }

    private async Task ExecuteResolvedJumpAsync(StandardJumpResolution res)
    {
        // 第 1 级优先：本地规范库 PDF（加 #page= 或 #search=）
        if (!string.IsNullOrWhiteSpace(res.LocalPdfTargetUrl))
        {
            OpenWithPageNavigation(res.LocalPdfTargetUrl!);
            var modeTag = res.IsFallbackJump ? "本地PDF兜底" : "本地PDF精确跳转";
            LocalPdfHintText.Text = $"当前实际打开地址（{modeTag}）：{res.LocalPdfTargetUrl}";
            return;
        }

        // 第 1 级 -> 第 2 级兜底候选列表
        var candidates = new List<(string Label, string Url)>();
        void AddCandidate(string label, string? url)
        {
            if (!string.IsNullOrWhiteSpace(url) && !candidates.Any(c => string.Equals(c.Url, url, StringComparison.OrdinalIgnoreCase)))
                candidates.Add((label, url!));
        }

        var primaryTag = res.IsFallbackJump ? "第2级兜底" : "第1级精确";
        if (!string.IsNullOrWhiteSpace(res.PrimaryOnlineUrl))
            AddCandidate(primaryTag, res.PrimaryOnlineUrl);
        AddCandidate("在线PDF直链", res.OnlinePdfUrl);
        AddCandidate("备用PDF直链", res.OnlineBackupPdfUrl);
        AddCandidate("HTML单章", res.OnlineHtmlClauseUrl);
        AddCandidate("HTML文本定位兜底", res.OnlineHtmlTextFallbackUrl);
        AddCandidate("HTML总目录兜底", res.OnlineHtmlTocUrl);
        AddCandidate("备用HTML", res.OnlineBackupHtmlUrl);

        if (candidates.Count == 0)
        {
            await HandleUnconfiguredStandardAsync(res.NormalizedCode, res.NormalizedClause);
            return;
        }

        OpenStdBtn.IsEnabled = false;
        try
        {
            using var stdMgr = new StandardSourceManager();
            foreach (var (label, targetUrl) in candidates)
            {
                var baseUrl = targetUrl.Split('#')[0];
                if (await stdMgr.IsUrlReachableAsync(baseUrl))
                {
                    OpenWithPageNavigation(targetUrl);
                    LocalPdfHintText.Text = $"当前实际打开地址（{label}）：{targetUrl}";
                    if (!string.IsNullOrWhiteSpace(res.FallbackNotice))
                        StatusNoteText.Text = $"【{res.FallbackNotice}】\n" + StatusNoteText.Text;
                    return;
                }
            }

            var msgLines = candidates.Select(c => $"{c.Label}：{c.Url}");
            MessageBox.Show(
                "当前网络不可达或在线地址暂时失效，请核对以下映射表地址（或设置本地规范库目录）：\n\n" + string.Join("\n", msgLines),
                "离线 / 备用地址提示",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            OpenStdBtn.IsEnabled = true;
        }
    }

    private enum UnconfiguredAction { Cancel, IngestAndJump, FallbackOpen }

    private async Task HandleUnconfiguredStandardAsync(string normCode, string clause)
    {
        var action = ShowUnconfiguredChoiceDialog(normCode, clause);
        if (action == UnconfiguredAction.Cancel)
            return;

        if (action == UnconfiguredAction.IngestAndJump)
        {
            OpenStdBtn.IsEnabled = false;
            StatusNoteText.Text = $"正在按数据源路由检索 [{normCode}] 并生成映射...";
            try
            {
                var (ok, resolvedCode, entry, msg) = await _mapService.AutoIngestStandardAsync(normCode);
                if (ok && entry is not null)
                {
                    var firstClause = entry.Clauses.FirstOrDefault();
                    var firstText = string.IsNullOrEmpty(firstClause.Key)
                        ? "（仅总目录，未提取到分章）"
                        : $"{firstClause.Key} {firstClause.Value.Label} -> {firstClause.Value.Html ?? firstClause.Value.PdfPage?.ToString()}";
                    var sourceAddr = entry.HtmlToc ?? entry.PdfUrl ?? "无";

                    var confirm = MessageBox.Show(
                        $"已检索到标准信息，请核对后确认入库：\n\n" +
                        $"• 标准号：{resolvedCode}\n" +
                        $"• 名称：{entry.Name}\n" +
                        $"• 来源地址：{sourceAddr}\n" +
                        $"• 首条章节：{firstText}\n\n" +
                        $"点击“是”写入 StandardsMap.json 并立即精确跳转；点击“否”仅用兜底打开。",
                        "确认入库",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);

                    if (confirm == MessageBoxResult.Yes)
                    {
                        _mapService.SaveStandardToMap(resolvedCode, entry);
                        RefreshLocalPdfMatch(resolvedCode, _issueContext);
                        if (_jumpResolution is not null && _jumpResolution.FoundStandard)
                        {
                            await ExecuteResolvedJumpAsync(_jumpResolution);
                            return;
                        }
                    }
                    else if (confirm == MessageBoxResult.Cancel)
                    {
                        return;
                    }
                    // 点“否”时继续走下面的兜底打开
                    var fallbackAddr = entry.PdfUrl is not null && !string.IsNullOrEmpty(clause)
                        ? $"{entry.PdfUrl}#search={Uri.EscapeDataString(clause)}"
                        : (entry.HtmlToc is not null && !string.IsNullOrEmpty(clause)
                            ? $"{entry.HtmlToc}#:~:text={Uri.EscapeDataString(clause)}"
                            : sourceAddr);
                    OpenWithPageNavigation(fallbackAddr);
                    LocalPdfHintText.Text = $"当前实际打开地址（第2级兜底）：{fallbackAddr}";
                    return;
                }

                StatusNoteText.Text = $"自动入库未命中：{msg}，将尝试兜底打开。";
            }
            finally
            {
                OpenStdBtn.IsEnabled = true;
            }
        }

        // 第 2 级兜底打开（先用真实源检索直达链接，绝不跳百度/搜索页）
        OpenStdBtn.IsEnabled = false;
        try
        {
            using var stdMgr = new StandardSourceManager();
            var resp = await stdMgr.SearchAsync(normCode);
            if (resp.Records.Count > 0)
            {
                var rec = resp.Records[0];
                var baseTarget = !string.IsNullOrWhiteSpace(rec.PdfUrl) ? rec.PdfUrl : rec.OnlineUrl;
                var anchor = !string.IsNullOrWhiteSpace(rec.PdfUrl)
                    ? (!string.IsNullOrEmpty(clause) ? $"#search={Uri.EscapeDataString(clause)}" : string.Empty)
                    : (!string.IsNullOrEmpty(clause) && baseTarget.IndexOf("list-", StringComparison.OrdinalIgnoreCase) < 0
                        ? $"#:~:text={Uri.EscapeDataString(clause)}"
                        : string.Empty);
                var finalUrl = baseTarget + anchor;
                OpenWithPageNavigation(finalUrl);
                LocalPdfHintText.Text = $"当前实际打开地址（第2级兜底-{rec.SourceName}）：{finalUrl}";
                return;
            }

            MessageBox.Show(
                $"所有配置数据源中均未找到 [{normCode}]，请检查标准号或手动使用“设置本地规范库目录”绑定本地 PDF。",
                "未配置跳转地址",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            OpenStdBtn.IsEnabled = true;
        }
    }

    private UnconfiguredAction ShowUnconfiguredChoiceDialog(string normCode, string clause)
    {
        var result = UnconfiguredAction.Cancel;
        var dlg = new Window
        {
            Title = "标准未入库 - 请选择跳转方式",
            Width = 440,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = System.Windows.Media.Brushes.White,
        };

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        var clauseText = string.IsNullOrEmpty(clause) ? string.Empty : $"（条文 {clause}）";
        var msg = new System.Windows.Controls.TextBlock
        {
            Text = $"映射表 StandardsMap.json 尚未收录 [{normCode}]{clauseText}。\n\n请选择“一键入库并跳转”自动抓取章节写入映射表，或“先用兜底打开”。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Controls.Grid.SetRow(msg, 0);
        root.Children.Add(msg);

        var btnPanel = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var btnIngest = new System.Windows.Controls.Button { Content = "一键入库并跳转", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0), Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 93, 255)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0) };
        var btnFallback = new System.Windows.Controls.Button { Content = "先用兜底打开", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        var btnCancel = new System.Windows.Controls.Button { Content = "取消", Padding = new Thickness(12, 6, 12, 6) };

        btnIngest.Click += (_, _) => { result = UnconfiguredAction.IngestAndJump; dlg.Close(); };
        btnFallback.Click += (_, _) => { result = UnconfiguredAction.FallbackOpen; dlg.Close(); };
        btnCancel.Click += (_, _) => { result = UnconfiguredAction.Cancel; dlg.Close(); };

        btnPanel.Children.Add(btnIngest);
        btnPanel.Children.Add(btnFallback);
        btnPanel.Children.Add(btnCancel);
        System.Windows.Controls.Grid.SetRow(btnPanel, 1);
        root.Children.Add(btnPanel);

        dlg.Content = root;
        dlg.ShowDialog();
        return result;
    }

    private async void OnQuickSearchClick(object sender, RoutedEventArgs e) => await RunQuickSearchAsync();

    private async void OnQuickSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            await RunQuickSearchAsync();
    }

    private Task RunQuickSearchAsync()
    {
        var query = QuickSearchBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
            return Task.CompletedTask;

        RefreshLocalPdfMatch(query, query);
        if (_jumpResolution is null || !_jumpResolution.FoundStandard)
        {
            MessageBox.Show("未配置跳转地址", "规范查表", MessageBoxButton.OK, MessageBoxImage.Information);
            return Task.CompletedTask;
        }

        TitleText.Text = $"[{_jumpResolution.NormalizedCode}] {_jumpResolution.Standard?.Name}";
        StatusNoteText.Text = _jumpResolution.FoundClause
            ? $"精确命中条文 [{_jumpResolution.NormalizedClause}] -> PDF 第 {_jumpResolution.PdfPage} 页"
            : (_jumpResolution.FallbackNotice ?? $"已定位标准 [{_jumpResolution.NormalizedCode}]");
        var clause = StandardClauseLibrary.Lookup(_jumpResolution.NormalizedCode, string.Empty);
        if (!string.IsNullOrEmpty(clause))
            ClauseText.Text = clause;
        return Task.CompletedTask;
    }

    private void OnViewCacheClick(object sender, RoutedEventArgs e)
    {
        var dir = LoadStandardsDir();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            StatusNoteText.Text = "尚未设置或创建本地规范库目录。";
            return;
        }
        var pdfs = Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories).ToList();
        RelatedText.Text = pdfs.Count > 0
            ? $"本地规范库（{dir}）现有 PDF：\n" + string.Join("\n", pdfs.Select(p => "• " + Path.GetFileName(p)))
            : $"本地规范库（{dir}）暂无 PDF 文件。";
    }

    private async void OnDownloadToLocalClick(object sender, RoutedEventArgs e)
    {
        var res = _jumpResolution ?? _mapService.Resolve(_standardRef, _issueContext, LoadStandardsDir());
        if (!res.FoundStandard || res.Standard is null)
        {
            MessageBox.Show("未配置跳转地址", "一键下载", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 防重复下载：若本地目录已存在该规范 PDF，直接提示并锁定按钮
        if (!string.IsNullOrEmpty(res.LocalPdfPath) && File.Exists(res.LocalPdfPath))
        {
            RefreshLocalPdfMatch(_lookup?.StandardCode ?? _standardRef, _issueContext);
            MessageBox.Show($"该规范已下载到本地，无需重复下载：\n{res.LocalPdfPath}", "一键下载", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var urlCandidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(res.OnlinePdfUrl))
            urlCandidates.Add(res.OnlinePdfUrl!.Split('#')[0]);
        if (!string.IsNullOrWhiteSpace(res.OnlineBackupPdfUrl))
            urlCandidates.Add(res.OnlineBackupPdfUrl!.Split('#')[0]);

        if (urlCandidates.Count == 0)
        {
            MessageBox.Show("当前规范未配置可下载的 PDF 直链。", "一键下载", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dir = LoadStandardsDir();
        if (string.IsNullOrWhiteSpace(dir))
        {
            using var fallbackMgr = new StandardSourceManager();
            dir = fallbackMgr.Cache.CacheDirectory;
        }
        Directory.CreateDirectory(dir!);
        var fileName = string.IsNullOrWhiteSpace(res.Standard.LocalPdf)
            ? $"{res.NormalizedCode}.pdf"
            : res.Standard.LocalPdf!;
        var targetPath = Path.Combine(dir!, fileName);

        DownloadCacheBtn.IsEnabled = false;
        DownloadCacheBtn.Content = "⬇ 正在下载...";
        StatusNoteText.Text = $"正在下载 [{fileName}] 到本地规范库...";

        try
        {
            using var stdMgr = new StandardSourceManager(cacheDirOverride: dir);
            Exception? lastErr = null;
            foreach (var dlUrl in urlCandidates)
            {
                try
                {
                    var rec = new StandardRecord
                    {
                        Code = res.NormalizedCode,
                        Title = res.Standard.Name,
                        Status = "现行",
                        PdfUrl = dlUrl,
                        SourceName = "映射表直链",
                    };
                    var saved = await stdMgr.DownloadDirectPdfAsync(rec);
                    if (!string.Equals(saved, targetPath, StringComparison.OrdinalIgnoreCase) && File.Exists(saved))
                    {
                        if (File.Exists(targetPath)) File.Delete(targetPath);
                        File.Move(saved, targetPath);
                        rec.LocalPdfPath = targetPath;
                        stdMgr.Cache.UpsertRecord(rec);
                    }
                    RefreshLocalPdfMatch(_lookup?.StandardCode ?? _standardRef, _issueContext);
                    StatusNoteText.Text = $"已下载并缓存到本地：{targetPath}（下次将直接离线使用）";
                    return;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                }
            }

            StatusNoteText.Text = $"下载失败：{lastErr?.Message}";
            DownloadCacheBtn.Content = "⬇ 一键下载到本地";
            DownloadCacheBtn.IsEnabled = true;
            MessageBox.Show($"下载失败，请检查网络或使用备用地址：\n{lastErr?.Message}", "一键下载", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusNoteText.Text = $"下载失败：{ex.Message}";
            DownloadCacheBtn.Content = "⬇ 一键下载到本地";
            DownloadCacheBtn.IsEnabled = true;
        }
    }

    private async void OnOpenLocalPdfClick(object sender, RoutedEventArgs e)
    {
        var res = _jumpResolution ?? _mapService.Resolve(_standardRef, _issueContext, LoadStandardsDir());
        if (!res.FoundStandard)
        {
            MessageBox.Show("未配置跳转地址", "本地规范查阅", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!string.IsNullOrEmpty(res.LocalPdfTargetUrl))
        {
            OpenWithPageNavigation(res.LocalPdfTargetUrl!);
            LocalPdfHintText.Text = $"当前实际打开地址（本地PDF）：{res.LocalPdfTargetUrl}";
            return;
        }

        // 若本地尚未有文件但映射表有 PDF 直链，下载保存为映射表指定的 local_pdf 文件名后加 #page= 打开
        var downloadUrl = res.OnlinePdfUrl?.Split('#')[0] ?? res.OnlineBackupPdfUrl?.Split('#')[0];
        if (!string.IsNullOrWhiteSpace(downloadUrl) && !string.IsNullOrWhiteSpace(res.Standard?.LocalPdf))
        {
            var dir = LoadStandardsDir();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                OpenLocalPdfBtn.IsEnabled = false;
                StatusNoteText.Text = $"正在下载 [{res.Standard!.LocalPdf}] 到本地规范库...";
                try
                {
                    Directory.CreateDirectory(dir);
                    var targetPath = Path.Combine(dir, res.Standard.LocalPdf!);
                    using var stdMgr = new StandardSourceManager();
                    var rec = new StandardRecord
                    {
                        Code = res.NormalizedCode,
                        Title = res.Standard.Name,
                        PdfUrl = downloadUrl!,
                        SourceName = "映射表直链",
                    };
                    var saved = await stdMgr.DownloadDirectPdfAsync(rec);
                    if (!string.Equals(saved, targetPath, StringComparison.OrdinalIgnoreCase) && File.Exists(saved))
                    {
                        if (File.Exists(targetPath)) File.Delete(targetPath);
                        File.Move(saved, targetPath);
                    }
                    RefreshLocalPdfMatch(_standardRef, _issueContext);
                    if (!string.IsNullOrWhiteSpace(_jumpResolution?.LocalPdfTargetUrl))
                    {
                        OpenWithPageNavigation(_jumpResolution!.LocalPdfTargetUrl!);
                        LocalPdfHintText.Text = $"当前实际打开地址（本地PDF）：{_jumpResolution.LocalPdfTargetUrl}";
                    }
                    return;
                }
                catch (Exception ex)
                {
                    StatusNoteText.Text = $"PDF 下载失败：{ex.Message}";
                }
                finally
                {
                    OpenLocalPdfBtn.IsEnabled = true;
                }
            }
        }

        OnBindLocalDirClick(sender, e);
    }

    private static void OpenWithPageNavigation(string urlOrFileUri)
    {
        try
        {
            // 优先使用 Edge 或 Chrome 打开，确保 #page=N 页码锚点生效
            foreach (var exe in new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            })
            {
                if (File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo(exe, $"\"{urlOrFileUri}\"") { UseShellExecute = true });
                    return;
                }
            }
            Process.Start(new ProcessStartInfo(urlOrFileUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开规范页面失败：" + ex.Message, "规范查阅", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnBindLocalDirClick(object sender, RoutedEventArgs e)
    {
        var currentDir = LoadStandardsDir();
        var dlg = new OpenFileDialog
        {
            Title = "选择本地规范库文件夹（进入目标文件夹后直接点“打开”即可，支持空文件夹）",
            Filter = "文件夹|*.this_is_a_folder",
            ValidateNames = false,
            CheckFileExists = false,
            CheckPathExists = true,
            FileName = "选择此文件夹",
        };
        if (!string.IsNullOrWhiteSpace(currentDir) && Directory.Exists(currentDir))
            dlg.InitialDirectory = currentDir;

        if (dlg.ShowDialog() != true)
            return;

        var chosenDir = Path.GetDirectoryName(dlg.FileName);
        if (string.IsNullOrWhiteSpace(chosenDir))
            return;

        try
        {
            Directory.CreateDirectory(chosenDir);
            var cfgDir = Path.GetDirectoryName(StandardsDirConfigPath);
            if (!string.IsNullOrEmpty(cfgDir))
                Directory.CreateDirectory(cfgDir);
            File.WriteAllText(StandardsDirConfigPath, chosenDir);
            RefreshLocalPdfMatch(_lookup?.StandardCode ?? _standardRef, _issueContext);
            StatusNoteText.Text = $"已绑定本地规范库目录：{chosenDir}";
            if (!string.IsNullOrEmpty(_matchedLocalPdf) && File.Exists(_matchedLocalPdf))
            {
                if (MessageBox.Show(
                        $"已绑定规范库目录并命中当前规范：\n{Path.GetFileName(_matchedLocalPdf)}\n\n是否立即打开？",
                        "规范查阅",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information) == MessageBoxResult.Yes)
                {
                    OpenWithPageNavigation(_jumpResolution?.LocalPdfTargetUrl ?? _matchedLocalPdf);
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存规范目录失败：" + ex.Message, "规范查阅", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开外部浏览器失败：" + ex.Message, "规范查阅", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
