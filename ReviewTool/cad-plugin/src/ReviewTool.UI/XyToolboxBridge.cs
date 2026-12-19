using System.Collections;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;

namespace ReviewTool.UI;

/// <summary>
/// 非侵入式 XY工具箱 面板桥接器：
/// 在不修改、不覆盖原版 XY_Toolbox.dll 的前提下，动态向 XY工具箱 侧边栏注入“审图工具”入口，
/// 点击后唤起独立弹窗（不与 XY工具箱 面板共享标签页，避免宽度互相牵连）。
/// </summary>
internal static class XyToolboxBridge
{
    private const string SectionTitle = "审图工具";
    private const BindingFlags StaticAll = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceAll = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly string LogFilePath = Path.Combine(Path.GetTempPath(), "XY_ReviewTool_Bridge.log");
    private static WeakReference? _lastControlRef;
    private static bool _watching;

    public static void StartWatching()
    {
        if (_watching)
            return;
        _watching = true;
        Log("StartWatching initialized.");
        Application.Idle += OnApplicationIdle;
        TryAttach();
    }

    public static void StopWatching()
    {
        if (!_watching)
            return;
        _watching = false;
        Application.Idle -= OnApplicationIdle;
    }

    private static void OnApplicationIdle(object? sender, EventArgs e)
    {
        TryAttach();
    }

    /// <summary>
    /// 尝试将“审图工具”栏目注入当前已初始化的 XY工具箱 面板与 PaletteSet。
    /// 支持 XCZ 热重载后出现新实例时自动重新挂载。
    /// </summary>
    public static bool TryAttach()
    {
        try
        {
            var commandsType = FindTypeInLoadedAssemblies("XY_Deepening_Toolbox.Commands");
            if (commandsType is null)
                return false;

            var controlField = commandsType.GetField("_control", StaticAll);
            var control = controlField?.GetValue(null);
            if (control is not null && !ReferenceEquals(_lastControlRef?.Target, control))
            {
                if (InjectAccordionSection(control))
                {
                    _lastControlRef = new WeakReference(control);
                    Log("InjectAccordionSection succeeded.");
                }
            }

            return _lastControlRef is not null;
        }
        catch (Exception ex)
        {
            Log("TryAttach error: " + ex);
            return false;
        }
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(LogFilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 忽略日志写入异常
        }
    }

    private static bool InjectAccordionSection(object control)
    {
        var ctrlType = control.GetType();
        var sectionsField = ctrlType.GetField("_sections", InstanceAll);
        if (sectionsField?.GetValue(control) is IList sections)
        {
            foreach (var sec in sections)
            {
                var title = sec?.GetType().GetField("Title", InstanceAll)?.GetValue(sec) as string;
                if (string.Equals(title, SectionTitle, StringComparison.Ordinal))
                    return true;
            }
        }

        var createSec = ctrlType.GetMethod("CreateCategorySection", InstanceAll);
        var addRow = ctrlType.GetMethod("AddItemRowToSection", InstanceAll);
        var registerSec = ctrlType.GetMethod("RegisterSection", InstanceAll);
        var relayout = ctrlType.GetMethod("RelayoutSections", InstanceAll);

        if (createSec is null || addRow is null || registerSec is null || relayout is null)
            return false;

        var section = createSec.Invoke(control, new object[] { SectionTitle, 4, true });
        if (section is null)
            return false;

        addRow.Invoke(control, new object[]
        {
            section,
            "🔍",
            "智能审图",
            "ST",
            "智能审图面板 (ST / REVIEW_OPEN)\n全图 L0 清洁度与 L1 索引核对、红框瞬态高亮定位与原位一键修复",
            new Action(() => ReviewToolCommands.OpenReviewPanel()),
        });

        addRow.Invoke(control, new object[]
        {
            section,
            "🧹",
            "立即审查",
            "STSCAN",
            "立即扫描当前图纸 (STSCAN)\n自动拉起审查内核并立即执行全图规则扫描",
            new Action(() => ReviewToolCommands.OpenAndScan()),
        });

        addRow.Invoke(control, new object[]
        {
            section,
            "⚙️",
            "审图内核",
            "STSRV",
            "审图内核状态 (STSRV)\n检测并自动启动本地 Python FastAPI 审图计算引擎",
            new Action(() => ReviewToolCommands.CheckOrStartEngine()),
        });

        addRow.Invoke(control, new object[]
        {
            section,
            "🤖",
            "AI配置",
            "STAI",
            "AI 语义校对配置 (STAI)\n配置 Agnes / OpenAI 大模型接口、API Key、开关与连通性测试",
            new Action(() => ReviewToolCommands.OpenAiSettings()),
        });

        registerSec.Invoke(control, new[] { section });
        relayout.Invoke(control, null);
        return true;
    }

    private static Type? FindTypeInLoadedAssemblies(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType(fullName, throwOnError: false);
            if (t is not null)
                return t;
        }
        return null;
    }
}
