using System.Windows;
using Autodesk.AutoCAD.Runtime;
using ReviewTool.Core.Client;
using ReviewTool.Host.AutoCAD;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(ReviewTool.UI.ReviewToolCommands))]
[assembly: CommandClass(typeof(ReviewTool.UI.ReviewToolCommands))]

namespace ReviewTool.UI;

/// <summary>
/// AutoCAD 插件入口命令注册：通过独立非模态弹窗打开“施工图智能审图助手”，并在 XY工具箱 中保留快捷入口。
/// </summary>
public sealed class ReviewToolCommands : IExtensionApplication
{
    private static ReviewToolWindow? _reviewWindow;
    private static ReviewPanelControl? _sharedPanel;
    private static readonly AutoCadHostAdapter HostAdapter = new();

    public void Initialize()
    {
        Environment.SetEnvironmentVariable("XY_REVIEWTOOL_LOADED", "1");
        XyToolboxBridge.StartWatching();
    }

    public void Terminate()
    {
        XyToolboxBridge.StopWatching();
        HostAdapter.ClearHighlights();
        ReviewEngineLauncher.StopIfManaged();
        _reviewWindow?.ForceClose();
        _reviewWindow = null;
        _sharedPanel = null;
    }

    internal static ReviewPanelControl GetOrCreateSharedPanel() =>
        _sharedPanel ??= new ReviewPanelControl(HostAdapter);

    [CommandMethod("ST")]
    [CommandMethod("REVIEW_OPEN")]
    public static void OpenReviewPanel()
    {
        // 打开弹窗时在后台预热审查内核，缩短用户点击“开始审图”时的等待
        _ = Task.Run(async () =>
        {
            using var warmupClient = new ReviewEngineClient();
            await ReviewEngineLauncher.EnsureRunningAsync(warmupClient).ConfigureAwait(false);
        });

        XyToolboxBridge.TryAttach();

        if (_reviewWindow is null)
        {
            _reviewWindow = new ReviewToolWindow(GetOrCreateSharedPanel());
            AcadApp.ShowModelessWindow(_reviewWindow);
            return;
        }

        if (!_reviewWindow.IsVisible)
            _reviewWindow.Show();
        if (_reviewWindow.WindowState == WindowState.Minimized)
            _reviewWindow.WindowState = WindowState.Normal;
        _reviewWindow.Activate();
    }

    [CommandMethod("STSCAN")]
    public static async void OpenAndScan()
    {
        OpenReviewPanel();
        if (_sharedPanel is not null)
            await _sharedPanel.TriggerReviewAsync();
    }

    [CommandMethod("STSRV")]
    public static async void CheckOrStartEngine()
    {
        using var client = new ReviewEngineClient();
        var (ready, message) = await ReviewEngineLauncher.EnsureRunningAsync(client);
        MessageBox.Show(message, "审图内核状态", MessageBoxButton.OK, ready ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    [CommandMethod("XY_STD_SEARCH")]
    [CommandMethod("STGF")]
    public static void OpenStandardSearch()
    {
        var client = new ReviewEngineClient();
        var win = new StandardReferenceWindow(client, "GB 50222-2017", "主动检索工程规范与本地缓存");
        win.Closed += (_, _) => client.Dispose();
        AcadApp.ShowModelessWindow(win);
    }

    [CommandMethod("STAI")]
    public static async void OpenAiSettings()
    {
        using var client = new ReviewEngineClient();
        try
        {
            var (ready, msg) = await ReviewEngineLauncher.EnsureRunningAsync(client);
            if (!ready)
            {
                MessageBox.Show(msg, "AI 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var current = await client.GetLlmConfigAsync();
            var dlg = new LlmSettingsWindow(client, current);
            AcadApp.ShowModalWindow(dlg);
        }
        catch (System.Exception ex)
        {
            MessageBox.Show("打开 AI 配置失败：" + ex.Message, "AI 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
