using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Windows;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using System.Data;
using Font = System.Drawing.Font;
using XY_Toolbox;
using AttributeWorkbench.Services;
using AttributeWorkbench.Views;

[assembly: ExtensionApplication(typeof(XY_Deepening_Toolbox.PluginApp))]
[assembly: CommandClass(typeof(XY_Deepening_Toolbox.Commands))]

namespace XY_Deepening_Toolbox
{
    public class PluginApp : IExtensionApplication
    {
        private static bool _autoStarted = false;

        public void Initialize()
        {
            try
            {
                // 初始化输入法智能自动切换模块 (命令全自动纯英文，文字全自动中文，完美复刻老李作品)
                Commands.ImeAutoSwitchManager.Initialize();
                // 初始化防篡改隐形工时记录引擎，并确保工时命令静态构造已绑定状态栏点击事件
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(WorkTimeWorkbench.Commands.WorkTimeCommands).TypeHandle);
                WorkTimeWorkbench.Services.WorkTimeTrackerService.Initialize();
                Commands.EnsureDocumentShortcutSyncHooked();
                BlockTextAutoGuardService.EnsureHooked();
                try { Commands.ExportToolboxCommandsForDynamicIsland(Commands.GetApplicationDirectory()); } catch { }
                global::XY_Toolbox.XrefQuickEditWorkbench.XrefProxyEditEngine.EnsureSaveHookAttached();
                try
                {
                    System.Threading.Tasks.Task.Factory.StartNew(() =>
                    {
                        System.Threading.Thread.Sleep(3500);
                        XY_Toolbox.UpdateService.CheckForUpdates(true);
                    });
                }
                catch { }

                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    Editor ed = doc.Editor;
                    ed.WriteMessage("\n========================================================");
                    ed.WriteMessage("\n★ [XY工具箱 v" + UpdateService.CURRENT_VERSION + "] 已成功装载！工作台已在侧边栏自动就绪。");
                    ed.WriteMessage("\n  1. 敲 XGJ  : 呼出 / 隐藏 XY工具箱侧边栏工作台");
                    ed.WriteMessage("\n  2. 敲 XHB  : 弹出图层合并器可视化面板 (HB2)");
                    ed.WriteMessage("\n  3. 敲 XJH  : 极速图层合并 (HB1 免弹窗点选合并，零黑屏)");
                    ed.WriteMessage("\n  4. 敲 IME  : 输入法智能切换 (画图全自动英文，文字全自动中文)");
                    ed.WriteMessage("\n  5. 敲 XKJ  : 自定义快捷键修改与即时热重载");
                    ed.WriteMessage("\n========================================================\n");
                }

                // 核心防重：确保在整个宿主进程中，绝对只允许自启动弹出一次工作台面板！
                if (!_autoStarted && AppDomain.CurrentDomain.GetData("XY_TOOLBOX_PANEL_AUTOSTARTED") == null)
                {
                    _autoStarted = true;
                    AppDomain.CurrentDomain.SetData("XY_TOOLBOX_PANEL_AUTOSTARTED", true);
                    Autodesk.AutoCAD.ApplicationServices.Application.Idle += OnCadIdle;

                    // 注册 AutoCAD 退出监听，百分之百确保在用户关掉 CAD 时保存最新的面板状态与习惯
                    try
                    {
                        Autodesk.AutoCAD.ApplicationServices.Core.Application.BeginQuit += (s, ev) =>
                        {
                            try
                            {
                                WorkTimeWorkbench.Services.WorkTimeTrackerService.ShutdownAndFlushCrashCache();
                                if (Commands.PaletteSetInstance != null)
                                {
                                    PaletteStateManager.SaveSettings(Commands.PaletteSetInstance);
                                }
                            }
                            catch { }
                        };
                        Autodesk.AutoCAD.ApplicationServices.Core.Application.QuitWillStart += (s, ev) =>
                        {
                            try
                            {
                                WorkTimeWorkbench.Services.WorkTimeTrackerService.ShutdownAndFlushCrashCache();
                                if (Commands.PaletteSetInstance != null)
                                {
                                    PaletteStateManager.SaveSettings(Commands.PaletteSetInstance);
                                }
                            }
                            catch { }
                        };
                    }
                    catch { }
                }
            }
            catch { }
        }

        private void OnCadIdle(object sender, EventArgs e)
        {
            try
            {
                Autodesk.AutoCAD.ApplicationServices.Application.Idle -= OnCadIdle;
                PaletteSettings settings = PaletteStateManager.LoadSettings();
                // 首次打开或者用户上次使用时保持可见，自动呼出工作台
                if (!settings.IsInitialized || settings.Visible)
                {
                    Commands.ShowToolboxPalette();
                }
                // 启动空闲后强制确保自定义快捷键已从 shortcuts.ini/shortcuts.lsp 广播至所有已打开及后续新建图纸，并刷新面板热键显示
                Commands.EnsureShortcutsSyncedFromIni(false, true);
            }
            catch { }
        }

        public void Terminate()
        {
            try
            {
                if (Commands.PaletteSetInstance != null)
                {
                    PaletteStateManager.SaveSettings(Commands.PaletteSetInstance);
                }
            }
            catch { }
            Commands.CleanupExistingPalettes();
        }
    }

    // ========================================================
    // 工作台面板持久化状态配置与用户习惯记忆系统 (PaletteStateManager)
    // 1. 首次打开：强制默认固定吸附在 AutoCAD 最右侧，绝不悬浮遮挡视口；
    // 2. 状态跟随：完全精准记忆用户的停靠方位 (左侧/右侧)、折叠隐藏 (AutoRollUp)、浮动尺寸与坐标；
    // 3. 闭环存储：每次状态改变与 CAD 关闭时自动存入 palette_state.ini，再次打开无缝恢复。
    // ========================================================
    public class PaletteSettings
    {
        public bool IsInitialized { get; set; }
        public DockSides DockSide { get; set; }
        public bool AutoRollUp { get; set; }
        public bool Visible { get; set; }
        public int FloatingX { get; set; }
        public int FloatingY { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public PaletteSettings()
        {
            IsInitialized = false;
            DockSide = DockSides.Right; // 首次打开默认固定吸附在 CAD 右侧
            AutoRollUp = false;          // 默认展开
            Visible = true;              // 默认显示
            FloatingX = -1;
            FloatingY = -1;
            Width = 146;                // 紧贴最宽文字的默认紧凑宽度 (无白边、不遮挡文字且不留多余空白)
            Height = 650;
        }
    }

    public static class PaletteStateManager
    {
        private static string GetConfigPath()
        {
            try
            {
                string lspPath = Commands.FindToolboxFile("autoload.lsp");
                if (!string.IsNullOrEmpty(lspPath) && System.IO.File.Exists(lspPath))
                {
                    string dir = System.IO.Path.GetDirectoryName(lspPath);
                    if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                        return System.IO.Path.Combine(dir, "palette_state.ini");
                }
            }
            catch { }
            try
            {
                string asmLoc = typeof(Commands).Assembly.Location;
                if (!string.IsNullOrEmpty(asmLoc))
                {
                    string asmDir = System.IO.Path.GetDirectoryName(asmLoc);
                    if (!string.IsNullOrEmpty(asmDir) && System.IO.Directory.Exists(asmDir))
                        return System.IO.Path.Combine(asmDir, "palette_state.ini");
                }
            }
            catch { }
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(baseDir))
                    return System.IO.Path.Combine(baseDir, "palette_state.ini");
            }
            catch { }
            return "palette_state.ini";
        }

        public static PaletteSettings LoadSettings()
        {
            PaletteSettings settings = new PaletteSettings();
            string path = GetConfigPath();
            if (!System.IO.File.Exists(path))
            {
                // 首次打开：返回默认值 (右侧固定吸附，不折叠，可见)
                return settings;
            }

            try
            {
                string[] lines = System.IO.File.ReadAllLines(path, System.Text.Encoding.UTF8);
                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("["))
                        continue;

                    int idx = line.IndexOf('=');
                    if (idx > 0)
                    {
                        string key = line.Substring(0, idx).Trim();
                        string val = line.Substring(idx + 1).Trim();

                        if (key.Equals("IsInitialized", StringComparison.OrdinalIgnoreCase))
                        {
                            settings.IsInitialized = (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase));
                        }
                        else if (key.Equals("DockSide", StringComparison.OrdinalIgnoreCase))
                        {
                            if (val.Equals("Left", StringComparison.OrdinalIgnoreCase))
                                settings.DockSide = DockSides.Left;
                            else if (val.Equals("Right", StringComparison.OrdinalIgnoreCase))
                                settings.DockSide = DockSides.Right;
                            else if (val.Equals("None", StringComparison.OrdinalIgnoreCase))
                                settings.DockSide = DockSides.None;
                            else
                                settings.DockSide = DockSides.Right;
                        }
                        else if (key.Equals("AutoRollUp", StringComparison.OrdinalIgnoreCase))
                        {
                            settings.AutoRollUp = (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase));
                        }
                        else if (key.Equals("Visible", StringComparison.OrdinalIgnoreCase))
                        {
                            settings.Visible = (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase));
                        }
                        else if (key.Equals("FloatingX", StringComparison.OrdinalIgnoreCase))
                        {
                            int x; if (int.TryParse(val, out x)) settings.FloatingX = x;
                        }
                        else if (key.Equals("FloatingY", StringComparison.OrdinalIgnoreCase))
                        {
                            int y; if (int.TryParse(val, out y)) settings.FloatingY = y;
                        }
                        else if (key.Equals("Width", StringComparison.OrdinalIgnoreCase))
                        {
                            int w; if (int.TryParse(val, out w)) settings.Width = w;
                        }
                        else if (key.Equals("Height", StringComparison.OrdinalIgnoreCase))
                        {
                            int h; if (int.TryParse(val, out h)) settings.Height = h;
                        }
                    }
                }

                // 兼容历史过窄(108px)或含白滚动条偏宽(>=172px)的旧配置，首次统一回正到自适应精准宽度
                if (settings.Width < 130 || settings.Width > 172)
                {
                    settings.Width = 0; // 交由 ToolboxControl 动态按文字宽度测算
                }

                // 自愈保护：如果被误保存为 None 但并没有有效的浮动屏幕坐标，自动修正为默认右侧吸附
                if (settings.DockSide == DockSides.None && (settings.FloatingX <= 0 || settings.FloatingY <= 0))
                {
                    settings.DockSide = DockSides.Right;
                }
            }
            catch { }

            return settings;
        }

        public static void SaveSettings(PaletteSet ps)
        {
            if (ps == null || Commands.IsInitializing) return;
            try
            {
                string path = GetConfigPath();
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine("[PaletteState]");
                sb.AppendLine("IsInitialized=1");

                string dockStr = "None";
                if ((ps.Dock & DockSides.Left) != 0 || ps.Dock == DockSides.Left)
                {
                    dockStr = "Left";
                }
                else if ((ps.Dock & DockSides.Right) != 0 || ps.Dock == DockSides.Right)
                {
                    dockStr = "Right";
                }
                else if (ps.Anchored)
                {
                    // AutoCAD 锚定模式（定位到左侧 / 定位到右侧）
                    dockStr = (ps.TitleBarLocation == PaletteSetTitleBarLocation.Left) ? "Left" : "Right";
                }

                sb.AppendLine("DockSide=" + dockStr);
                sb.AppendLine("AutoRollUp=" + (ps.AutoRollUp ? "1" : "0"));
                sb.AppendLine("Visible=" + (ps.Visible ? "1" : "0"));

                if (dockStr == "None")
                {
                    if (ps.Location.X > -1000 && ps.Location.Y > -1000)
                    {
                        sb.AppendLine("FloatingX=" + ps.Location.X);
                        sb.AppendLine("FloatingY=" + ps.Location.Y);
                    }
                    if (ps.Size.Width > 50 && ps.Size.Height > 50)
                    {
                        sb.AppendLine("Width=" + ps.Size.Width);
                        sb.AppendLine("Height=" + ps.Size.Height);
                    }
                }
                else
                {
                    if (ps.Size.Width > 50)
                    {
                        int saveW = ps.Size.Width;
                        // 保护性收敛：防止 AutoCAD 停靠初始默认宽度 (240~280) 污染存盘
                        if (saveW > 115 && saveW <= 300)
                        {
                            saveW = 108;
                        }
                        sb.AppendLine("Width=" + saveW);
                    }
                }

                System.IO.File.WriteAllText(path, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    public class Commands
    {
        public static readonly int CurrentBuildVersion = 327;

        public static string GetApplicationDirectory()
        {
            try
            {
                string loc = typeof(Commands).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    string dir = System.IO.Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                        return dir;
                }
            }
            catch { }

            try
            {
                foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(asm.Location) && asm.FullName != null && asm.FullName.StartsWith("XY_Toolbox", StringComparison.OrdinalIgnoreCase))
                        {
                            string dir = System.IO.Path.GetDirectoryName(asm.Location);
                            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                                return dir;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            return "d:\\XY-Toolbox";
        }

        public static bool TryForwardToLatest(string methodName, params object[] args)
        {
            return TryForwardToLatestType(typeof(Commands), methodName, args);
        }

        public static bool TryForwardToLatestType(Type callerType, string methodName, params object[] args)
        {
            try
            {
                if (callerType == null) return false;
                System.Reflection.Assembly currentAsm = callerType.Assembly;
                System.Reflection.Assembly latestAsm = currentAsm;
                int maxVer = CurrentBuildVersion;

                foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (asm.FullName != null && asm.FullName.StartsWith("XY_Toolbox", StringComparison.OrdinalIgnoreCase))
                        {
                            Type cmdType = asm.GetType("XY_Deepening_Toolbox.Commands");
                            if (cmdType != null)
                            {
                                System.Reflection.FieldInfo fi = cmdType.GetField("CurrentBuildVersion", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                                if (fi != null)
                                {
                                    object val = fi.GetValue(null);
                                    if (val is int && (int)val > maxVer)
                                    {
                                        maxVer = (int)val;
                                        latestAsm = asm;
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                if (latestAsm != currentAsm)
                {
                    Type latestTargetType = latestAsm.GetType(callerType.FullName);
                    if (latestTargetType != null)
                    {
                        System.Reflection.MethodInfo targetMethod = latestTargetType.GetMethod(
                            methodName,
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance);
                        if (targetMethod != null)
                        {
                            object instance = targetMethod.IsStatic ? null : Activator.CreateInstance(latestTargetType);
                            targetMethod.Invoke(instance, args);
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        // ========================================================
        // 核心热重载命令 (XCZ / RELOAD / XYLOAD)
        // 纯内存级动态加载最新 DLL，无需重启 AutoCAD！
        // ========================================================
        [CommandMethod("XCZ")]
        [CommandMethod("RELOAD")]
        [CommandMethod("XYLOAD")]
        public static void ReloadAppCommand()
        {
            if (TryForwardToLatest("ReloadAppCommand")) return;

            // 智能指令分发通道 (热重载期间免重启直接派发全新功能，100% 杜绝未知命令与 LISP 递归溢出)
            try
            {
                object dispatchObj = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("USERS1");
                string dispatchCmd = dispatchObj != null ? dispatchObj.ToString() : "";
                if (string.Equals(dispatchCmd, "XZT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dispatchCmd, "FONTFIX", StringComparison.OrdinalIgnoreCase))
                {
                    try { Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("USERS1", ""); } catch { }
                    OpenFontFixWorkbench();
                    return;
                }
            }
            catch { }

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            try
            {
                string appDir = GetApplicationDirectory();

                string bestDllPath = null;
                int bestVer = CurrentBuildVersion;

                if (System.IO.Directory.Exists(appDir))
                {
                    string[] files = System.IO.Directory.GetFiles(appDir, "XY_Toolbox_*.dll");
                    foreach (string file in files)
                    {
                        string fn = System.IO.Path.GetFileNameWithoutExtension(file);
                        int v = 0;
                        string numPart = System.Text.RegularExpressions.Regex.Match(fn, @"\d+").Value;
                        if (int.TryParse(numPart, out v) && v > bestVer)
                        {
                            bestVer = v;
                            bestDllPath = file;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(bestDllPath) && System.IO.File.Exists(bestDllPath))
                {
                    try
                    {
                        byte[] rawBytes = System.IO.File.ReadAllBytes(bestDllPath);
                        System.Reflection.Assembly newlyLoadedAsm = System.Reflection.Assembly.Load(rawBytes);
                        if (newlyLoadedAsm != null)
                        {
                            ed.WriteMessage(string.Format("\n★ [XY工具箱] 成功无感注入最新核心: {0} (v{1})！\n",
                                System.IO.Path.GetFileName(bestDllPath), bestVer));
                        }
                    }
                    catch (System.Exception ex)
                    {
                        ed.WriteMessage(string.Format("\n[XY工具箱] 注入新核心异常: {0}\n", ex.Message));
                    }
                }

                string autoloadFile = System.IO.Path.Combine(appDir, "autoload.lsp").Replace("\\", "/");
                string eraseFile = System.IO.Path.Combine(appDir, "xy_block_erase.lsp").Replace("\\", "/");
                string uprightFile = System.IO.Path.Combine(appDir, "xy_block_attr_upright.lsp").Replace("\\", "/");
                string shortcutsFile = EnsureShortcutsSyncedFromIni(false, false);
                if (string.IsNullOrEmpty(shortcutsFile) || !System.IO.File.Exists(shortcutsFile))
                {
                    shortcutsFile = System.IO.Path.Combine(appDir, "shortcuts.lsp").Replace("\\", "/");
                }
                else
                {
                    shortcutsFile = shortcutsFile.Replace("\\", "/");
                }

                string cmdStr = string.Format("(progn (if (findfile \"{0}\") (load \"{0}\" nil)) (if (findfile \"{1}\") (load \"{1}\" nil)) (if (findfile \"{2}\") (load \"{2}\" nil)) (if (findfile \"{3}\") (load \"{3}\" nil)) (princ))\n",
                    autoloadFile, eraseFile, uprightFile, shortcutsFile);

                doc.SendStringToExecute(cmdStr, false, false, false);

                // 确保当前及刚注入的新版程序集都同步更新 _shortcutsGeneration 并广播至其余标签页与侧边栏面板
                BroadcastLoadShortcutsLsp(shortcutsFile);
                RefreshPaletteShortcuts();
                TryForwardToLatest("SyncShortcutsCommand");
                TryForwardToLatest("EnsureProxySaveHookCommand");
                try { ExportToolboxCommandsForDynamicIsland(appDir); } catch { }

                ed.WriteMessage("\n========================================================");
                ed.WriteMessage(string.Format("\n★ [XY工具箱] 程序热重载成功 (XCZ)！当前运行核心: v{0}", Math.Max(CurrentBuildVersion, bestVer)));
                ed.WriteMessage("\n★ 核心 .NET 内核与 LISP 快捷键已全部刷新为最新版本 (无需重启 AutoCAD)");
                ed.WriteMessage("\n★ 字体修复工作台 (XZT)、门窗编号精修面板 (XSY/MW)、穿透删除 (KSC) 与图层合并器已全部就绪");
                ed.WriteMessage("\n========================================================\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage(string.Format("\n[XY工具箱] 重载发生异常: {0}\n", ex.Message));
            }
        }

        [CommandMethod("SK")]
        [CommandMethod("SKYS")]
        [CommandMethod("SKTC")]
        [CommandMethod("XY_VPOVERRIDE")]
        public static void CmdViewportLayerOverride()
        {
            ViewportLayerForm.ShowFloatingPalette();
        }

        [CommandMethod("XGX")]
        [CommandMethod("UPDATE")]
        [CommandMethod("XY_UPDATE")]
        public static void CmdCheckUpdate()
        {
            UpdateService.CheckForUpdates(false);
        }
        public static string FindToolboxFile(string fileName)
        {
            try
            {
                string asmLoc = typeof(Commands).Assembly.Location;
                if (!string.IsNullOrEmpty(asmLoc))
                {
                    string asmDir = System.IO.Path.GetDirectoryName(asmLoc);
                    if (!string.IsNullOrEmpty(asmDir))
                    {
                        string p = System.IO.Path.Combine(asmDir, fileName);
                        if (System.IO.File.Exists(p)) return p;
                    }
                }
            }
            catch { }
            try
            {
                string codeBase = typeof(Commands).Assembly.CodeBase;
                if (!string.IsNullOrEmpty(codeBase))
                {
                    Uri uri = new Uri(codeBase);
                    if (uri.IsFile)
                    {
                        string asmDir = System.IO.Path.GetDirectoryName(uri.LocalPath);
                        if (!string.IsNullOrEmpty(asmDir))
                        {
                            string p = System.IO.Path.Combine(asmDir, fileName);
                            if (System.IO.File.Exists(p)) return p;
                        }
                    }
                }
            }
            catch { }
            try
            {
                foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(asm.Location) && asm.FullName != null &&
                            asm.FullName.StartsWith("XY_Toolbox", StringComparison.OrdinalIgnoreCase))
                        {
                            string asmDir = System.IO.Path.GetDirectoryName(asm.Location);
                            if (!string.IsNullOrEmpty(asmDir))
                            {
                                string p = System.IO.Path.Combine(asmDir, fileName);
                                if (System.IO.File.Exists(p)) return p;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            try
            {
                string acadPath = Autodesk.AutoCAD.DatabaseServices.HostApplicationServices.Current.FindFile(fileName, null, Autodesk.AutoCAD.DatabaseServices.FindFileHint.Default);
                if (!string.IsNullOrEmpty(acadPath) && System.IO.File.Exists(acadPath)) return acadPath;
            }
            catch { }
            try
            {
                string cur = System.IO.Path.Combine(System.Environment.CurrentDirectory, fileName);
                if (System.IO.File.Exists(cur)) return cur;
            }
            catch { }
            return fileName;
        }

        public static Bitmap GetInvertedWhiteLogo()
        {
            try
            {
                string asmDir = System.IO.Path.GetDirectoryName(typeof(Commands).Assembly.Location);
                string[] pngCandidates = new string[] {
                    System.IO.Path.Combine(asmDir, "app_logo_white.png"),
                    System.IO.Path.Combine(asmDir, "app_white_logo.png")
                };
                foreach (string p in pngCandidates)
                {
                    if (System.IO.File.Exists(p))
                    {
                        using (System.Drawing.Image img = System.Drawing.Image.FromFile(p))
                        {
                            return new Bitmap(img);
                        }
                    }
                }

                // Fallback: dynamically invert pixels from app_pure_transparent.ico
                string icoPath = GetAppIconPath();
                if (!string.IsNullOrEmpty(icoPath))
                {
                    using (Icon ico = new Icon(icoPath, 64, 64))
                    using (Bitmap raw = ico.ToBitmap())
                    {
                        Bitmap inv = new Bitmap(raw.Width, raw.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        for (int y = 0; y < raw.Height; y++)
                        {
                            for (int x = 0; x < raw.Width; x++)
                            {
                                Color c = raw.GetPixel(x, y);
                                if (c.A > 0)
                                {
                                    inv.SetPixel(x, y, Color.FromArgb(c.A, 255 - c.R, 255 - c.G, 255 - c.B));
                                }
                            }
                        }
                        return inv;
                    }
                }
            }
            catch { }
            return null;
        }

        public static string GetAppIconPath()
        {
            string p = FindToolboxFile("app_pure_transparent.ico");
            if (System.IO.File.Exists(p)) return p;
            return null;
        }

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        [DllImport("user32.dll")]
        private static extern bool LockWindowUpdate(IntPtr hWndLock);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        private const int SW_MAXIMIZE = 3;
        private const int SW_RESTORE = 9;

        public static void RestoreCadMainWindow()
        {
            try
            {
                IntPtr hMain = Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle;
                if (hMain == IntPtr.Zero) return;

                if (IsIconic(hMain))
                {
                    ShowWindow(hMain, SW_RESTORE);
                    return;
                }

                if (IsZoomed(hMain))
                {
                    // 检测最大化时是否因启动时序导致底部白边越界遮挡系统任务栏
                    RECT wr;
                    if (GetWindowRect(hMain, out wr))
                    {
                        var workArea = System.Windows.Forms.Screen.FromHandle(hMain).WorkingArea;
                        if (wr.Bottom > workArea.Bottom + 16)
                        {
                            ShowWindow(hMain, SW_RESTORE);
                            ShowWindow(hMain, SW_MAXIMIZE);
                        }
                    }
                    return;
                }

                ShowWindow(hMain, SW_MAXIMIZE);
            }
            catch { }
        }

        public static void EnforceDockedPaletteWidth(PaletteSet ps, int targetWidth)
        {
            if (ps == null) return;
            try
            {
                ps.MinimumSize = new Size(70, 200);
                ps.Size = new Size(targetWidth, ps.Size.Height);
            }
            catch { }
        }

        [DllImport("accore.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, EntryPoint = "acedEvaluateLisp")]
        private static extern int acedEvaluateLisp(string lispExpression, out IntPtr result);

        private const uint WM_CLOSE = 0x0010;
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private static PaletteSet _paletteSet = null;
        private static ToolboxControl _control = null;
        private static bool _paletteEventsHooked = false;
        private static bool _isInitializing = false;

        public static bool IsInitializing
        {
            get { return _isInitializing; }
        }

        public static PaletteSet PaletteSetInstance
        {
            get { return _paletteSet; }
        }

        public static void CleanupExistingPalettes()
        {
            try
            {
                if (_paletteSet != null)
                {
                    PaletteStateManager.SaveSettings(_paletteSet);
                    _paletteSet.Visible = false;
                }
            }
            catch { }
            try
            {
                ToolboxFloatingForm.HideForm();
            }
            catch { }
        }

        private static bool _lspLoaded = false;
        private static bool _docShortcutHooked = false;
        private static int _shortcutsGeneration = 0;
        private static string _latestShortcutsLspPath = "";
        private static readonly Dictionary<Database, int> _docShortcutGens = new Dictionary<Database, int>();

        public static void EnsureLspLoaded()
        {
            try
            {
                EnsureDocumentShortcutSyncHooked();
                if (_lspLoaded) return;
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    string lspPath = FindToolboxFile("autoload.lsp").Replace('\\', '/');
                    if (System.IO.File.Exists(lspPath))
                    {
                        string cmd = string.Format("(progn (vl-load-com) (if (null c:fast_merge_quick) (load \"{0}\")) (princ)) ", lspPath);
                        doc.SendStringToExecute(cmd, true, false, false);
                    }
                    _lspLoaded = true;
                }
            }
            catch { }
        }

        public static void EnsureDocumentShortcutSyncHooked()
        {
            if (_docShortcutHooked) return;
            _docShortcutHooked = true;
            try
            {
                DocumentCollection dm = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
                dm.DocumentActivated += delegate(object sender, DocumentCollectionEventArgs e)
                {
                    SyncShortcutsToDocumentIfNeeded(e != null ? e.Document : null);
                };
                dm.DocumentCreated += delegate(object sender, DocumentCollectionEventArgs e)
                {
                    SyncShortcutsToDocumentIfNeeded(e != null ? e.Document : null);
                };
            }
            catch { }
        }

        private static void SyncShortcutsToDocumentIfNeeded(Document doc)
        {
            if (WorkflowEngine.Engine.WorkflowRuntimeState.IsReplaying) return;
            try
            {
                if (doc == null || doc.IsDisposed || _shortcutsGeneration <= 0) return;
                string path = _latestShortcutsLspPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    path = FindToolboxFile("shortcuts.lsp");
                }
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

                int syncedGen;
                if (_docShortcutGens.TryGetValue(doc.Database, out syncedGen) && syncedGen >= _shortcutsGeneration)
                {
                    return;
                }

                string forwardPath = path.Replace("\\", "/");
                string cmd = string.Format("(progn (vl-load-com) (load \"{0}\" nil) (princ)) ", forwardPath);
                doc.SendStringToExecute(cmd, true, false, false);
                _docShortcutGens[doc.Database] = _shortcutsGeneration;
            }
            catch { }
        }

        public static void BroadcastLoadShortcutsLsp(string lspPath)
        {
            try
            {
                EnsureDocumentShortcutSyncHooked();
                if (string.IsNullOrEmpty(lspPath) || !File.Exists(lspPath)) return;
                _latestShortcutsLspPath = lspPath;
                _shortcutsGeneration++;

                string forwardPath = lspPath.Replace("\\", "/");
                string cmd = string.Format("(progn (vl-load-com) (load \"{0}\" nil) (princ)) ", forwardPath);
                DocumentCollection dm = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
                foreach (Document doc in dm)
                {
                    if (doc == null || doc.IsDisposed) continue;
                    try
                    {
                        doc.SendStringToExecute(cmd, true, false, false);
                        _docShortcutGens[doc.Database] = _shortcutsGeneration;
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static Dictionary<string, string> LoadShortcutIniRawMap()
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string iniPath = FindToolboxFile("shortcuts.ini");
                if (!File.Exists(iniPath)) return dict;
                string[] lines = File.ReadAllLines(iniPath, System.Text.Encoding.GetEncoding("gb18030"));
                foreach (string raw in lines)
                {
                    string l = raw.Trim();
                    if (string.IsNullOrEmpty(l) || l.StartsWith(";") || l.StartsWith("#") || l.StartsWith("[")) continue;
                    int eq = l.IndexOf('=');
                    if (eq > 0)
                    {
                        string k = l.Substring(0, eq).Trim();
                        string v = l.Substring(eq + 1).Trim();
                        dict[k] = v;
                    }
                }
            }
            catch { }
            return dict;
        }

        public static Dictionary<string, string> LoadShortcutIniFirstAliases()
        {
            Dictionary<string, string> raw = LoadShortcutIniRawMap();
            Dictionary<string, string> firsts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kv in raw)
            {
                if (string.IsNullOrEmpty(kv.Value)) continue;
                string[] tokens = kv.Value.Split(new char[] { ',', '，', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0)
                {
                    firsts[kv.Key] = tokens[0].Trim().ToUpperInvariant();
                }
            }
            return firsts;
        }

        private static readonly Dictionary<string, string> _shortcutCommandTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "CMD_MERGE_QUICK", "_.XJH" },
            { "CMD_MERGE", "_.XHB" },
            { "CMD_VP_OVERRIDE", "_.SK" },
            { "CMD_FREEZE_DEEP", "_.XDJ" },
            { "CMD_FREEZE_THAW", "_.XJD" },
            { "CMD_LAYER_PURGE", "_.XQTC" },
            { "CMD_DETECT", "_.XTC" },
            { "CMD_LAYER_COMPARE", "_.LYCOMPARE" },
            { "CMD_LAYER_WORKBENCH", "_.XDB" },
            { "CMD_VP_CLONE", "_.XSK" },
            { "CMD_BLOCK_ERASE", "c:XY_BLOCK_ERASE" },
            { "CMD_BLOCK_ATTR_UPRIGHT", "c:XY_BLOCK_ATTR_UPRIGHT" },
            { "CMD_UPRIGHT_PANEL", "_.XZZ" },
            { "CMD_BLOCK_COPY", "_.KFZ" },
            { "CMD_BLOCK_STYLE", "_.KYS" },
            { "CMD_FIX_TEXT", "_.FZW" },
            { "CMD_BLOCK_STRETCH", "_.XSTRETCH" },
            { "CMD_MOVE_TEXT", "_.XSY" },
            { "CMD_BLOCK_ZERO", "c:BLOCK_LAYER_ZERO" },
            { "CMD_PANEL", "_.XYSZ" },
            { "CMD_IME", "_.XSR" },
            { "CMD_UPDATE", "_.XGX" },
            { "CMD_RELOAD", "c:RELOAD" }
        };

        /// <summary>
        /// 根据键值映射生成统一的 shortcuts.lsp（被配置面板保存与启动/重载同步共同复用）
        /// </summary>
        public static string GenerateShortcutsLspFromMap(string iniPath, Dictionary<string, string> keyAliasMap)
        {
            string lspPath = "";
            try
            {
                string dir = !string.IsNullOrEmpty(iniPath) ? Path.GetDirectoryName(iniPath) : GetApplicationDirectory();
                if (string.IsNullOrEmpty(dir)) dir = GetApplicationDirectory();
                lspPath = Path.Combine(dir, "shortcuts.lsp");
                string forwardLspPath = lspPath.Replace("\\", "/");

                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine(";; ========================================================");
                sb.AppendLine(";; XY工具箱 - 快捷键直通映射 (shortcuts.lsp 由配置面板自动生成)");
                sb.AppendLine(";; 编码: ANSI / GBK (兼容全版本 AutoCAD)");
                sb.AppendLine(";; ========================================================");
                sb.AppendLine("(vl-load-com)");
                // 清理上一次动态绑定的自定义 LISP 别名，避免删改后的旧别名残留生效
                sb.AppendLine("(if (boundp '*XY-CUSTOM-ALIASES*) (foreach sym *XY-CUSTOM-ALIASES* (if (boundp sym) (set sym nil))))");
                sb.AppendLine("(setq *XY-CUSTOM-ALIASES* nil)");

                if (keyAliasMap != null)
                {
                    foreach (KeyValuePair<string, string> kv in _shortcutCommandTargets)
                    {
                        string aliasText;
                        if (!keyAliasMap.TryGetValue(kv.Key, out aliasText) || string.IsNullOrEmpty(aliasText)) continue;

                        string target = kv.Value;
                        string[] aliases = aliasText.Split(new char[] { ',', '，', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                        foreach (string a in aliases)
                        {
                            string alias = a.Trim().ToUpperInvariant();
                            if (string.IsNullOrEmpty(alias)) continue;
                            if (target.StartsWith("c:"))
                            {
                                sb.AppendLine(string.Format("(defun c:{0} () ({1}) (princ))", alias, target));
                            }
                            else
                            {
                                sb.AppendLine(string.Format("(defun c:{0} () (vl-cmdf \"{1}\") (princ))", alias, target));
                            }
                            sb.AppendLine(string.Format("(setq *XY-CUSTOM-ALIASES* (cons 'c:{0} *XY-CUSTOM-ALIASES*))", alias));
                        }
                    }
                }

                sb.AppendLine("(defun c:REKEY () (c:rekey))");
                sb.AppendLine("(defun c:rekey ( / sc )");
                sb.AppendLine(string.Format("  (setq sc (findfile \"{0}\"))", forwardLspPath));
                sb.AppendLine("  (if (null sc) (setq sc (findfile \"shortcuts.lsp\")))");
                sb.AppendLine("  (if (and sc (findfile sc)) (load sc nil))");
                sb.AppendLine("  (princ \"\\n[XY工具箱] 快捷键全套已刷新生效！\\n\")");
                sb.AppendLine("  (princ)");
                sb.AppendLine(")");
                sb.AppendLine("(princ)");

                File.WriteAllText(lspPath, sb.ToString(), System.Text.Encoding.GetEncoding("gb18030"));
            }
            catch { }
            return lspPath;
        }

        /// <summary>
        /// 在启动空闲与热重载时自动同步 shortcuts.ini -> shortcuts.lsp，并广播到全图与侧边栏面板
        /// </summary>
        public static string EnsureShortcutsSyncedFromIni(bool forceRegenerate, bool refreshPalette)
        {
            string lspPath = "";
            try
            {
                string iniPath = FindToolboxFile("shortcuts.ini");
                if (!string.IsNullOrEmpty(iniPath) && File.Exists(iniPath))
                {
                    string dir = Path.GetDirectoryName(iniPath);
                    lspPath = Path.Combine(dir, "shortcuts.lsp");
                    bool needRegen = forceRegenerate || !File.Exists(lspPath);
                    if (!needRegen)
                    {
                        try
                        {
                            if (File.GetLastWriteTimeUtc(iniPath) > File.GetLastWriteTimeUtc(lspPath).AddSeconds(1))
                            {
                                needRegen = true;
                            }
                        }
                        catch { }
                    }
                    if (needRegen)
                    {
                        Dictionary<string, string> rawMap = LoadShortcutIniRawMap();
                        if (rawMap.Count > 0)
                        {
                            lspPath = GenerateShortcutsLspFromMap(iniPath, rawMap);
                        }
                    }
                }
                else
                {
                    lspPath = FindToolboxFile("shortcuts.lsp");
                }

                if (!string.IsNullOrEmpty(lspPath) && File.Exists(lspPath))
                {
                    BroadcastLoadShortcutsLsp(lspPath);
                }
                if (refreshPalette)
                {
                    RefreshPaletteShortcuts();
                }
            }
            catch { }
            return lspPath;
        }

        [CommandMethod("XY_SYNC_SHORTCUTS")]
        public static void SyncShortcutsCommand()
        {
            EnsureShortcutsSyncedFromIni(false, true);
        }

        public static void RefreshLocalPaletteOnly()
        {
            try
            {
                if (_control != null && !_control.IsDisposed)
                {
                    _control.RefreshSectionsKeepState();
                    if (_paletteSet != null && _paletteSet.Visible && !_paletteSet.RolledUp)
                    {
                        int idealW = _control.GetOptimalPaletteWidth();
                        EnforceDockedPaletteWidth(_paletteSet, idealW);
                    }
                }
            }
            catch { }
        }

        public static void RefreshPaletteShortcuts()
        {
            RefreshLocalPaletteOnly();
            try
            {
                System.Reflection.Assembly selfAsm = typeof(Commands).Assembly;
                foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm == selfAsm || asm.FullName == null || !asm.FullName.StartsWith("XY_Toolbox", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        Type t = asm.GetType("XY_Deepening_Toolbox.Commands");
                        if (t != null)
                        {
                            System.Reflection.MethodInfo m = t.GetMethod("RefreshLocalPaletteOnly",
                                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                            if (m != null) m.Invoke(null, null);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 强制刷新并重建工作台面板
        [CommandMethod("XY_UPDATE_PANEL")]
        [CommandMethod("XYPANEL_V49")]
        [CommandMethod("XYREFRESH")]
        public static void ForceReloadPalette()
        {
            try
            {
                if (_paletteSet != null)
                {
                    while (_paletteSet.Count > 0)
                    {
                        try { _paletteSet.Remove(0); } catch { }
                    }
                    _control = new ToolboxControl();
                    _paletteSet.Add("XY工具箱", _control);
                    _paletteSet.Visible = true;
                    _paletteSet.RolledUp = false;
                    return;
                }
            }
            catch { }
            ShowToolboxPalette();
        }

        // 呼出/隐藏 工作台面板 (XGJ / XYGJ / XYSZ / ZYSZ / XYPANEL)
        // 首次打开自动固定吸附在 CAD 右侧，后续完全记忆用户使用习惯 (左侧/右侧吸附、折叠隐藏、悬浮等)
        [CommandMethod("XGJ")]
        [CommandMethod("XYGJ")]
        [CommandMethod("XYSZ")]
        [CommandMethod("ZYSZ")]
        [CommandMethod("XYPANEL")]
        public static void ShowToolboxPalette()
        {
            try
            {
                RestoreCadMainWindow();
                EnsureLspLoaded();

                PaletteSettings settings = PaletteStateManager.LoadSettings();

                if (_paletteSet == null)
                {
                    _isInitializing = true;

                    _control = new ToolboxControl();
                    int idealW = _control.GetOptimalPaletteWidth();
                    int targetW = (settings.Width >= idealW - 6 && settings.Width <= idealW + 24) ? settings.Width : idealW;
                    int targetH = (settings.Height >= 300 && settings.Height <= 2000) ? settings.Height : 650;

                    // 1. 创建 PaletteSet
                    Guid paletteId = new Guid("7F4A2B9C-5D1E-4A8F-9C3E-2B1A0D8F7E6A");
                    _paletteSet = new PaletteSet("XY工具箱", paletteId);
                    _paletteSet.Style = PaletteSetStyles.ShowAutoHideButton | 
                                        PaletteSetStyles.ShowCloseButton |
                                        PaletteSetStyles.ShowPropertiesMenu |
                                        PaletteSetStyles.Snappable;
                    _paletteSet.MinimumSize = new Size(70, 200);
                    _paletteSet.DockEnabled = DockSides.Right | DockSides.Left;

                    _paletteSet.Add("XY工具箱", _control);

                    // 2. 在 Dock 之前先设置精准测算的紧凑宽度，不遮挡文字且不留多余空白
                    try { _paletteSet.Size = new Size(targetW, targetH); } catch { }

                    // 3. 停靠方位预设
                    if (settings.DockSide == DockSides.Right || settings.DockSide == DockSides.Left)
                    {
                        try { _paletteSet.Dock = settings.DockSide; } catch { }
                    }
                    else
                    {
                        try
                        {
                            _paletteSet.Dock = DockSides.None;
                            int fx = (settings.FloatingX > 0 && settings.FloatingX < 3000) ? settings.FloatingX : 300;
                            int fy = (settings.FloatingY > 0 && settings.FloatingY < 2000) ? settings.FloatingY : 150;
                            _paletteSet.Location = new Point(fx, fy);
                        }
                        catch { }
                    }

                    _paletteSet.Visible = true;

                    // 4. 设置自动折叠隐藏 (AutoRollUp)
                    try
                    {
                        _paletteSet.AutoRollUp = settings.AutoRollUp;
                        if (settings.AutoRollUp)
                        {
                            _paletteSet.RolledUp = true;
                        }
                    }
                    catch { }

                    // 5. 挂接生命周期与用户交互事件（带防冲刷拦截）
                    if (!_paletteEventsHooked)
                    {
                        _paletteEventsHooked = true;
                        _paletteSet.StateChanged += (s, e) => { if (!_isInitializing) PaletteStateManager.SaveSettings(_paletteSet); };
                        _paletteSet.SizeChanged += (s, e) => { if (!_isInitializing) PaletteStateManager.SaveSettings(_paletteSet); };
                        _paletteSet.PaletteSetMoved += (s, e) => { if (!_isInitializing) PaletteStateManager.SaveSettings(_paletteSet); };
                        _paletteSet.Save += (s, e) => { if (!_isInitializing) PaletteStateManager.SaveSettings(_paletteSet); };
                        _paletteSet.Saving += (s, e) => { if (!_isInitializing) PaletteStateManager.SaveSettings(_paletteSet); };
                        _paletteSet.PaletteSetTitleBarLocationChange += (s, e) => { if (!_isInitializing) PaletteStateManager.SaveSettings(_paletteSet); };
                    }

                    // 6. 初始化完成，解除防冲刷锁
                    _isInitializing = false;

                    // 7. 首次运行或初始加载落盘固化
                    PaletteStateManager.SaveSettings(_paletteSet);
                    return;
                }

                _paletteSet.Text = "XY工具箱";
                if (_paletteSet.Count > 0)
                {
                    _paletteSet[0].Name = "XY工具箱";
                }

                // 用户再次敲击 XGJ / XYSZ 时的自愈与呼出逻辑：
                int idealExistingW = (_control != null) ? _control.GetOptimalPaletteWidth() : 146;
                int showTargetW = (settings.Width >= idealExistingW - 6 && settings.Width <= idealExistingW + 24) ? settings.Width : idealExistingW;

                if (!_paletteSet.Visible)
                {
                    _paletteSet.Visible = true;
                    _paletteSet.RolledUp = false;
                    EnforceDockedPaletteWidth(_paletteSet, showTargetW);
                    PaletteStateManager.SaveSettings(_paletteSet);
                }
                else if (_paletteSet.RolledUp)
                {
                    _paletteSet.RolledUp = false;
                    EnforceDockedPaletteWidth(_paletteSet, showTargetW);
                }
                else
                {
                    _paletteSet.Visible = false;
                    PaletteStateManager.SaveSettings(_paletteSet);
                }
            }
            catch
            {
                // 若极端环境下 AutoCAD 原生停靠容器报错，无缝自动降级为浮动工作台
                ToolboxFloatingForm.ToggleShow();
            }
        }

        // 快捷键设置窗口 (SETKEY / KJSZ / CFG)
        [CommandMethod("XKJ")]
        [CommandMethod("SETKEY")]
        [CommandMethod("KJSZ")]
        [CommandMethod("CFG")]
        public static void ShowShortcutConfigDialog()
        {
            EnsureLspLoaded();
            try
            {
                using (ShortcutConfigDialog dlg = new ShortcutConfigDialog())
                {
                    dlg.StartPosition = FormStartPosition.CenterScreen;
                    Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(dlg);
                }
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("打开快捷键面板失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // 图层合并独立可视化弹窗 (HB2 / HBDLG / XHB / LYRMERGE)
        [CommandMethod("XHB")]
        [CommandMethod("HB2")]
        [CommandMethod("HBDLG")]
        public static void ShowLayerMergeDialog()
        {
            EnsureLspLoaded();
            try
            {
                using (LayerMergeDialog dlg = new LayerMergeDialog())
                {
                    dlg.StartPosition = FormStartPosition.CenterScreen;
                    Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(dlg);
                }
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("打开图层合并面板失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        [LispFunction("xy_show_layermerge")]
        public static object LispShowLayerMergeDialog(ResultBuffer args)
        {
            ShowLayerMergeDialog();
            return null;
        }

        // 图层深度对比与智能合并系统 (LYCOMPARE / TCH_COMPARE / XYCOMPARE / LYC / XTC)
        [CommandMethod("XYCOMPARE")]
        [CommandMethod("LYC")]
        [CommandMethod("XTC")]
        [CommandMethod("LYCOMPARE")]
        [CommandMethod("TCH_COMPARE")]
        public static void ShowLayerCompareDialog()
        {
            EnsureLspLoaded();
            try
            {
                LayerCompareForm form = new LayerCompareForm();
                Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(form);
            }
            catch (System.Exception ex)
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Editor != null)
                {
                    doc.Editor.WriteMessage("\n[错误] LYCOMPARE 呼出失败: " + ex.Message);
                }
            }
        }

        // ========================================================
        // 双栏施工图图层智能对位工作台 (静态入口)
        // ========================================================
        public static void ShowLayerMappingWorkbenchCommand()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                LayerMappingWorkbench.Views.LayerMappingViewWindow.ShowWorkbench(doc.Database);
            }
            catch (System.Exception ex)
            {
                if (doc.Editor != null)
                {
                    doc.Editor.WriteMessage("\n[错误] 智能对位看板呼出失败: " + ex.Message + "\n");
                }
            }
        }

        // ========================================================
        // 外部参照（XREF）无感快改入口（支持 XCZ 热重载自动转发）
        // ========================================================
        [CommandMethod("XY_XREFEDIT")]
        public static void ShowXrefQuickEditCommand()
        {
            if (TryForwardToLatest("ShowXrefQuickEditCommand")) return;
            global::XY_Toolbox.XrefQuickEditWorkbench.XrefQuickEditFloatingBar.ShowBar();
        }

        public static void EnsureProxySaveHookCommand()
        {
            if (TryForwardToLatest("EnsureProxySaveHookCommand")) return;
            global::XY_Toolbox.XrefQuickEditWorkbench.XrefProxyEditEngine.EnsureSaveHookAttached();
        }

        // ========================================================
        // CAD “灵动岛”全局搜索器入口与一键永久自启开关 (XLD / XLD_AUTO)
        // ========================================================
        private static System.Reflection.Assembly FindOrLoadDynamicIslandAssembly(string appDir)
        {
            System.Reflection.Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                try
                {
                    if (string.Equals(loaded[i].GetName().Name, "CadDynamicIsland", StringComparison.OrdinalIgnoreCase))
                    {
                        return loaded[i];
                    }
                }
                catch { }
            }

            string[] candidates = new string[]
            {
                System.IO.Path.Combine(appDir, "DynamicIsland", "CadDynamicIsland.dll"),
                System.IO.Path.Combine(appDir, "CadDynamicIsland", "bin", "Release", "net48", "CadDynamicIsland.dll"),
                System.IO.Path.Combine(appDir, "CadDynamicIsland.dll")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (System.IO.File.Exists(candidates[i]))
                {
                    try
                    {
                        System.Reflection.Assembly asm = System.Reflection.Assembly.LoadFrom(candidates[i]);
                        if (asm != null)
                        {
                            Type entryType = asm.GetType("CadDynamicIsland.PluginEntry");
                            if (entryType != null)
                            {
                                object entry = Activator.CreateInstance(entryType);
                                System.Reflection.MethodInfo initMethod = entryType.GetMethod("Initialize");
                                if (initMethod != null) initMethod.Invoke(entry, null);
                            }
                            return asm;
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        public static void ShowDynamicIslandCommand()
        {
            if (TryForwardToLatest("ShowDynamicIslandCommand")) return;
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            try
            {
                string appDir = GetApplicationDirectory();
                System.Reflection.Assembly asm = FindOrLoadDynamicIslandAssembly(appDir);
                if (asm == null)
                {
                    System.Windows.Forms.MessageBox.Show(
                        "未找到 DynamicIsland\\CadDynamicIsland.dll 子插件文件。\n请检查插件目录是否完整或执行 XGX 在线更新补全。",
                        "CAD 灵动岛",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Warning);
                    return;
                }

                Type cmdType = asm.GetType("CadDynamicIsland.IslandCommands");
                if (cmdType != null)
                {
                    object cmdObj = Activator.CreateInstance(cmdType);
                    System.Reflection.MethodInfo showMethod = cmdType.GetMethod("CmdShowIsland");
                    if (showMethod != null) showMethod.Invoke(cmdObj, null);
                }
            }
            catch (System.Exception ex)
            {
                if (doc != null) doc.Editor.WriteMessage("\n[CAD 灵动岛] 启动失败: " + ex.Message);
            }
        }

        private static string PickFirstShortcut(Dictionary<string, string> hk, string key, string fallback)
        {
            string val;
            if (hk != null && hk.TryGetValue(key, out val) && !string.IsNullOrEmpty(val))
            {
                string[] parts = val.Split(',');
                if (parts.Length > 0 && !string.IsNullOrEmpty(parts[0].Trim()))
                {
                    return parts[0].Trim();
                }
            }
            return fallback;
        }

        public static void ExportToolboxCommandsForDynamicIsland(string appDir)
        {
            try
            {
                Dictionary<string, string> hk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string iniPath = System.IO.Path.Combine(appDir, "shortcuts.ini");
                if (System.IO.File.Exists(iniPath))
                {
                    string[] lines = System.IO.File.ReadAllLines(iniPath, System.Text.Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i].Trim();
                        if (string.IsNullOrEmpty(ln) || ln.StartsWith(";") || ln.StartsWith("[")) continue;
                        int eq = ln.IndexOf('=');
                        if (eq > 0)
                        {
                            hk[ln.Substring(0, eq).Trim()] = ln.Substring(eq + 1).Trim();
                        }
                    }
                }

                string dirPath = System.IO.Path.Combine(appDir, "DynamicIsland");
                if (!System.IO.Directory.Exists(dirPath)) System.IO.Directory.CreateDirectory(dirPath);
                string outFile = System.IO.Path.Combine(dirPath, "xy_toolbox_commands.txt");

                string[,] items = new string[,]
                {
                    { "图层合并", "XHB", PickFirstShortcut(hk, "CMD_MERGE", "XHB") },
                    { "极速合层", "XJH", PickFirstShortcut(hk, "CMD_MERGE_QUICK", "XJH") },
                    { "清理空层", "XQTC", PickFirstShortcut(hk, "CMD_LAYER_PURGE", "XQTC") },
                    { "穿透冻结", "XY_FREEZE", PickFirstShortcut(hk, "CMD_FREEZE_DEEP", "XDJ") },
                    { "逐步解冻", "XY_THAW", PickFirstShortcut(hk, "CMD_FREEZE_THAW", "XJD") },
                    { "图元探测", "XTC", PickFirstShortcut(hk, "CMD_DETECT", "XTC") },
                    { "图层对比", "LYCOMPARE", PickFirstShortcut(hk, "CMD_LAYER_COMPARE", "XCDB") },
                    { "智能对位工作台", "LMW_WORKBENCH", PickFirstShortcut(hk, "CMD_LAYER_WORKBENCH", "XDB") },
                    { "视口图层", "XY_VPOVERRIDE", PickFirstShortcut(hk, "CMD_VP_OVERRIDE", "XST") },
                    { "视口移植", "LMW_VPCLONE", PickFirstShortcut(hk, "CMD_VP_CLONE", "XSYZ") },
                    { "智能文字选择", "XTX", "XTX" },
                    { "文字看板", "XY_TEXTFILTER", "XTXD" },
                    { "字体修复工作台", "XY_FONTFIX", "XZT" },
                    { "穿透删除", "KSC", PickFirstShortcut(hk, "CMD_BLOCK_ERASE", "XSC") },
                    { "穿透复制", "KFZ", PickFirstShortcut(hk, "CMD_BLOCK_COPY", "XKFZ") },
                    { "块内改色与线型", "XY_BLOCKSTYLE", PickFirstShortcut(hk, "CMD_BLOCK_STYLE", "XKS") },
                    { "虚线比例调节", "XXBL", "XXBL" },
                    { "翻正反字", "XY_FIXTEXT", PickFirstShortcut(hk, "CMD_FIX_TEXT", "XFZ") },
                    { "块字转正", "XKZZ", PickFirstShortcut(hk, "CMD_BLOCK_ATTR_UPRIGHT", "XKZ") },
                    { "图块文字纠偏面板", "XZZ", PickFirstShortcut(hk, "CMD_UPRIGHT_PANEL", "XZZ") },
                    { "原位编块", "XSTRETCH", PickFirstShortcut(hk, "CMD_BLOCK_STRETCH", "XKB") },
                    { "门窗编号精修", "XY_MOVETEXT", PickFirstShortcut(hk, "CMD_MOVE_TEXT", "XMC") },
                    { "图块归零", "XGL", PickFirstShortcut(hk, "CMD_BLOCK_ZERO", "XGL") },
                    { "外参快改", "XY_XREFEDIT", PickFirstShortcut(hk, "CMD_XREF_QUICKEDIT", "XGW") },
                    { "视口重置", "SK0", "SK0" },
                    { "深度清理", "XQL", "XQL" },
                    { "智能图纸对比", "XYDB", "XYDB" },
                    { "施工图工时统计", "XYGS", "XYGS" },
                    { "施工图智能翻图", "XY_WORKFLOW", "XYFT" },
                    { "智能输入切换", "XSRF", PickFirstShortcut(hk, "CMD_IME", "XSR") },
                    { "快捷设置", "XKJ", "XKJ" },
                    { "程序热重载", "XYLOAD", PickFirstShortcut(hk, "CMD_RELOAD", "XCZ") },
                    { "在线更新", "XY_UPDATE", PickFirstShortcut(hk, "CMD_UPDATE", "XGX") }
                };

                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                for (int i = 0; i < items.GetLength(0); i++)
                {
                    sb.AppendLine(items[i, 0] + "|" + items[i, 1] + "|XY工具箱|" + items[i, 2]);
                }
                System.IO.File.WriteAllText(outFile, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch { }
        }

        [CommandMethod("XLD_AUTO")]
        public static void ToggleDynamicIslandAutoloadCommand()
        {
            if (TryForwardToLatest("ToggleDynamicIslandAutoloadCommand")) return;
            try
            {
                string appDir = GetApplicationDirectory();
                string dirPath = System.IO.Path.Combine(appDir, "DynamicIsland");
                if (!System.IO.Directory.Exists(dirPath))
                {
                    System.IO.Directory.CreateDirectory(dirPath);
                }

                string disabledFlag = System.IO.Path.Combine(dirPath, "autoload_disabled.flag");
                bool isCurrentlyDisabled = System.IO.File.Exists(disabledFlag);

                if (isCurrentlyDisabled)
                {
                    System.IO.File.Delete(disabledFlag);
                    ShowDynamicIslandCommand();
                    System.Windows.Forms.MessageBox.Show(
                        "已开启【CAD 灵动岛】永久开机自启！\n\n以后每次打开 AutoCAD 都会自动在顶部中央加载显示灵动岛。",
                        "灵动岛自启设置",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
                else
                {
                    System.IO.File.WriteAllText(disabledFlag, "disabled");
                    System.Windows.Forms.MessageBox.Show(
                        "已关闭【CAD 灵动岛】开机自启（下次启动 CAD 生效）。\n\n若需临时使用，仍可随时点击工具箱「灵动岛」按钮按需唤醒。",
                        "灵动岛自启设置",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
            }
            catch (System.Exception ex)
            {
                System.Windows.Forms.MessageBox.Show("切换灵动岛自启状态失败: " + ex.Message, "错误", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            }
        }

        // ========================================================
        // 外部 DWG 视口无损移植引擎 (静态入口)
        // ========================================================
        public static void ShowViewportCloneCommand()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            try
            {
                // 确保恢复 AutoCAD FILEDIA 系统变量为 1
                try
                {
                    object fileDia = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("FILEDIA");
                    if (fileDia != null && Convert.ToInt32(fileDia) == 0)
                    {
                        Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("FILEDIA", 1);
                    }
                }
                catch { }

                // 使用原生 Windows 对话框，彻底杜绝命令行被拦截或 FILEDIA=0 导致无法弹窗
                System.Windows.Forms.OpenFileDialog dlg = new System.Windows.Forms.OpenFileDialog();
                dlg.Title = "选择源标准图纸 (提取视口)";
                dlg.Filter = "AutoCAD 图纸 (*.dwg)|*.dwg|所有文件 (*.*)|*.*";
                dlg.Multiselect = false;

                try
                {
                    Database curDb = HostApplicationServices.WorkingDatabase;
                    if (curDb != null && !string.IsNullOrEmpty(curDb.Filename))
                    {
                        string dir = Path.GetDirectoryName(curDb.Filename);
                        if (Directory.Exists(dir))
                        {
                            dlg.InitialDirectory = dir;
                        }
                    }
                }
                catch { }

                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }

                LayerMappingWorkbench.Views.ViewportCloneDialog.ShowDialog(dlg.FileName);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[错误] 视口无损移植引擎呼出失败: " + ex.Message + "\n");
            }
        }

        // ========================================================
        // 极速套用上次方案一键翻图 (XFT / HBL / FLIPNOW / QUICKFLIP)
        // 纯内存级无黑屏秒级套用上次规则，支持图层合并、同名块重定义与视口继承
        // ========================================================
        [CommandMethod("XFT")]
        [CommandMethod("HBL")]
        [CommandMethod("FLIPNOW")]
        [CommandMethod("QUICKFLIP")]
        public static void QuickFlipLastPresetCommand()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            try
            {
                using (doc.LockDocument())
                {
                    MergeReport report = LayerDeepMergeService.QuickApplyLastPreset(doc.Database);
                    ed.WriteMessage("\n" + report.SummaryMessage + "\n");
                    doc.Editor.UpdateScreen();
                }
            }
            catch (System.Exception ex)
            {
                if (ed != null) ed.WriteMessage("\n[错误] 一键翻图执行异常: " + ex.Message + "\n");
            }
        }

        // 一键极速安全移除未使用空图层 (XQTC / PURGEUNUSED)
        [CommandMethod("XQTC")]
        [CommandMethod("PURGEUNUSED")]
        public static void PurgeUnusedLayersCommand()
        {
            EnsureLspLoaded();
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Editor ed = doc.Editor;
                PurgeReport report = LayerPurgeService.PurgeUnusedLayers(doc.Database);
                if (ed != null)
                {
                    ed.WriteMessage("\n" + report.SummaryMessage);
                }
            }
            catch (System.Exception ex)
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Editor != null)
                {
                    doc.Editor.WriteMessage("\n[错误] XQTC 清理失败: " + ex.Message);
                }
            }
        }



        // ========================================================
        // 极速图层合并 (免弹窗纯命令行点选: HB1 / XJH / FASTMERGE)
        // 纯内存直接事务操作，0.005秒完成，彻底告别 CTAB/空间切换、绝无 Regen 黑屏！
        // ========================================================
        private static string _lastQuickTargetLayer = null;

        [CommandMethod("XJH")]
        [CommandMethod("HB1")]
        [CommandMethod("FASTMERGE")]
        public static void FastLayerMergeQuickCmd()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            string srcLayer = null;
            string tarLayer = null;

            // 1. 点选源图层图元 (支持穿透视口和块嵌套)
            PromptNestedEntityOptions opt1 = new PromptNestedEntityOptions("\n>> 请在图面上点选【源图层】图元 (按ESC退出): ");
            opt1.AllowNone = false;
            PromptNestedEntityResult res1 = ed.GetNestedEntity(opt1);
            if (res1.Status != PromptStatus.OK) return;

            using (doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Entity ent = tr.GetObject(res1.ObjectId, OpenMode.ForRead) as Entity;
                    if (ent != null)
                    {
                        srcLayer = ent.Layer;
                        if (string.Equals(srcLayer, "0", StringComparison.OrdinalIgnoreCase))
                        {
                            ObjectId[] conts = res1.GetContainers();
                            if (conts != null && conts.Length > 0)
                            {
                                Entity pEnt = tr.GetObject(conts[0], OpenMode.ForRead) as Entity;
                                if (pEnt != null && !string.IsNullOrEmpty(pEnt.Layer))
                                    srcLayer = pEnt.Layer;
                            }
                        }
                    }
                    tr.Commit();
                }
            }

            if (string.IsNullOrEmpty(srcLayer))
            {
                ed.WriteMessage("\n[提示] 未能识别源图层。\n");
                return;
            }

            ed.WriteMessage(string.Format(" -> 源图层: [{0}]", srcLayer));

            // 2. 点选目标图层图元
            string lastTar = _lastQuickTargetLayer;
            string prompt2 = string.IsNullOrEmpty(lastTar)
                ? "\n>> 请点选【目标图层】图元: "
                : string.Format("\n>> 请点选【目标图层】图元 (回车直接采用: [{0}]): ", lastTar);

            PromptNestedEntityOptions opt2 = new PromptNestedEntityOptions(prompt2);
            opt2.AllowNone = true;
            PromptNestedEntityResult res2 = ed.GetNestedEntity(opt2);

            if (res2.Status == PromptStatus.None)
            {
                if (!string.IsNullOrEmpty(lastTar))
                {
                    tarLayer = lastTar;
                }
                else return;
            }
            else if (res2.Status == PromptStatus.OK)
            {
                using (doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        Entity ent = tr.GetObject(res2.ObjectId, OpenMode.ForRead) as Entity;
                        if (ent != null)
                        {
                            tarLayer = ent.Layer;
                            if (string.Equals(tarLayer, "0", StringComparison.OrdinalIgnoreCase))
                            {
                                ObjectId[] conts = res2.GetContainers();
                                if (conts != null && conts.Length > 0)
                                {
                                    Entity pEnt = tr.GetObject(conts[0], OpenMode.ForRead) as Entity;
                                    if (pEnt != null && !string.IsNullOrEmpty(pEnt.Layer))
                                        tarLayer = pEnt.Layer;
                                }
                            }
                        }
                        tr.Commit();
                    }
                }
            }
            else
            {
                return;
            }

            if (string.IsNullOrEmpty(tarLayer))
            {
                ed.WriteMessage("\n[提示] 未能获取目标图层。\n");
                return;
            }

            if (string.Equals(srcLayer, tarLayer, StringComparison.OrdinalIgnoreCase))
            {
                ed.WriteMessage("\n[提示] 源图层与目标图层相同，无需合并。\n");
                return;
            }

            _lastQuickTargetLayer = tarLayer;

            // 3. 极速纯内存合并 (零空间切换，零黑屏)
            int entCount = 0;
            int vpCount = 0;
            bool ok = LayerMergeDialog.FastLayerMerge(srcLayer, tarLayer, true, true, out entCount, out vpCount);
            if (ok)
            {
                ed.WriteMessage(string.Format("\n★ [XY工具箱] 极速合并成功: [{0}] -> [{1}] (处理图元: {2}, 视口同步: {3} | 已自动叠加记录到本次工作流)\n",
                    srcLayer, tarLayer, entCount, vpCount));
            }
            else
            {
                ed.WriteMessage("\n[提示] 合并执行未完成或图层不存在。\n");
            }
        }

        // ========================================================
        // 输入法智能自动切换控制 (IME / XSRF)
        // 完美复刻老李作品：画图快捷键全自动英文，文字编辑全自动中文！
        // ========================================================
        [CommandMethod("XSR")]
        [CommandMethod("XSRF")]
        [CommandMethod("IME")]
        public static void ToggleImeCommand()
        {
            ImeAutoSwitchManager.ToggleOrReport();
        }

        // ========================================================
        // 核心突破：原位编块·免进编辑静默穿透拉伸/移动 (XKB / XLS / XSTRETCH)
        // 颠覆传统 REFEDIT / BEDIT 模式：
        // 1. 彻底告别双击、弹窗、变暗变灰与 REFCLOSE 繁琐流程！
        // 2. 外部直接交叉框选(Crossing Window)：像普通未成块线条一样直接 S 拉伸或 M 移动
        // 3. 几何逆矩阵(Inverse Matrix)精准逆映射到图块内部坐标系，自动识别框内顶点
        // 4. 支持【仅改当前(S)】与【全部联动(A)】双模式，默认仅改当前，绝不误改全图其他同名块
        // 5. 穿透拉伸线段、多段线、圆弧、文字、标注、嵌套块等，毫秒级无感静默更新
        // ========================================================
        private static bool _stretchOnlyCurrentInstance = true; // 默认仅改当前选中图块

        [CommandMethod("XKB")]
        [CommandMethod("XLS")]
        [CommandMethod("XSTRETCH")]
        public static void FastBlockStretchCommand()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // 1. 获取交叉框选区域 (角点1 与 角点2)
            Point3d corner1;
            while (true)
            {
                string modeStr = _stretchOnlyCurrentInstance ? "仅改当前(S)" : "全局联动(A)";
                PromptPointOptions ppo1 = new PromptPointOptions(string.Format("\n>> [XY工具箱·穿透编块] 请框选要拉伸的块内图元 [模式切换: S仅改当前 / A全部联动] <当前: {0}>: ", modeStr));
                ppo1.Keywords.Add("S", "S", "仅改当前(S)");
                ppo1.Keywords.Add("A", "A", "全局联动(A)");
                ppo1.AllowNone = false;

                PromptPointResult ppr1 = ed.GetPoint(ppo1);
                if (ppr1.Status == PromptStatus.Keyword)
                {
                    if (ppr1.StringResult == "S")
                    {
                        _stretchOnlyCurrentInstance = true;
                        ed.WriteMessage("\n★ 已切换为【仅改当前】模式：仅修改所选图块，绝不影响图纸中其他同名图块。\n");
                    }
                    else if (ppr1.StringResult == "A")
                    {
                        _stretchOnlyCurrentInstance = false;
                        ed.WriteMessage("\n★ 已切换为【全局联动】模式：修改将同步更新图纸中所有同名图块。\n");
                    }
                    continue;
                }
                if (ppr1.Status != PromptStatus.OK) return;
                corner1 = ppr1.Value;
                break;
            }

            PromptCornerOptions pco = new PromptCornerOptions("\n>> 指定对角点 (拉框交叉框选需拉伸的线条/端点): ", corner1);
            pco.UseDashedLine = true;
            PromptPointResult ppr2 = ed.GetCorner(pco);
            if (ppr2.Status != PromptStatus.OK) return;
            Point3d corner2 = ppr2.Value;

            double minX = Math.Min(corner1.X, corner2.X);
            double maxX = Math.Max(corner1.X, corner2.X);
            double minY = Math.Min(corner1.Y, corner2.Y);
            double maxY = Math.Max(corner1.Y, corner2.Y);

            // 2. 选择框选区域内相交的图元 (Crossing Selection)
            PromptSelectionResult selRes = ed.SelectCrossingWindow(corner1, corner2);
            if (selRes.Status != PromptStatus.OK || selRes.Value == null || selRes.Value.Count == 0)
            {
                ed.WriteMessage("\n[提示] 未框选到任何图元。\n");
                return;
            }

            // 3. 用户指定位移基点与目标点 (带原生动态橡皮筋线)
            PromptPointOptions ppoBase = new PromptPointOptions("\n>> 指定拉伸基点: ");
            ppoBase.AllowNone = false;
            PromptPointResult pprBase = ed.GetPoint(ppoBase);
            if (pprBase.Status != PromptStatus.OK) return;
            Point3d basePt = pprBase.Value;

            PromptPointOptions ppoDest = new PromptPointOptions("\n>> 指定第二点 (可直接输入拉伸距离或捕捉目标点): ");
            ppoDest.UseBasePoint = true;
            ppoDest.BasePoint = basePt;
            PromptPointResult pprDest = ed.GetPoint(ppoDest);
            if (pprDest.Status != PromptStatus.OK) return;
            Point3d destPt = pprDest.Value;

            Vector3d wcsVector = destPt - basePt;
            if (wcsVector.Length < 1e-6)
            {
                ed.WriteMessage("\n[提示] 位移量为 0，操作已取消。\n");
                return;
            }

            // 4. 执行穿透拉伸核心逻辑
            int totalModified = 0;
            using (doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    HashSet<ObjectId> processedBlocks = new HashSet<ObjectId>();

                    foreach (SelectedObject so in selRes.Value)
                    {
                        if (so == null || so.ObjectId == ObjectId.Null) continue;
                        Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;

                        BlockReference br = ent as BlockReference;
                        if (br != null)
                        {
                            // A. 穿透图块内部进行拉伸
                            ObjectId targetBtrId = br.BlockTableRecord;
                            if (processedBlocks.Contains(br.ObjectId)) continue;
                            processedBlocks.Add(br.ObjectId);

                            // 若处于“仅改当前”模式且该块在图纸中存在多个实例，则静默克隆为独立块定义
                            if (_stretchOnlyCurrentInstance)
                            {
                                targetBtrId = EnsureUniqueBlockDefinition(tr, db, bt, br);
                            }

                            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(targetBtrId, OpenMode.ForWrite);
                            int modInBlock = StretchEntitiesInBlock(tr, btr, br.BlockTransform, minX, maxX, minY, maxY, wcsVector);
                            if (modInBlock > 0)
                            {
                                br.UpgradeOpen();
                                br.RecordGraphicsModified(true);
                                totalModified += modInBlock;
                            }
                        }
                        else
                        {
                            // B. 普通非块图元同步拉伸 (实现框选无感混编)
                            int modEnt = StretchOrdinaryEntity(tr, ent, minX, maxX, minY, maxY, wcsVector);
                            totalModified += modEnt;
                        }
                    }

                    tr.Commit();
                }
            }

            doc.Editor.UpdateScreen();
            ed.WriteMessage(string.Format("\n★ [XY工具箱] 原位编块穿透拉伸完成！共精准调整 {0} 个图元顶点 (位移: X={1:0.##}, Y={2:0.##})\n",
                totalModified, wcsVector.X, wcsVector.Y));
        }

        private static bool IsPointIn2DBox(Point3d pt, double minX, double maxX, double minY, double maxY, double tol = 1e-4)
        {
            return pt.X >= minX - tol && pt.X <= maxX + tol &&
                   pt.Y >= minY - tol && pt.Y <= maxY + tol;
        }

        private static ObjectId EnsureUniqueBlockDefinition(Transaction tr, Database db, BlockTable bt, BlockReference br)
        {
            try
            {
                ObjectId originalBtrId = br.BlockTableRecord;
                BlockTableRecord origBtr = (BlockTableRecord)tr.GetObject(originalBtrId, OpenMode.ForRead);

                if (origBtr.IsLayout || origBtr.IsAnonymous) return originalBtrId;

                ObjectIdCollection refs = origBtr.GetBlockReferenceIds(true, true);
                if (refs.Count <= 1)
                {
                    return originalBtrId;
                }

                string baseName = origBtr.Name;
                int idx = 1;
                string newName;
                while (true)
                {
                    newName = string.Format("{0}_X{1}", baseName, idx);
                    if (!bt.Has(newName)) break;
                    idx++;
                }

                bt.UpgradeOpen();
                BlockTableRecord newBtr = (BlockTableRecord)origBtr.Clone();
                newBtr.Name = newName;
                ObjectId newBtrId = bt.Add(newBtr);
                tr.AddNewlyCreatedDBObject(newBtr, true);

                br.UpgradeOpen();
                br.BlockTableRecord = newBtrId;
                return newBtrId;
            }
            catch
            {
                return br.BlockTableRecord;
            }
        }

        private static int StretchEntitiesInBlock(Transaction tr, BlockTableRecord btr, Matrix3d blkTransform, double minX, double maxX, double minY, double maxY, Vector3d wcsVector)
        {
            int count = 0;
            try
            {
                Matrix3d invMat = blkTransform.Inverse();
                Vector3d blkVector = (Point3d.Origin + wcsVector).TransformBy(invMat) - Point3d.Origin.TransformBy(invMat);

                foreach (ObjectId entId in btr)
                {
                    Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;

                    // 1. 直线 (Line)
                    Line line = ent as Line;
                    if (line != null)
                    {
                        Point3d p1Wcs = line.StartPoint.TransformBy(blkTransform);
                        Point3d p2Wcs = line.EndPoint.TransformBy(blkTransform);
                        bool in1 = IsPointIn2DBox(p1Wcs, minX, maxX, minY, maxY);
                        bool in2 = IsPointIn2DBox(p2Wcs, minX, maxX, minY, maxY);

                        if (in1 && in2)
                        {
                            line.UpgradeOpen();
                            line.StartPoint += blkVector;
                            line.EndPoint += blkVector;
                            line.RecordGraphicsModified(true);
                            count++;
                        }
                        else if (in1 && !in2)
                        {
                            line.UpgradeOpen();
                            line.StartPoint += blkVector;
                            line.RecordGraphicsModified(true);
                            count++;
                        }
                        else if (!in1 && in2)
                        {
                            line.UpgradeOpen();
                            line.EndPoint += blkVector;
                            line.RecordGraphicsModified(true);
                            count++;
                        }
                        continue;
                    }

                    // 2. 轻量多段线 (Polyline / LWPolyline)
                    Autodesk.AutoCAD.DatabaseServices.Polyline pl = ent as Autodesk.AutoCAD.DatabaseServices.Polyline;
                    if (pl != null)
                    {
                        bool modified = false;
                        for (int i = 0; i < pl.NumberOfVertices; i++)
                        {
                            Point2d v2d = pl.GetPoint2dAt(i);
                            Point3d vWcs = (new Point3d(v2d.X, v2d.Y, pl.Elevation)).TransformBy(blkTransform);
                            if (IsPointIn2DBox(vWcs, minX, maxX, minY, maxY))
                            {
                                if (!modified) { pl.UpgradeOpen(); modified = true; }
                                Point2d newV2d = new Point2d(v2d.X + blkVector.X, v2d.Y + blkVector.Y);
                                pl.SetPointAt(i, newV2d);
                                count++;
                            }
                        }
                        if (modified) pl.RecordGraphicsModified(true);
                        continue;
                    }

                    // 3. 圆弧 (Arc)
                    Arc arc = ent as Arc;
                    if (arc != null)
                    {
                        Point3d centerWcs = arc.Center.TransformBy(blkTransform);
                        Point3d startWcs = arc.StartPoint.TransformBy(blkTransform);
                        Point3d endWcs = arc.EndPoint.TransformBy(blkTransform);
                        if (IsPointIn2DBox(centerWcs, minX, maxX, minY, maxY) &&
                            IsPointIn2DBox(startWcs, minX, maxX, minY, maxY) &&
                            IsPointIn2DBox(endWcs, minX, maxX, minY, maxY))
                        {
                            arc.UpgradeOpen();
                            arc.Center += blkVector;
                            arc.RecordGraphicsModified(true);
                            count++;
                        }
                        continue;
                    }

                    // 4. 圆 (Circle)
                    Circle circle = ent as Circle;
                    if (circle != null)
                    {
                        Point3d cWcs = circle.Center.TransformBy(blkTransform);
                        if (IsPointIn2DBox(cWcs, minX, maxX, minY, maxY))
                        {
                            circle.UpgradeOpen();
                            circle.Center += blkVector;
                            circle.RecordGraphicsModified(true);
                            count++;
                        }
                        continue;
                    }

                    // 5. 文字 (DBText / MText)
                    DBText txt = ent as DBText;
                    if (txt != null)
                    {
                        Point3d posWcs = txt.Position.TransformBy(blkTransform);
                        if (IsPointIn2DBox(posWcs, minX, maxX, minY, maxY))
                        {
                            txt.UpgradeOpen();
                            txt.Position += blkVector;
                            if (txt.HorizontalMode != TextHorizontalMode.TextLeft || txt.VerticalMode != TextVerticalMode.TextBase)
                            {
                                txt.AlignmentPoint += blkVector;
                            }
                            txt.RecordGraphicsModified(true);
                            count++;
                        }
                        continue;
                    }
                    MText mtxt = ent as MText;
                    if (mtxt != null)
                    {
                        Point3d locWcs = mtxt.Location.TransformBy(blkTransform);
                        if (IsPointIn2DBox(locWcs, minX, maxX, minY, maxY))
                        {
                            mtxt.UpgradeOpen();
                            mtxt.Location += blkVector;
                            mtxt.RecordGraphicsModified(true);
                            count++;
                        }
                        continue;
                    }

                    // 6. 尺寸标注 (Dimension)
                    Dimension dim = ent as Dimension;
                    if (dim != null)
                    {
                        dim.UpgradeOpen();
                        dim.TransformBy(Matrix3d.Displacement(blkVector));
                        dim.RecordGraphicsModified(true);
                        count++;
                        continue;
                    }

                    // 7. 嵌套子块 (BlockReference)
                    BlockReference subBr = ent as BlockReference;
                    if (subBr != null)
                    {
                        Point3d posWcs = subBr.Position.TransformBy(blkTransform);
                        if (IsPointIn2DBox(posWcs, minX, maxX, minY, maxY))
                        {
                            subBr.UpgradeOpen();
                            subBr.Position += blkVector;
                            subBr.RecordGraphicsModified(true);
                            count++;
                        }
                        continue;
                    }
                }
            }
            catch { }
            return count;
        }

        private static int StretchOrdinaryEntity(Transaction tr, Entity ent, double minX, double maxX, double minY, double maxY, Vector3d wcsVector)
        {
            int count = 0;
            try
            {
                Line line = ent as Line;
                if (line != null)
                {
                    bool in1 = IsPointIn2DBox(line.StartPoint, minX, maxX, minY, maxY);
                    bool in2 = IsPointIn2DBox(line.EndPoint, minX, maxX, minY, maxY);
                    if (in1 && in2)
                    {
                        line.UpgradeOpen();
                        line.StartPoint += wcsVector;
                        line.EndPoint += wcsVector;
                        line.RecordGraphicsModified(true);
                        count++;
                    }
                    else if (in1 && !in2)
                    {
                        line.UpgradeOpen();
                        line.StartPoint += wcsVector;
                        line.RecordGraphicsModified(true);
                        count++;
                    }
                    else if (!in1 && in2)
                    {
                        line.UpgradeOpen();
                        line.EndPoint += wcsVector;
                        line.RecordGraphicsModified(true);
                        count++;
                    }
                    return count;
                }

                Autodesk.AutoCAD.DatabaseServices.Polyline pl = ent as Autodesk.AutoCAD.DatabaseServices.Polyline;
                if (pl != null)
                {
                    bool modified = false;
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                    {
                        Point2d v2d = pl.GetPoint2dAt(i);
                        Point3d pt3d = new Point3d(v2d.X, v2d.Y, pl.Elevation);
                        if (IsPointIn2DBox(pt3d, minX, maxX, minY, maxY))
                        {
                            if (!modified) { pl.UpgradeOpen(); modified = true; }
                            pl.SetPointAt(i, new Point2d(v2d.X + wcsVector.X, v2d.Y + wcsVector.Y));
                            count++;
                        }
                    }
                    if (modified) pl.RecordGraphicsModified(true);
                    return count;
                }

                if (ent.Bounds.HasValue)
                {
                    Extents3d ext = ent.Bounds.Value;
                    if (IsPointIn2DBox(ext.MinPoint, minX, maxX, minY, maxY) && IsPointIn2DBox(ext.MaxPoint, minX, maxX, minY, maxY))
                    {
                        ent.UpgradeOpen();
                        ent.TransformBy(Matrix3d.Displacement(wcsVector));
                        ent.RecordGraphicsModified(true);
                        count++;
                    }
                }
            }
            catch { }
            return count;
        }


        // ========================================================
        // 图块镜像反字智能穿透纠偏 (FZW / XFZ / CORRECTTEXT)
        // 核心技术特性：
        // 1. 负负得正几何补偿：穿透检测被镜像（MI）图块内部的属性字/普通字，智能施加反向镜像标志
        // 2. 几何中心严格锁定：翻转前后自动计算世界坐标系（WCS）几何包围盒中心，反向补偿位移向量，文字原地翻转绝不位移
        // 3. 智能分支克隆保护：当图块内普通文字被修改时，若图纸存在其他正常引用的块，自动创建独立克隆分支，绝不破坏正常图块
        // 4. 大面积极速批量框选：支持框选成百上千个图块与独立文字，秒级自动识别反字并纠偏，正常图块自动跳过
        // ========================================================
        [CommandMethod("FZW")]
        [CommandMethod("XFZ")]
        [CommandMethod("CORRECTTEXT")]
        [CommandMethod("XY_FIXTEXT")]
        public static void CorrectMirroredBlockText()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n>> 请框选或点选需要翻正文字的图块或文字 (支持大面积框选，按ESC或回车结束): ";
            pso.AllowDuplicates = false;

            TypedValue[] tvs = new TypedValue[]
            {
                new TypedValue((int)DxfCode.Operator, "<OR"),
                new TypedValue((int)DxfCode.Start, "INSERT"),
                new TypedValue((int)DxfCode.Start, "TEXT"),
                new TypedValue((int)DxfCode.Start, "MTEXT"),
                new TypedValue((int)DxfCode.Start, "MULTILEADER"),
                new TypedValue((int)DxfCode.Operator, "OR>")
            };
            SelectionFilter filter = new SelectionFilter(tvs);

            PromptSelectionResult psr = ed.GetSelection(pso, filter);
            if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
            {
                return;
            }

            List<ObjectId> selectedIds = new List<ObjectId>();
            foreach (SelectedObject so in psr.Value)
            {
                if (so != null && !so.ObjectId.IsNull)
                {
                    selectedIds.Add(so.ObjectId);
                }
            }

            XY_Toolbox.BlockTextUprightEngine.UprightSummary summary = null;
            using (doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    summary = XY_Toolbox.BlockTextUprightEngine.CorrectAllTextAndBlocks(doc, tr, selectedIds, false);
                    tr.Commit();
                }
            }

            if (summary != null)
            {
                ed.WriteMessage(string.Format(
                    "\n=======================================================\n" +
                    "[XY工具箱] 翻正反字 / 块内转正处理完毕 (XFZ)！\n" +
                    "  • 扫描图元: {0} 个\n" +
                    "  • 成功转正/翻正: {1} 处 (属性: {2}, 块内文字: {3}, 散落文字: {4}, 引线: {5})\n" +
                    "=======================================================\n",
                    summary.ScannedCount, summary.TotalFixed,
                    summary.AttrFixed, summary.BlockTextFixed, summary.LooseFixed, summary.MLeaderFixed));
            }
        }

        /// <summary>
        /// 供后台实时自动守卫调用的静默镜像反字纠偏方法（保持原有纯消镜像行为，不干扰圆框属性重排）
        /// </summary>
        public static void CorrectMirroredObjectIds(Document doc, IEnumerable<ObjectId> ids)
        {
            if (doc == null || ids == null) return;
            Database db = doc.Database;
            try
            {
                using (doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    foreach (ObjectId objId in ids)
                    {
                        if (objId.IsNull || objId.IsErased) continue;
                        DBObject dbObj = tr.GetObject(objId, OpenMode.ForRead);
                        BlockReference blkRef = dbObj as BlockReference;
                        if (blkRef != null)
                        {
                            ObjectId btrId = blkRef.IsDynamicBlock ? blkRef.DynamicBlockTableRecord : blkRef.BlockTableRecord;
                            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;

                            if (blkRef.AttributeCollection != null && blkRef.AttributeCollection.Count > 0)
                            {
                                foreach (ObjectId attId in blkRef.AttributeCollection)
                                {
                                    AttributeReference attRef = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                                    if (attRef != null)
                                    {
                                        RestoreAttributeTextToPreMirror(blkRef, attRef, btr, tr, db);
                                    }
                                }
                            }
                            FixBlockDefinitionTextInternal(blkRef, tr, db, bt);
                        }
                        else
                        {
                            DBText txt = dbObj as DBText;
                            if (txt != null && (txt.IsMirroredInX ^ txt.IsMirroredInY))
                            {
                                FlipTextInPlacePreservingCenter(txt, db);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        private static void FlipTextInPlacePreservingCenter(DBText txt, Database db)
        {
            if (txt == null) return;
            bool hasOldCenter = false;
            Point3d oldCenter = Point3d.Origin;
            try
            {
                Extents3d oldExt = txt.GeometricExtents;
                oldCenter = new Point3d(
                    (oldExt.MinPoint.X + oldExt.MaxPoint.X) * 0.5,
                    (oldExt.MinPoint.Y + oldExt.MaxPoint.Y) * 0.5,
                    (oldExt.MinPoint.Z + oldExt.MaxPoint.Z) * 0.5);
                hasOldCenter = true;
            }
            catch { }

            txt.UpgradeOpen();
            txt.IsMirroredInX = false;
            txt.IsMirroredInY = false;
            try { txt.AdjustAlignment(db); } catch { }

            if (hasOldCenter)
            {
                try
                {
                    Extents3d newExt = txt.GeometricExtents;
                    Point3d newCenter = new Point3d(
                        (newExt.MinPoint.X + newExt.MaxPoint.X) * 0.5,
                        (newExt.MinPoint.Y + newExt.MaxPoint.Y) * 0.5,
                        (newExt.MinPoint.Z + newExt.MaxPoint.Z) * 0.5);
                    Vector3d delta = oldCenter - newCenter;
                    if (delta.Length > 1e-4)
                    {
                        txt.TransformBy(Matrix3d.Displacement(delta));
                    }
                }
                catch { }
            }
        }

        private static bool RestoreAttributeTextToPreMirror(BlockReference blkRef, AttributeReference attRef, BlockTableRecord btr, Transaction tr, Database db)
        {
            if (attRef == null) return false;

            // AttributeReference 在 WCS 下独立存储坐标与镜像标志，
            // 仅当自身存在视觉镜像反字（IsMirroredInX ^ IsMirroredInY）时原地翻正并保持包围盒中心不变，
            // 避免按正缩放重算位置导致文字飞出镜像后的框外。
            if (!(attRef.IsMirroredInX ^ attRef.IsMirroredInY))
            {
                return false;
            }

            FlipTextInPlacePreservingCenter(attRef, db);
            return true;
        }

        private static bool FixBlockDefinitionTextInternal(BlockReference blkRef, Transaction tr, Database db, BlockTable bt)
        {
            Dictionary<string, ObjectId> clonedBtrCache = new Dictionary<string, ObjectId>();
            return FixBlockDefinitionTextRecursive(blkRef, Matrix3d.Identity, tr, db, bt, clonedBtrCache, 0);
        }

        private static bool FixBlockDefinitionTextRecursive(
            BlockReference blkRef,
            Matrix3d parentM,
            Transaction tr,
            Database db,
            BlockTable bt,
            Dictionary<string, ObjectId> clonedBtrCache,
            int depth)
        {
            if (blkRef == null || blkRef.IsErased || depth > 8) return false;

            Matrix3d curM = parentM * blkRef.BlockTransform;
            CoordinateSystem3d cs = curM.CoordinateSystem3d;
            double det = cs.Xaxis.CrossProduct(cs.Yaxis).DotProduct(cs.Zaxis);
            bool isBlockMirrored = (depth == 0)
                ? ((blkRef.ScaleFactors.X * blkRef.ScaleFactors.Y < -1e-6) || (det < -1e-6))
                : (det < -1e-6);

            bool anyFixed = false;
            BlockTableRecord btr = tr.GetObject(blkRef.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsLayout || btr.IsFromExternalReference) return anyFixed;

            bool isVerticalMirror = cs.Yaxis.Y < -1e-6;

            List<ObjectId> candidateTextIds = new List<ObjectId>();
            List<ObjectId> textIds = new List<ObjectId>();
            List<ObjectId> nestedRefs = new List<ObjectId>();
            List<KeyValuePair<Point3d, double>> circleFrames = new List<KeyValuePair<Point3d, double>>();
            Point3d frameCenterLocal = Point3d.Origin;
            bool hasFrameCenter = false;

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            bool hasGeomBounds = false;

            foreach (ObjectId id in btr)
            {
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;

                if (ent is BlockReference)
                {
                    nestedRefs.Add(id);
                }
                else if (ent is Circle)
                {
                    Circle cir = (Circle)ent;
                    circleFrames.Add(new KeyValuePair<Point3d, double>(cir.Center, cir.Radius));
                    frameCenterLocal = cir.Center;
                    hasFrameCenter = true;
                }
                else if ((ent is DBText && !(ent is AttributeDefinition)) || ent is MText)
                {
                    candidateTextIds.Add(id);
                }
                else if (!(ent is AttributeDefinition) && !(ent is BlockReference))
                {
                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        if (ext.MinPoint.X < minX) minX = ext.MinPoint.X;
                        if (ext.MaxPoint.X > maxX) maxX = ext.MaxPoint.X;
                        if (ext.MinPoint.Y < minY) minY = ext.MinPoint.Y;
                        if (ext.MaxPoint.Y > maxY) maxY = ext.MaxPoint.Y;
                        hasGeomBounds = true;

                        Autodesk.AutoCAD.DatabaseServices.Polyline pl = ent as Autodesk.AutoCAD.DatabaseServices.Polyline;
                        if (pl != null && pl.Closed)
                        {
                            double pw = ext.MaxPoint.X - ext.MinPoint.X;
                            double ph = ext.MaxPoint.Y - ext.MinPoint.Y;
                            if (pw > 1e-3 && ph > 1e-3 && Math.Max(pw, ph) / Math.Min(pw, ph) < 1.6)
                            {
                                Point3d pc = new Point3d((ext.MinPoint.X + ext.MaxPoint.X) * 0.5, (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5, 0.0);
                                circleFrames.Add(new KeyValuePair<Point3d, double>(pc, Math.Max(pw, ph) * 0.5));
                            }
                        }
                    }
                    catch { }
                }
            }

            bool isMultiLayer = (depth > 0 || nestedRefs.Count > 0);
            if (!isMultiLayer && !isBlockMirrored) return false;

            foreach (ObjectId cid in candidateTextIds)
            {
                Entity cent = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                if (cent is DBText)
                {
                    DBText t = (DBText)cent;
                    bool selfMirrored = t.IsMirroredInX ^ t.IsMirroredInY;
                    bool isVisuallyMirrored = isMultiLayer ? (isBlockMirrored ^ selfMirrored) : (isBlockMirrored && (true ^ selfMirrored));
                    if (isVisuallyMirrored) textIds.Add(cid);
                }
                else if (cent is MText)
                {
                    MText mt = (MText)cent;
                    bool selfMirrored = (mt.Normal.Length > 1e-6 && mt.Normal.DotProduct(Vector3d.ZAxis) < 0);
                    bool isVisuallyMirrored = isMultiLayer ? (isBlockMirrored ^ selfMirrored) : isBlockMirrored;
                    if (isVisuallyMirrored) textIds.Add(cid);
                }
            }

            if (!hasFrameCenter && hasGeomBounds)
            {
                frameCenterLocal = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
                hasFrameCenter = true;
            }

            if (textIds.Count == 0 && nestedRefs.Count == 0) return anyFixed;

            // 准备局部辅助方向（基于累乘矩阵 curM）
            Vector3d desiredLocalDir = Vector3d.XAxis;
            Vector3d desiredLocalUp = Vector3d.YAxis;
            if (isMultiLayer || (isBlockMirrored && isVerticalMirror))
            {
                try
                {
                    Matrix3d invTf = curM.Inverse();
                    Vector3d d = Vector3d.XAxis.TransformBy(invTf);
                    if (d.Length > 1e-6) desiredLocalDir = d.GetNormal();
                    Vector3d u = Vector3d.YAxis.TransformBy(invTf);
                    if (u.Length > 1e-6) desiredLocalUp = u.GetNormal();
                }
                catch { }
            }

            ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
            if (refIds.Count <= 1)
            {
                if (textIds.Count > 0)
                {
                    btr.UpgradeOpen();
                    foreach (ObjectId tid in textIds)
                    {
                        Entity subEnt = tr.GetObject(tid, OpenMode.ForWrite) as Entity;
                        if (isMultiLayer)
                        {
                            ApplyMultiLayerMirrorFix(subEnt, db, isBlockMirrored, isVerticalMirror, circleFrames, desiredLocalDir, desiredLocalUp);
                        }
                        else
                        {
                            Point3d localCenter = ResolveTextFrameCenter(subEnt, circleFrames, frameCenterLocal);
                            ApplyBlockInternalMirrorFix(subEnt, db, isVerticalMirror, hasFrameCenter || circleFrames.Count > 0, localCenter, desiredLocalDir, desiredLocalUp);
                        }
                    }
                    anyFixed = true;
                }

                foreach (ObjectId childId in nestedRefs)
                {
                    BlockReference childBr = tr.GetObject(childId, OpenMode.ForRead) as BlockReference;
                    if (childBr != null && FixBlockDefinitionTextRecursive(childBr, curM, tr, db, bt, clonedBtrCache, depth + 1))
                    {
                        anyFixed = true;
                    }
                }

                if (anyFixed)
                {
                    blkRef.UpgradeOpen();
                    blkRef.RecordGraphicsModified(true);
                }
                return anyFixed;
            }
            else
            {
                string cacheKey = btr.ObjectId.Handle.ToString() + "|" + (isBlockMirrored ? "M" : "N") + "|" +
                                  Math.Round(cs.Xaxis.X, 4) + "," + Math.Round(cs.Xaxis.Y, 4) + "," +
                                  Math.Round(cs.Yaxis.X, 4) + "," + Math.Round(cs.Yaxis.Y, 4);
                ObjectId cachedBtrId;
                if (clonedBtrCache.TryGetValue(cacheKey, out cachedBtrId) && !cachedBtrId.IsNull)
                {
                    blkRef.UpgradeOpen();
                    blkRef.BlockTableRecord = cachedBtrId;
                    blkRef.RecordGraphicsModified(true);
                    return true;
                }

                string baseName = (string.IsNullOrEmpty(btr.Name) || btr.Name.StartsWith("*")) ? "XY_BLK_FZ" : (btr.Name + "_FZ");
                string newBlockName = GetUniqueBlockName(bt, baseName);
                BlockTableRecord newBtr = new BlockTableRecord();
                newBtr.Name = newBlockName;
                newBtr.Origin = btr.Origin;

                bt.UpgradeOpen();
                ObjectId newBtrId = bt.Add(newBtr);
                tr.AddNewlyCreatedDBObject(newBtr, true);

                List<ObjectId> clonedNestedRefs = new List<ObjectId>();
                if (nestedRefs.Count > 0)
                {
                    // 含嵌套块时用 DeepCloneObjects，完整保留嵌套块的属性集合
                    ObjectIdCollection subIds = new ObjectIdCollection();
                    foreach (ObjectId id in btr) subIds.Add(id);
                    IdMapping idMap = new IdMapping();
                    if (subIds.Count > 0)
                    {
                        db.DeepCloneObjects(subIds, newBtrId, idMap, false);
                    }
                    foreach (ObjectId tid in textIds)
                    {
                        if (idMap.Contains(tid))
                        {
                            Entity clonedEnt = tr.GetObject(idMap[tid].Value, OpenMode.ForWrite) as Entity;
                            if (clonedEnt != null)
                            {
                                ApplyMultiLayerMirrorFix(clonedEnt, db, isBlockMirrored, isVerticalMirror, circleFrames, desiredLocalDir, desiredLocalUp);
                                anyFixed = true;
                            }
                        }
                    }
                    foreach (ObjectId nid in nestedRefs)
                    {
                        if (idMap.Contains(nid)) clonedNestedRefs.Add(idMap[nid].Value);
                    }
                }
                else
                {
                    foreach (ObjectId id in btr)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;

                        Entity clonedEnt = ent.Clone() as Entity;
                        if (textIds.Contains(id))
                        {
                            Point3d localCenter = ResolveTextFrameCenter(clonedEnt, circleFrames, frameCenterLocal);
                            ApplyBlockInternalMirrorFix(clonedEnt, db, isVerticalMirror, hasFrameCenter || circleFrames.Count > 0, localCenter, desiredLocalDir, desiredLocalUp);
                            anyFixed = true;
                        }

                        newBtr.AppendEntity(clonedEnt);
                        tr.AddNewlyCreatedDBObject(clonedEnt, true);
                    }
                }

                foreach (ObjectId childId in clonedNestedRefs)
                {
                    BlockReference childBr = tr.GetObject(childId, OpenMode.ForRead) as BlockReference;
                    if (childBr != null && FixBlockDefinitionTextRecursive(childBr, curM, tr, db, bt, clonedBtrCache, depth + 1))
                    {
                        anyFixed = true;
                    }
                }

                if (anyFixed)
                {
                    clonedBtrCache[cacheKey] = newBtrId;
                    blkRef.UpgradeOpen();
                    blkRef.BlockTableRecord = newBtrId;
                    blkRef.RecordGraphicsModified(true);
                    return true;
                }
                else
                {
                    newBtr.UpgradeOpen();
                    newBtr.Erase(true);
                    return false;
                }
            }
        }

        private static void ApplyMultiLayerMirrorFix(
            Entity ent,
            Database db,
            bool isBlockMirrored,
            bool isVerticalMirror,
            List<KeyValuePair<Point3d, double>> circleFrames,
            Vector3d desiredLocalDir,
            Vector3d desiredLocalUp)
        {
            if (ent == null) return;
            Point3d oldCenter = GetEntityCenterSafe(ent);
            Point3d targetCenter = oldCenter;

            if (isVerticalMirror && circleFrames != null && circleFrames.Count > 0)
            {
                double bestDist = double.MaxValue;
                Point3d circleCenter = Point3d.Origin;
                bool hasCircle = false;
                for (int i = 0; i < circleFrames.Count; i++)
                {
                    double d = oldCenter.DistanceTo(circleFrames[i].Key);
                    if (d <= circleFrames[i].Value * 1.15 && d < bestDist)
                    {
                        bestDist = d;
                        circleCenter = circleFrames[i].Key;
                        hasCircle = true;
                    }
                }
                if (hasCircle)
                {
                    double dv = (oldCenter - circleCenter).DotProduct(desiredLocalUp);
                    if (Math.Abs(dv) > 1e-4)
                    {
                        targetCenter = oldCenter - desiredLocalUp * (2.0 * dv);
                    }
                }
            }

            if (ent is DBText)
            {
                DBText t = (DBText)ent;
                if (t.Normal.Z < 0) t.Normal = Vector3d.ZAxis;
                t.IsMirroredInX = false;
                t.IsMirroredInY = isBlockMirrored;
                try { t.AdjustAlignment(db); } catch { }

                double targetRot = Math.Atan2(desiredLocalDir.Y, desiredLocalDir.X);
                double deltaRot = targetRot - t.Rotation;
                while (deltaRot > Math.PI) deltaRot -= Math.PI * 2.0;
                while (deltaRot < -Math.PI) deltaRot += Math.PI * 2.0;
                if (Math.Abs(deltaRot) > 1e-3)
                {
                    Point3d curC = GetEntityCenterSafe(t);
                    t.TransformBy(Matrix3d.Rotation(deltaRot, Vector3d.ZAxis, curC));
                }

                Point3d newCenter = GetEntityCenterSafe(t);
                Vector3d shift = targetCenter - newCenter;
                if (shift.Length > 1e-4)
                {
                    t.TransformBy(Matrix3d.Displacement(shift));
                }
            }
            else if (ent is MText)
            {
                MText mt = (MText)ent;
                mt.Normal = isBlockMirrored ? -Vector3d.ZAxis : Vector3d.ZAxis;
                mt.Direction = desiredLocalDir;
                Point3d newCenter = GetEntityCenterSafe(mt);
                Vector3d shift = targetCenter - newCenter;
                if (shift.Length > 1e-4)
                {
                    mt.TransformBy(Matrix3d.Displacement(shift));
                }
            }
        }

        private static Point3d ResolveTextFrameCenter(Entity ent, List<KeyValuePair<Point3d, double>> circleFrames, Point3d fallbackCenter)
        {
            if (ent == null || circleFrames == null || circleFrames.Count == 0) return fallbackCenter;
            Point3d textCenter = GetEntityCenterSafe(ent);
            double bestDist = double.MaxValue;
            Point3d bestCenter = fallbackCenter;
            for (int i = 0; i < circleFrames.Count; i++)
            {
                Point3d fc = circleFrames[i].Key;
                double r = circleFrames[i].Value;
                double d = textCenter.DistanceTo(fc);
                if (d <= r * 1.15 && d < bestDist)
                {
                    bestDist = d;
                    bestCenter = fc;
                }
            }
            return bestCenter;
        }

        private static void ApplyBlockInternalMirrorFix(
            Entity ent,
            Database db,
            bool isVerticalMirror,
            bool hasFrameCenter,
            Point3d frameCenterLocal,
            Vector3d desiredLocalDir,
            Vector3d desiredLocalUp)
        {
            if (ent == null) return;

            if (!isVerticalMirror)
            {
                // 保持原有左右镜像处理逻辑完全不变
                DBText txt = ent as DBText;
                if (txt != null)
                {
                    Point3d p = txt.Position;
                    txt.Position = new Point3d(-p.X, p.Y, p.Z);
                    if (txt.Justify != AttachmentPoint.BaseLeft)
                    {
                        try
                        {
                            Point3d al = txt.AlignmentPoint;
                            txt.AlignmentPoint = new Point3d(-al.X, al.Y, al.Z);
                            txt.AdjustAlignment(db);
                        }
                        catch { }
                    }
                    txt.IsMirroredInX = true;
                }
                else if (ent is MText)
                {
                    MText mt = (MText)ent;
                    Point3d c0 = GetEntityCenterSafe(mt);
                    mt.Normal = -Vector3d.ZAxis;
                    mt.Direction = Vector3d.XAxis;
                    Point3d c1 = GetEntityCenterSafe(mt);
                    Vector3d d = c0 - c1;
                    if (d.Length > 1e-4) mt.TransformBy(Matrix3d.Displacement(d));
                }
                return;
            }

            // 上下镜像（ScaleY < 0）：
            // 1) 将文字方向消镜像为正向（IsMirroredInY = true 抵消 ScaleY < 0）；
            // 2) 若存在框中心（如圆心），沿框中心水平线对称翻转 Y 位置，使 EL-06 经上下镜像后仍落在下半圆原相对位置
            Point3d oldCenter = GetEntityCenterSafe(ent);
            Point3d targetCenter = oldCenter;
            if (hasFrameCenter)
            {
                double dv = (oldCenter - frameCenterLocal).DotProduct(desiredLocalUp);
                if (Math.Abs(dv) > 1e-4)
                {
                    targetCenter = oldCenter - desiredLocalUp * (2.0 * dv);
                }
            }

            if (ent is DBText)
            {
                DBText t = (DBText)ent;
                if (t.Normal.Z < 0) t.Normal = Vector3d.ZAxis;
                t.IsMirroredInX = false;
                t.IsMirroredInY = true;
                try { t.AdjustAlignment(db); } catch { }

                double targetRot = Math.Atan2(desiredLocalDir.Y, desiredLocalDir.X);
                double deltaRot = targetRot - t.Rotation;
                while (deltaRot > Math.PI) deltaRot -= Math.PI * 2.0;
                while (deltaRot < -Math.PI) deltaRot += Math.PI * 2.0;
                if (Math.Abs(deltaRot) > 1e-3)
                {
                    Point3d curC = GetEntityCenterSafe(t);
                    t.TransformBy(Matrix3d.Rotation(deltaRot, Vector3d.ZAxis, curC));
                }

                Point3d newCenter = GetEntityCenterSafe(t);
                Vector3d shift = targetCenter - newCenter;
                if (shift.Length > 1e-4)
                {
                    t.TransformBy(Matrix3d.Displacement(shift));
                }
            }
            else if (ent is MText)
            {
                MText mt = (MText)ent;
                mt.Normal = -Vector3d.ZAxis;
                mt.Direction = desiredLocalDir;
                Point3d newCenter = GetEntityCenterSafe(mt);
                Vector3d shift = targetCenter - newCenter;
                if (shift.Length > 1e-4)
                {
                    mt.TransformBy(Matrix3d.Displacement(shift));
                }
            }
        }

        private static string GetUniqueBlockName(BlockTable bt, string baseName)
        {
            if (!bt.Has(baseName)) return baseName;
            int idx = 1;
            while (bt.Has(baseName + "_" + idx))
            {
                idx++;
            }
            return baseName + "_" + idx;
        }

        private static Point3d GetEntityCenterSafe(Entity ent)
        {
            try
            {
                Extents3d ext = ent.GeometricExtents;
                return new Point3d(
                    (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                    (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                    (ext.MinPoint.Z + ext.MaxPoint.Z) * 0.5);
            }
            catch
            {
                DBText txt = ent as DBText;
                if (txt != null)
                {
                    if (txt.Justify != AttachmentPoint.BaseLeft)
                        return txt.AlignmentPoint;
                    return txt.Position;
                }
                return Point3d.Origin;
            }
        }

        // ========================================================
        // 属性块单字穿透动态平移 (MW / MY / MOVETEXT)
        // ========================================================
        // 12. 属性块单字修改与全图同名块联动同步 (XSY / MW / MY / XGA / XY_ATTMOD)
        // 核心亮点：
        // 1. 同名块全部同步更新：修改一处，全图（模型+所有布局空间）同名图块全部联动 (字高与位置)
        // 2. 块定义与实例双向数学映射：修改同时更新 AttributeDefinition，ATTSYNC 不重置，视口比例无偏移
        // 3. 悬浮微卡片可视化调字高：预设工程规格、步进增减、倍率缩放与自由数值设置
        // 4. DrawJig 实时平滑拖拽预览 + 键盘精确数值输入
        // 5. 单字精准穿透：同一图块内多行文字（如门编号、标题、图号）完全独立修改
        // ========================================================
        [CommandMethod("XSY")]
        [CommandMethod("MW")]
        [CommandMethod("MY")]
        [CommandMethod("XGA")]
        [CommandMethod("XY_ATTMOD")]
        [CommandMethod("XY_MOVETEXT")]
        [CommandMethod("MOVETEXT")]
        public static void MoveSingleAttributeText()
        {
            if (TryForwardToLatest("MoveSingleAttributeText")) return;

            // 智能指令分发通道 (第一时间拦截，绝不调用任何其他逻辑)
            try
            {
                object dispatchObj = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("USERS1");
                string dispatchCmd = dispatchObj != null ? dispatchObj.ToString() : "";
                if (string.Equals(dispatchCmd, "XZT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dispatchCmd, "FONTFIX", StringComparison.OrdinalIgnoreCase))
                {
                    try { Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("USERS1", ""); } catch { }
                    OpenFontFixWorkbench();
                    return;
                }
            }
            catch { }

            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PromptNestedEntityOptions opt = new PromptNestedEntityOptions("\n>> 请点选要精修的门窗编号或图块属性文字 (支持字高/字体/图层颜色与镜像对称挪位，按ESC或回车退出): ");
            PromptNestedEntityResult res = ed.GetNestedEntity(opt);
            if (res.Status != PromptStatus.OK) return;

            AttributeTargetInfo target = null;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                target = AttributeModifyService.ExtractTargetInfo(res.ObjectId, res.PickedPoint, res.GetContainers(), tr);
                tr.Commit();
            }

            if (target == null)
            {
                ed.WriteMessage("\n[提示] 所选图元不是属性文字(AttributeReference)，请重新直接点击图块内的文字。\n");
                return;
            }

            ed.WriteMessage(string.Format("\n>> 选中属性: 【{0}】 当前内容: \"{1}\" | 当前字高: {2:0.###} (图块: 【{3}】)",
                target.Tag, target.TextString, target.CurrentHeight, target.BlockName));

            AttributeModifyDialog.ShowDialog(doc, target, delegate
            {
                try { doc.SendStringToExecute("XSY ", true, false, false); } catch { }
            });
        }

        // ========================================================
        // 13. 智能图纸缺失字体体检与修复工作台 (XZT / FONTFIX / XY_FONTFIX)
        // 彻底解决图纸文字/标题显示为 ????? 问号乱码的问题，自动推荐最佳可用大字体/西文字体/TTF，并可写入本机 acad.fmp
        // ========================================================
        [CommandMethod("XZT")]
        [CommandMethod("FONTFIX")]
        [CommandMethod("XY_FONTFIX")]
        public static void OpenFontFixWorkbench()
        {
            if (TryForwardToLatest("OpenFontFixWorkbench")) return;
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                FontWorkbench.Views.FontFixDialog.ShowDialog(doc, doc.Database);
            }
            catch (System.Exception ex)
            {
                if (doc.Editor != null)
                {
                    doc.Editor.WriteMessage(string.Format("\n[XY工具箱] 字体修复工作台运行异常: {0}\n", ex.Message));
                }
            }
        }

        // ========================================================
        // 图层冻结操作历史记录（支持精确单步撤销、逐步解冻、全部恢复）
        // ========================================================
        public class FreezeActionRecord
        {
            public string LayerName { get; set; }
            public ObjectId LayerId { get; set; }
            public bool IsViewportFreeze { get; set; }
            public ObjectId ViewportId { get; set; }
            public string SourceInfo { get; set; }
            public DateTime Timestamp { get; set; }

            public FreezeActionRecord(string layerName, ObjectId layerId, bool isVp, ObjectId vpId, string sourceInfo)
            {
                LayerName = layerName;
                LayerId = layerId;
                IsViewportFreeze = isVp;
                ViewportId = vpId;
                SourceInfo = sourceInfo;
                Timestamp = DateTime.Now;
            }
        }

        // 全局冻结操作历史栈（跨命令持久化，支持随时 XJD 逐步解冻）
        private static readonly List<FreezeActionRecord> _freezeHistory = new List<FreezeActionRecord>();

        private static void InvalidateDocWindowSafe(Document doc)
        {
            try
            {
                if (doc != null && doc.Window != null)
                {
                    IntPtr hWnd = doc.Window.Handle;
                    if (hWnd != IntPtr.Zero)
                    {
                        InvalidateRect(hWnd, IntPtr.Zero, false);
                    }
                }
            }
            catch { }
        }

        // 执行单条解冻逻辑（返回是否成功解冻，零黑屏、零全图重生成）
        private static bool RevertFreezeRecord(Database db, Editor ed, FreezeActionRecord rec)
        {
            if (rec == null || string.IsNullOrEmpty(rec.LayerName)) return false;

            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

                // 1. 窗口级帧锁定 + 静默模式（拦截黑屏擦除帧与命令行刷屏）
                IntPtr mainWnd = IntPtr.Zero;
                try { mainWnd = Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle; } catch { }
                short oldNomutt = 0;
                try
                {
                    object nomuttObj = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("NOMUTT");
                    if (nomuttObj != null) oldNomutt = Convert.ToInt16(nomuttObj);
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("NOMUTT", (short)1);
                }
                catch { }

                if (mainWnd != IntPtr.Zero)
                {
                    try { LockWindowUpdate(mainWnd); } catch { }
                }

                try
                {
                    if (rec.IsViewportFreeze)
                    {
                        // ====================================================
                        // 视口解冻：海龙同款原生命令管道同步解冻 (平滑离屏双缓冲，零黑屏)
                        // 彻底绕过 .NET 托管层 Viewport.ThawLayersInViewport 对 Direct3D 的强制清黑！
                        // ====================================================
                        try
                        {
                            IntPtr resPtr;
                            string lispExpr = string.Format("(command \"_.vplayer\" \"_thaw\" \"{0}\" \"_current\" \"\")", rec.LayerName);
                            acedEvaluateLisp(lispExpr, out resPtr);

                            ed.WriteMessage(string.Format("\n☀️ [XY工具箱] 已恢复【视口图层】: [{0}] (来自: {1})\n", rec.LayerName, rec.SourceInfo));
                            RefreshPanelSafe();
                            return true;
                        }
                        catch
                        {
                            // 备用纯内存事务兜底
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                if (!rec.ViewportId.IsNull && !rec.ViewportId.IsErased)
                                {
                                    Autodesk.AutoCAD.DatabaseServices.Viewport vp = tr.GetObject(rec.ViewportId, OpenMode.ForWrite) as Autodesk.AutoCAD.DatabaseServices.Viewport;
                                    if (vp != null)
                                    {
                                        vp.ThawLayersInViewport(new ObjectId[] { rec.LayerId }.GetEnumerator());
                                        vp.RecordGraphicsModified(true);
                                        tr.Commit();
                                        ed.WriteMessage(string.Format("\n☀️ [XY工具箱] 已恢复【视口图层】: [{0}] (来自: {1})\n", rec.LayerName, rec.SourceInfo));
                                        RefreshPanelSafe();
                                        return true;
                                    }
                                }
                                tr.Commit();
                            }
                        }
                    }
                    else
                    {
                        // 模型空间全局解冻
                        using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                            if (lt.Has(rec.LayerName))
                            {
                                LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[rec.LayerName], OpenMode.ForWrite);
                                if (ltr.IsFrozen)
                                {
                                    ltr.IsFrozen = false;
                                    tr.Commit();

                                    ed.WriteMessage(string.Format("\n☀️ [XY工具箱] 已恢复【全局图层】: [{0}] (来自: {1})\n", rec.LayerName, rec.SourceInfo));
                                    RefreshPanelSafe();
                                    return true;
                                }
                            }
                            tr.Commit();
                        }
                    }
                }
                finally
                {
                    // 2. 解除窗口锁定并触发无擦除增量更新
                    if (mainWnd != IntPtr.Zero)
                    {
                        try { LockWindowUpdate(IntPtr.Zero); } catch { }
                    }
                    try { Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("NOMUTT", oldNomutt); } catch { }
                    InvalidateDocWindowSafe(doc);
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[提示] 恢复图层失败: " + ex.Message + "\n");
            }
            return false;
        }

        public static void RefreshPanelSafe()
        {
            try
            {
                ToolboxFloatingForm tf = ToolboxFloatingForm.Instance;
                if (tf != null && !tf.IsDisposed && tf.Created)
                {
                    tf.BeginInvoke(new Action(() =>
                    {
                        try { tf.Invalidate(true); tf.Update(); } catch { }
                    }));
                }
            }
            catch { }
        }

        // ========================================================
        // 核心功能 1：穿透点取冻结对象图层 (XDJ / XDK / XDF)
        // 彻底解决传统海龙/原生LAYFRZ无法穿透图块内子图层的痛点！
        // 1. 深度穿透多层嵌套图块(GetNestedEntity)，直接获取块内叶子图元真实图层
        // 2. 智能层名解析：子图元图层为 0 时向上溯源至容器母块图层；子图元具有独立图层时直接穿透冻结该子图层
        // 3. 视口空间与模型空间自适应：
        //    - 若在布局激活视口：精准执行视口冻结 (FreezeLayersInViewport)，仅隐匿当前视口，毫秒级无黑屏
        //    - 若在模型空间：执行全局图层冻结 (LayerTableRecord.IsFrozen = true)
        // 4. 交互进阶支持实时微步撤销：点选时直接输入 U 回车，即刻撤销上一个误点冻结的图层！
        // ========================================================
        [CommandMethod("XDJ")]
        [CommandMethod("XDK")]
        [CommandMethod("XDF")]
        [CommandMethod("XY_FREEZE")]
        public static void DeepFreezeEntityLayer()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            // 本次运行内部的冻结栈（专供本次连续点选时的 U 撤销）
            Stack<FreezeActionRecord> sessionStack = new Stack<FreezeActionRecord>();

            while (true)
            {
                PromptNestedEntityOptions opt = new PromptNestedEntityOptions("\n>> 请点选要冻结图层的图元 [撤销上步(U)] (按ESC或回车结束): ");
                opt.AllowNone = true;
                opt.Keywords.Add("U");

                PromptNestedEntityResult res = ed.GetNestedEntity(opt);

                // 响应输入 U 键实时微步撤销
                if (res.Status == PromptStatus.Keyword && string.Equals(res.StringResult, "U", StringComparison.OrdinalIgnoreCase))
                {
                    if (sessionStack.Count > 0)
                    {
                        FreezeActionRecord lastRec = sessionStack.Pop();
                        using (doc.LockDocument())
                        {
                            if (RevertFreezeRecord(db, ed, lastRec))
                            {
                                // 同步从全局历史移除
                                if (_freezeHistory.Count > 0 && _freezeHistory[_freezeHistory.Count - 1] == lastRec)
                                {
                                    _freezeHistory.RemoveAt(_freezeHistory.Count - 1);
                                }
                            }
                        }
                    }
                    else
                    {
                        ed.WriteMessage("\n[提示] 本次操作已无可以撤销的冻结图层。\n");
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK)
                {
                    break;
                }

                using (doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        try
                        {
                            Entity ent = tr.GetObject(res.ObjectId, OpenMode.ForRead) as Entity;
                            if (ent == null)
                            {
                                ed.WriteMessage("\n[提示] 未能识别所选对象，请重新点选。\n");
                                tr.Abort();
                                continue;
                            }

                            string targetLayer = ent.Layer;
                            string sourceInfo = "图元";

                            // 若点中的是视口边框本身，友好提示
                            Autodesk.AutoCAD.DatabaseServices.Viewport vpEntity = ent as Autodesk.AutoCAD.DatabaseServices.Viewport;
                            if (vpEntity != null)
                            {
                                ed.WriteMessage("\n[提示] 您点中了视口边框，请双击激活视口后直接点击视口内的图元，或点选具体模型线元。\n");
                                tr.Abort();
                                continue;
                            }

                            // 穿透图块深度解析：如果是在图块内部
                            ObjectId[] containers = res.GetContainers();
                            if (containers != null && containers.Length > 0)
                            {
                                BlockReference topBlock = tr.GetObject(containers[0], OpenMode.ForRead) as BlockReference;
                                string topBlockName = topBlock != null ? topBlock.Name : "图块";

                                if (string.Equals(targetLayer, "0", StringComparison.OrdinalIgnoreCase))
                                {
                                    // 块内0层图元，继承母块图层
                                    if (topBlock != null && !string.IsNullOrEmpty(topBlock.Layer))
                                    {
                                        targetLayer = topBlock.Layer;
                                        sourceInfo = string.Format("图块【{0}】母层 (块内子图元为0层)", topBlockName);
                                    }
                                }
                                else
                                {
                                    // 块内子图元自身拥有独立图层（穿透块内拾取核心！）
                                    sourceInfo = string.Format("图块【{0}】内子对象", topBlockName);
                                }
                            }

                            if (string.IsNullOrEmpty(targetLayer))
                            {
                                ed.WriteMessage("\n[提示] 获取目标图层失败。\n");
                                tr.Abort();
                                continue;
                            }

                            // 检查图层表
                            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                            if (!lt.Has(targetLayer))
                            {
                                ed.WriteMessage(string.Format("\n[提示] 未在图层表中找到图层 [{0}]。\n", targetLayer));
                                tr.Abort();
                                continue;
                            }

                            ObjectId layerId = lt[targetLayer];

                            // 判断当前是在布局激活视口、还是在图纸空间、还是在模型空间
                            bool isTilemode = (Convert.ToInt16(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("TILEMODE")) == 1);
                            short cvport = 1;
                            try
                            {
                                object cvObj = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CVPORT");
                                if (cvObj != null) cvport = Convert.ToInt16(cvObj);
                            }
                            catch { }

                            bool isInsideViewport = (!isTilemode && cvport > 1);

                            if (isInsideViewport)
                            {
                                // ====================================================
                                // 模式 1: 布局空间内的激活视口 -> 毫秒级视口局部冻结
                                // ====================================================
                                ObjectId activeVpId = ed.ActiveViewportId;
                                Autodesk.AutoCAD.DatabaseServices.Viewport curVp = tr.GetObject(activeVpId, OpenMode.ForWrite) as Autodesk.AutoCAD.DatabaseServices.Viewport;

                                if (curVp != null)
                                {
                                    if (curVp.IsLayerFrozenInViewport(layerId))
                                    {
                                        ed.WriteMessage(string.Format("\n[提示] 图层 [{0}] 在当前视口中已经是冻结状态。\n", targetLayer));
                                        tr.Abort();
                                        continue;
                                    }

                                    curVp.FreezeLayersInViewport(new ObjectId[] { layerId }.GetEnumerator());
                                    curVp.RecordGraphicsModified(true);
                                    tr.Commit();
                                    InvalidateDocWindowSafe(doc);

                                    FreezeActionRecord rec = new FreezeActionRecord(targetLayer, layerId, true, activeVpId, sourceInfo);
                                    sessionStack.Push(rec);
                                    _freezeHistory.Add(rec);

                                    ed.WriteMessage(string.Format("\n❄ [XY工具箱] 成功在【当前视口】穿透冻结图层: [{0}] (来自: {1})", targetLayer, sourceInfo));
                                }
                                else
                                {
                                    // 容错回退
                                    tr.Abort();
                                    Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.SendStringToExecute(
                                        string.Format("_.vplayer _freeze \"{0}\" _current \"\"\n", targetLayer), true, false, false);
                                    ed.WriteMessage(string.Format("\n❄ [XY工具箱] 成功在当前视口冻结图层: [{0}]\n", targetLayer));
                                }
                            }
                            else
                            {
                                // ====================================================
                                // 模式 2: 模型空间 -> 全局图层冻结 (LayerTableRecord.IsFrozen = true)
                                // ====================================================
                                if (layerId == db.Clayer)
                                {
                                    ed.WriteMessage(string.Format("\n[提示] 图层 [{0}] 为当前工作图层，无法直接冻结。请先切换当前层。\n", targetLayer));
                                    tr.Abort();
                                    continue;
                                }

                                LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForWrite);
                                if (ltr.IsFrozen)
                                {
                                    ed.WriteMessage(string.Format("\n[提示] 图层 [{0}] 已经是全局冻结状态。\n", targetLayer));
                                    tr.Abort();
                                    continue;
                                }

                                ltr.IsFrozen = true;
                                tr.Commit();
                                InvalidateDocWindowSafe(doc);

                                FreezeActionRecord rec = new FreezeActionRecord(targetLayer, layerId, false, ObjectId.Null, sourceInfo);
                                sessionStack.Push(rec);
                                _freezeHistory.Add(rec);

                                ed.WriteMessage(string.Format("\n❄ [XY工具箱] 成功【全局冻结】图层: [{0}] (来自: {1})", targetLayer, sourceInfo));
                            }
                        }
                        catch (System.Exception ex)
                        {
                            tr.Abort();
                            ed.WriteMessage("\n[错误] 穿透冻结图层异常: " + ex.Message + "\n");
                        }
                    }
                }
            }

            if (sessionStack.Count > 0)
            {
                ed.WriteMessage(string.Format("\n✔ [XY工具箱] 穿透冻结结束，本次共保持隐匿 {0} 个图层！(随时输入 XJD 可逐步解冻恢复)\n", sessionStack.Count));
            }
        }

        // ========================================================
        // 核心功能 2：独立逐步解冻命令 (XJD / XTCU / THAWONE)
        // 无论何时输入 XJD，精准逆序还原最近一次被冻结的图层！
        // 连续按空格回车，可一步步持续还原历史冻结图层，不干扰正常绘图！
        // ========================================================
        [CommandMethod("XJD")]
        [CommandMethod("XY_THAW")]
        [CommandMethod("THAWONE")]
        public static void UndoDeepFreezeLayer()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            if (_freezeHistory.Count == 0)
            {
                ed.WriteMessage("\n[提示] 暂无通过 XY工具箱冻结的图层历史记录。\n");
                return;
            }

            using (doc.LockDocument())
            {
                // 逆序查找最后一个可以成功解冻的记录
                while (_freezeHistory.Count > 0)
                {
                    int lastIdx = _freezeHistory.Count - 1;
                    FreezeActionRecord rec = _freezeHistory[lastIdx];
                    _freezeHistory.RemoveAt(lastIdx);

                    if (RevertFreezeRecord(db, ed, rec))
                    {
                        ed.WriteMessage(string.Format(">> 剩余已记录冻结图层数: {0} (继续按空格/回车可继续解冻上一层)\n", _freezeHistory.Count));
                        return;
                    }
                }
                ed.WriteMessage("\n[提示] 历史记录中的图层已全部处于解冻状态。\n");
            }
        }

        // ========================================================
        // 核心功能 3：一键恢复全部被冻结图层 (XHF / THAWALL)
        // 一键将工具箱记录的图层全部解除冻结，防灾保险！
        // ========================================================
        // 核心功能: 免炸开穿透删除 (KSC / XSC / BDE)
        // ========================================================
        [CommandMethod("KSC")]
        [CommandMethod("XSC")]
        [CommandMethod("BDE")]
        public static void BlockDeepEraseCommand()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                doc.SendStringToExecute("(c:KSC) ", true, false, false);
            }
        }

        // ========================================================
        // 核心功能: 图块属性文字分组转正 (XKZZ / XKZ) 与悬浮面板 (XZZ)
        // ========================================================
        [CommandMethod("XKZZ", CommandFlags.UsePickSet)]
        [CommandMethod("XKZ", CommandFlags.UsePickSet)]
        public static void BlockAttrUprightCommand()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                doc.SendStringToExecute("(c:XKZZ) ", true, false, false);
            }
        }

        [CommandMethod("XZZ")]
        public static void ShowBlockTextUprightPanelCommand()
        {
            EnsureLspLoaded();
            BlockTextUprightPanel.ShowPanel();
        }

        // ========================================================
        [CommandMethod("XHF")]
        [CommandMethod("XY_THAWALL")]
        public static void RestoreAllFrozenLayers()
        {
            EnsureLspLoaded();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            if (_freezeHistory.Count == 0)
            {
                ed.WriteMessage("\n[提示] 暂无通过 XY工具箱冻结的图层记录。\n");
                return;
            }

            int restoredCount = 0;
            using (doc.LockDocument())
            {
                for (int i = _freezeHistory.Count - 1; i >= 0; i--)
                {
                    FreezeActionRecord rec = _freezeHistory[i];
                    if (RevertFreezeRecord(db, ed, rec))
                    {
                        restoredCount++;
                    }
                }
                _freezeHistory.Clear();
            }

            ed.WriteMessage(string.Format("\n☀️ [XY工具箱] 已一键全部恢复 {0} 个图层的冻结状态！\n", restoredCount));
        }

        // ========================================================
        // 图层合并独立可视化弹窗面板 (HB2)
        // ========================================================
        // 图层合并与标准化规范器 (HB2)
        // 支持模式 A：自由修改层名 / 加前缀 / 调整颜色 (无参考图层时，新建并深度继承属性)
        // 支持模式 B：图面直接拾取已有目标图层合并
        // ========================================================

    public class ShortcutConfigDialog : Form
    {
        private class ShortcutItem
        {
            public string Key;
            public string Title;
            public string SubTitle;
            public string DefaultVal;
            public TextBox InputBox;
        }

        private List<ShortcutItem> _items = new List<ShortcutItem>();
        private string _iniPath = "";

        public ShortcutConfigDialog()
        {
            InitializeDialog();
            LoadConfig();
        }

        private string GetIniPath()
        {
            return Commands.FindToolboxFile("shortcuts.ini");
        }

        private void InitializeDialog()
        {
            this.Text = "自定义快捷键定制中心 - XY工具箱";
            this.Size = new Size(560, 680);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(24, 27, 34);
            this.ForeColor = Color.White;
            this.Font = new Font("SimSun", 9F, FontStyle.Regular, GraphicsUnit.Point);

            // 1. 顶部 Header
            Panel pnlHeader = new Panel();
            pnlHeader.Dock = DockStyle.Top;
            pnlHeader.Height = 46;
            pnlHeader.BackColor = Color.FromArgb(18, 20, 26);

            Label lblTitle = new Label();
            lblTitle.Text = "★ 快捷键定制中心 (与左侧工作台面板 100% 同步对齐)";
            lblTitle.Font = new Font("SimSun", 9.5F, FontStyle.Bold);
            lblTitle.ForeColor = Color.FromArgb(255, 215, 0); // 金色
            lblTitle.Location = new Point(16, 8);
            lblTitle.AutoSize = true;
            pnlHeader.Controls.Add(lblTitle);

            Label lblSub = new Label();
            lblSub.Text = "提示: 支持设置多个别名，用英文逗号隔开 (例如: XJH, HB1)。修改后即刻生效！";
            lblSub.Font = new Font("SimSun", 8F);
            lblSub.ForeColor = Color.FromArgb(150, 160, 175);
            lblSub.Location = new Point(17, 26);
            lblSub.AutoSize = true;
            pnlHeader.Controls.Add(lblSub);

            this.Controls.Add(pnlHeader);

            // 2. 底部固定按钮区
            Panel pnlBottom = new Panel();
            pnlBottom.Dock = DockStyle.Bottom;
            pnlBottom.Height = 56;
            pnlBottom.BackColor = Color.FromArgb(18, 20, 26);

            Button btnSave = new Button();
            btnSave.Text = "★ 保存并立即生效";
            btnSave.Font = new Font("SimSun", 9F, FontStyle.Bold);
            btnSave.Size = new Size(150, 34);
            btnSave.Location = new Point(16, 11);
            btnSave.BackColor = Color.FromArgb(0, 122, 204);
            btnSave.ForeColor = Color.White;
            btnSave.FlatStyle = FlatStyle.Flat;
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Cursor = Cursors.Hand;
            btnSave.Click += BtnSave_Click;
            pnlBottom.Controls.Add(btnSave);

            Button btnDefault = new Button();
            btnDefault.Text = "恢复默认快捷键";
            btnDefault.Size = new Size(125, 34);
            btnDefault.Location = new Point(176, 11);
            btnDefault.BackColor = Color.FromArgb(45, 52, 65);
            btnDefault.ForeColor = Color.FromArgb(220, 225, 235);
            btnDefault.FlatStyle = FlatStyle.Flat;
            btnDefault.FlatAppearance.BorderSize = 0;
            btnDefault.Cursor = Cursors.Hand;
            btnDefault.Click += BtnDefault_Click;
            pnlBottom.Controls.Add(btnDefault);

            Button btnNotepad = new Button();
            btnNotepad.Text = "记事本编辑";
            btnNotepad.Size = new Size(95, 34);
            btnNotepad.Location = new Point(311, 11);
            btnNotepad.BackColor = Color.FromArgb(40, 45, 56);
            btnNotepad.ForeColor = Color.FromArgb(200, 205, 215);
            btnNotepad.FlatStyle = FlatStyle.Flat;
            btnNotepad.FlatAppearance.BorderSize = 0;
            btnNotepad.Cursor = Cursors.Hand;
            btnNotepad.Click += BtnNotepad_Click;
            pnlBottom.Controls.Add(btnNotepad);

            Button btnCancel = new Button();
            btnCancel.Text = "取消关闭";
            btnCancel.Size = new Size(85, 34);
            btnCancel.Location = new Point(416, 11);
            btnCancel.BackColor = Color.FromArgb(35, 40, 50);
            btnCancel.ForeColor = Color.FromArgb(170, 175, 185);
            btnCancel.FlatStyle = FlatStyle.Flat;
            btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.Cursor = Cursors.Hand;
            btnCancel.Click += (s, e) => this.Close();
            pnlBottom.Controls.Add(btnCancel);

            this.Controls.Add(pnlBottom);

            // 3. 中间可滚动卡片列表
            Panel pnlScroll = new Panel();
            pnlScroll.Dock = DockStyle.Fill;
            pnlScroll.AutoScroll = true;
            pnlScroll.BackColor = Color.FromArgb(24, 27, 34);
            this.Controls.Add(pnlScroll);
            pnlScroll.BringToFront();

            int top = 12;

            // 分组 1: 图层工具 (10项)
            AddSectionHeader(pnlScroll, ref top, "▼ 【图层工具】 (共 10 项核心功能)", Color.FromArgb(100, 200, 255));
            AddItem(pnlScroll, ref top, "CMD_MERGE_QUICK", "1. 极速合层 (免弹窗直选)", "(连续点击源图元与目标图元秒级合并)", "XJH");
            AddItem(pnlScroll, ref top, "CMD_MERGE", "2. 图层合并 (高级面板版)", "(弹出独立可视化面板：前缀规范/洗层/继承)", "XHB");
            AddItem(pnlScroll, ref top, "CMD_VP_OVERRIDE", "3. 视口图层 (视口样式覆盖)", "(当前布局视口颜色/线型局部覆盖与快速置灰)", "XST");
            AddItem(pnlScroll, ref top, "CMD_FREEZE_DEEP", "4. 穿透冻结 (深度冻结图层)", "(穿透图块点选即时冻结图层，支持敲U撤销)", "XDJ");
            AddItem(pnlScroll, ref top, "CMD_FREEZE_THAW", "5. 逐步解冻 (单步倒退恢复)", "(连续回车逐级倒退解冻图层，不干扰绘图)", "XJD");
            AddItem(pnlScroll, ref top, "CMD_LAYER_PURGE", "6. 清理空层 (秒级移除冗余)", "(0.05秒极速物理安全移除全部未使用空图层)", "XQTC");
            AddItem(pnlScroll, ref top, "CMD_DETECT", "7. 图元探测 (穿透信息查看)", "(穿透多重复杂嵌套图块，直接探测深层图层与文字)", "XTC");
            AddItem(pnlScroll, ref top, "CMD_LAYER_COMPARE", "8. 图层对比 (引用比对合并)", "(自动比对图层线型颜色，智能评分并一键合并)", "XCDB");
            AddItem(pnlScroll, ref top, "CMD_LAYER_WORKBENCH", "9. 智能对位 (双栏看板合并)", "(语义加权对齐、持久化CSV映射与块深度穿透)", "XDB");
            AddItem(pnlScroll, ref top, "CMD_VP_CLONE", "10. 视口移植 (跨DWG无损克隆)", "(跨图纸提取布局视口，无损克隆剪裁边界与相机)", "XSYZ");

            top += 6;
            // 分组 2: 图块工具 (8项)
            AddSectionHeader(pnlScroll, ref top, "▼ 【图块与外参】 (共 8 项核心功能)", Color.FromArgb(255, 180, 80));
            AddItem(pnlScroll, ref top, "CMD_BLOCK_ERASE", "11. 穿透删除 (免炸开删图元)", "(穿透删除块内线条，按 M 键切换【联动】或【独占】)", "XSC");
            AddItem(pnlScroll, ref top, "CMD_BLOCK_COPY", "12. 穿透复制 (块中块保留成块)", "(穿透大块框选原位复制物体，块中块保留为子块不炸碎)", "XKFZ");
            AddItem(pnlScroll, ref top, "CMD_BLOCK_STYLE", "13. 块内样式 (穿透刷色线型)", "(免炸开点选/拉框改块内颜色与线型，含吸管与联动/独占)", "XKS");
            AddItem(pnlScroll, ref top, "CMD_FIX_TEXT", "14. 翻正反字 (智能纠正反字)", "(大面积框选穿透原位纠偏镜像文字，几何中心不移位)", "XFZ");
            AddItem(pnlScroll, ref top, "CMD_BLOCK_STRETCH", "15. 原位编块 (免在位拉伸平移)", "(外部框选块内线条静默S拉伸或M平移，无感修改)", "XKB");
            AddItem(pnlScroll, ref top, "CMD_MOVE_TEXT", "16. 门窗编号 (精修/字高/挪位)", "(专为天正门窗块与属性块打造：合并编号、改字体字高、对称平移)", "XMC");
            AddItem(pnlScroll, ref top, "CMD_BLOCK_ZERO", "17. 图块归零 (深度归至0层)", "(穿透各级嵌套块，强制将内部全部图元深度归入0层)", "XGL");
            AddItem(pnlScroll, ref top, "CMD_XREF_QUICKEDIT", "18. 外参快改 (底图直接改)", "(把外参解开当普通图改，用完存回原文件，含塞图/点删/撤回)", "XGW");

            top += 6;
            // 分组 3: 系统与设置 (4项)
            AddSectionHeader(pnlScroll, ref top, "▼ 【系统与辅助】 (共 4 项核心功能)", Color.FromArgb(120, 240, 150));
            AddItem(pnlScroll, ref top, "CMD_PANEL", "19. 工作台面板呼出", "(打开/置顶左侧快捷悬浮侧边栏工作台)", "XGJ");
            AddItem(pnlScroll, ref top, "CMD_IME", "20. 输入法中英文智能切换", "(绘图命令全自动英文盲打，编辑文字自动切中文)", "XSR");
            AddItem(pnlScroll, ref top, "CMD_UPDATE", "21. 商业级在线检测更新", "(智能检测云端最新版本并一键极速在线升级)", "XGX");
            AddItem(pnlScroll, ref top, "CMD_RELOAD", "22. 程序一秒级热重载", "(无需重启 AutoCAD，秒级热重载最新核心与快捷键)", "XCZ");

            top += 16;
        }

        private void AddSectionHeader(Control parent, ref int top, string title, Color color)
        {
            Panel pnlSec = new Panel();
            pnlSec.Location = new Point(14, top);
            pnlSec.Size = new Size(514, 28);
            pnlSec.BackColor = Color.FromArgb(32, 37, 48);

            Label lbl = new Label();
            lbl.Text = title;
            lbl.Font = new Font("SimSun", 9F, FontStyle.Bold);
            lbl.ForeColor = color;
            lbl.Location = new Point(10, 6);
            lbl.AutoSize = true;
            pnlSec.Controls.Add(lbl);

            parent.Controls.Add(pnlSec);
            top += 34;
        }

        private void AddItem(Control parent, ref int top, string key, string title, string subTitle, string defaultVal)
        {
            Panel card = new Panel();
            card.Location = new Point(14, top);
            card.Size = new Size(514, 52);
            card.BackColor = Color.FromArgb(28, 32, 42);
            card.BorderStyle = BorderStyle.FixedSingle;

            // 主标题 (加粗，白色)
            Label lblMain = new Label();
            lblMain.Text = title;
            lblMain.Font = new Font("SimSun", 9.5F, FontStyle.Bold);
            lblMain.ForeColor = Color.FromArgb(240, 245, 255);
            lblMain.Location = new Point(10, 6);
            lblMain.Size = new Size(295, 18);
            card.Controls.Add(lblMain);

            // 副标题说明 (8pt，浅灰，垂直留白不压字)
            Label lblSub = new Label();
            lblSub.Text = subTitle;
            lblSub.Font = new Font("SimSun", 8F);
            lblSub.ForeColor = Color.FromArgb(140, 150, 165);
            lblSub.Location = new Point(11, 28);
            lblSub.Size = new Size(295, 16);
            card.Controls.Add(lblSub);

            // 右侧输入框 (加宽至 190，聚焦青蓝)
            TextBox txt = new TextBox();
            txt.Text = defaultVal;
            txt.Font = new Font("Consolas", 9.5F, FontStyle.Regular);
            txt.BackColor = Color.FromArgb(18, 20, 26);
            txt.ForeColor = Color.FromArgb(100, 210, 255);
            txt.Location = new Point(312, 13);
            txt.Size = new Size(190, 24);
            txt.BorderStyle = BorderStyle.FixedSingle;
            card.Controls.Add(txt);

            ShortcutItem item = new ShortcutItem
            {
                Key = key,
                Title = title,
                SubTitle = subTitle,
                DefaultVal = defaultVal,
                InputBox = txt
            };
            _items.Add(item);

            parent.Controls.Add(card);
            top += 58;
        }

        private void LoadConfig()
        {
            try
            {
                _iniPath = GetIniPath();
                Dictionary<string, string> dict = Commands.LoadShortcutIniRawMap();
                if (dict.Count == 0) return;

                foreach (ShortcutItem item in _items)
                {
                    if (dict.ContainsKey(item.Key))
                    {
                        item.InputBox.Text = dict[item.Key];
                    }
                }
            }
            catch { }
        }

        private static HashSet<string> CollectExternalCommandConflicts()
        {
            HashSet<string> conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] acadBuiltins = new string[]
            {
                "L", "C", "M", "CO", "CP", "E", "TR", "EX", "S", "F", "MI", "RO", "SC", "X", "B", "Z", "P",
                "RE", "REA", "LA", "O", "AR", "PL", "REC", "DI", "ID", "D", "T", "MT", "H", "A", "XL", "BR",
                "J", "PE", "MA", "CH", "MO", "PR", "PU", "W", "I", "DR", "OP", "ST", "LT", "LW",
                "LINE", "CIRCLE", "MOVE", "COPY", "ERASE", "TRIM", "EXTEND", "STRETCH", "FILLET", "MIRROR",
                "ROTATE", "SCALE", "EXPLODE", "BLOCK", "ZOOM", "PAN", "REGEN", "REGENALL", "LAYER", "OFFSET",
                "PLINE", "RECTANG", "DIM", "TEXT", "MTEXT", "HATCH", "SAVE", "QSAVE", "OPEN", "PLOT", "UNDO", "U"
            };
            for (int i = 0; i < acadBuiltins.Length; i++) conflicts.Add(acadBuiltins[i]);

            // 扫描本机常见第三方插件菜单别名（如海龙 <kjj>、天正命令）
            try
            {
                string[] menuPaths = new string[]
                {
                    @"D:\《海龙软件》\Sys\系统\MenuRes\mMenu.mnu",
                    @"C:\《海龙软件》\Sys\系统\MenuRes\mMenu.mnu",
                    @"C:\Tangent\TArchT30V1\sys24x64\Tch.tmn",
                    @"C:\Tangent\TArchT30V1\sys24x64\tch.mns"
                };
                for (int pIdx = 0; pIdx < menuPaths.Length; pIdx++)
                {
                    if (!File.Exists(menuPaths[pIdx])) continue;
                    string[] mLines = File.ReadAllLines(menuPaths[pIdx], System.Text.Encoding.GetEncoding(936));
                    for (int li = 0; li < mLines.Length; li++)
                    {
                        string ln = mLines[li].Trim();
                        System.Text.RegularExpressions.Match am = System.Text.RegularExpressions.Regex.Match(ln, @"<([A-Za-z0-9_]+)>");
                        if (am.Success) conflicts.Add(am.Groups[1].Value.ToUpperInvariant());
                        int closeIdx = ln.IndexOf(']');
                        if (closeIdx > 0 && closeIdx < ln.Length - 1)
                        {
                            string macro = ln.Substring(closeIdx + 1).Trim();
                            macro = System.Text.RegularExpressions.Regex.Replace(macro, @"^(\^[CcPpZz])+", "");
                            string cmd = macro.Split(new char[] { ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0].TrimStart('_', '.');
                            if (!string.IsNullOrEmpty(cmd) && cmd.Length <= 20 && System.Text.RegularExpressions.Regex.IsMatch(cmd, @"^[A-Za-z0-9_]+$"))
                            {
                                conflicts.Add(cmd.ToUpperInvariant());
                            }
                        }
                    }
                }
            }
            catch { }

            return conflicts;
        }

        private string SuggestSafeAlias(string baseAlias, HashSet<string> usedInToolbox, HashSet<string> externalSet)
        {
            string clean = baseAlias.Trim().ToUpperInvariant();
            if (!usedInToolbox.Contains(clean) && !externalSet.Contains(clean)) return clean;

            string[] suffixes = new string[] { "K", "X", "2", "3", "4" };
            for (int i = 0; i < suffixes.Length; i++)
            {
                string cand = clean + suffixes[i];
                if (!usedInToolbox.Contains(cand) && !externalSet.Contains(cand)) return cand;
            }
            for (int n = 1; n <= 99; n++)
            {
                string cand = "XY" + n.ToString();
                if (!usedInToolbox.Contains(cand) && !externalSet.Contains(cand)) return cand;
            }
            return clean + "_XY";
        }

        private bool ValidateShortcutsBeforeSave(out List<string> autoFixedNotes)
        {
            autoFixedNotes = new List<string>();
            Color normalBg = Color.FromArgb(35, 39, 48);
            Color errorBg = Color.FromArgb(95, 38, 42);

            // 1. 恢复背景色并规范化中英文逗号、空格、大小写
            Dictionary<string, ShortcutItem> seenInternal = new Dictionary<string, ShortcutItem>(StringComparer.OrdinalIgnoreCase);
            List<string> internalConflicts = new List<string>();
            HashSet<string> allToolboxAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ShortcutItem item in _items)
            {
                item.InputBox.BackColor = normalBg;
                string raw = item.InputBox.Text.Replace("，", ",").Trim();
                string[] parts = raw.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                List<string> cleanedParts = new List<string>();

                for (int i = 0; i < parts.Length; i++)
                {
                    string alias = parts[i].Trim().ToUpperInvariant();
                    if (string.IsNullOrEmpty(alias)) continue;
                    if (!cleanedParts.Contains(alias)) cleanedParts.Add(alias);

                    if (seenInternal.ContainsKey(alias))
                    {
                        ShortcutItem prev = seenInternal[alias];
                        if (prev != item)
                        {
                            prev.InputBox.BackColor = errorBg;
                            item.InputBox.BackColor = errorBg;
                            internalConflicts.Add(string.Format("• 别名【{0}】同时被 [{1}] 和 [{2}] 占用", alias, prev.Key, item.Key));
                        }
                    }
                    else
                    {
                        seenInternal[alias] = item;
                    }
                    allToolboxAliases.Add(alias);
                }

                if (cleanedParts.Count == 0)
                {
                    item.InputBox.BackColor = errorBg;
                    internalConflicts.Add(string.Format("• [{0}] 快捷键不能为空（建议默认：{1}）", item.Key, item.DefaultVal));
                }
                else
                {
                    item.InputBox.Text = string.Join(", ", cleanedParts.ToArray());
                }
            }

            if (internalConflicts.Count > 0)
            {
                MessageBox.Show(
                    "检测到工具箱内部快捷键冲突或空值，请修改标红项：\n\n" + string.Join("\n", internalConflicts.ToArray()),
                    "快捷键防冲突拦截",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return false;
            }

            // 2. 检测与 CAD 原生命令及海龙/天正第三方插件的碰撞
            HashSet<string> externalConflicts = CollectExternalCommandConflicts();
            List<string> extWarnings = new List<string>();
            Dictionary<ShortcutItem, List<string>> pendingSuggestions = new Dictionary<ShortcutItem, List<string>>();

            foreach (ShortcutItem item in _items)
            {
                string[] parts = item.InputBox.Text.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                List<string> suggestedList = new List<string>();
                bool itemHasExtConflict = false;

                for (int i = 0; i < parts.Length; i++)
                {
                    string alias = parts[i].Trim().ToUpperInvariant();
                    if (externalConflicts.Contains(alias))
                    {
                        itemHasExtConflict = true;
                        string safe = SuggestSafeAlias(alias, allToolboxAliases, externalConflicts);
                        allToolboxAliases.Add(safe);
                        suggestedList.Add(safe);
                        extWarnings.Add(string.Format("• [{0}] 与 CAD 原生或外部插件命令冲突 → 推荐改为【{1}】", alias, safe));
                    }
                    else
                    {
                        suggestedList.Add(alias);
                    }
                }

                if (itemHasExtConflict)
                {
                    item.InputBox.BackColor = Color.FromArgb(88, 68, 30);
                    pendingSuggestions[item] = suggestedList;
                }
            }

            if (extWarnings.Count > 0)
            {
                DialogResult dr = MessageBox.Show(
                    "防冲突检测发现以下快捷键与 CAD 原生或已安装外部插件重名：\n\n"
                    + string.Join("\n", extWarnings.ToArray())
                    + "\n\n是否自动替换为推荐的不冲突快捷键？\n（选【是】自动采用推荐名，【否】保留强制保存，【取消】返回手动修改）",
                    "外部命令防冲突提示",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);

                if (dr == DialogResult.Cancel) return false;
                if (dr == DialogResult.Yes)
                {
                    foreach (KeyValuePair<ShortcutItem, List<string>> kv in pendingSuggestions)
                    {
                        kv.Key.InputBox.Text = string.Join(", ", kv.Value.ToArray());
                        kv.Key.InputBox.BackColor = normalBg;
                    }
                    autoFixedNotes.Add("已自动避让冲突命令。");
                }
            }

            return true;
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            try
            {
                List<string> autoNotes;
                if (!ValidateShortcutsBeforeSave(out autoNotes))
                {
                    return;
                }

                _iniPath = GetIniPath();
                List<string> lines = new List<string>();
                lines.Add("; ========================================================");
                lines.Add("; XY工具箱 - 快捷键配置文件 (shortcuts.ini)");
                lines.Add("; 规范: 每项默认 1 个 [X + 中文首字母] 命令，可按需手动修改或逗号追加");
                lines.Add("; ========================================================");
                lines.Add("[Shortcuts]");

                foreach (ShortcutItem item in _items)
                {
                    lines.Add(item.Key + "=" + item.InputBox.Text.Trim());
                }
                lines.Add("ENABLE_00_LEGACY=0");

                File.WriteAllLines(_iniPath, lines.ToArray(), System.Text.Encoding.GetEncoding("gb18030"));

                // 重新生成 shortcuts.lsp 映射并向所有已打开图纸即时加载 + 刷新左侧面板快捷键显示
                string lspPath = UpdateShortcutsLsp();
                Commands.BroadcastLoadShortcutsLsp(lspPath);
                Commands.RefreshPaletteShortcuts();
                try { Commands.ExportToolboxCommandsForDynamicIsland(Commands.GetApplicationDirectory()); } catch { }

                MessageBox.Show("★ 全套快捷键已通过防冲突校验并保存生效！\n无需重启 AutoCAD，可直接输入新命令使用。",
                                "快捷键配置保存成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                this.Close();
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("保存快捷键失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private string UpdateShortcutsLsp()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ShortcutItem item in _items)
            {
                map[item.Key] = item.InputBox.Text.Trim();
            }
            return Commands.GenerateShortcutsLspFromMap(_iniPath, map);
        }

        private void BtnNotepad_Click(object sender, EventArgs e)
        {
            try
            {
                _iniPath = GetIniPath();
                if (!File.Exists(_iniPath))
                {
                    BtnSave_Click(null, null);
                }
                Process.Start("notepad.exe", _iniPath);
                this.Close();
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("启动记事本失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BtnDefault_Click(object sender, EventArgs e)
        {
            foreach (ShortcutItem item in _items)
            {
                item.InputBox.Text = item.DefaultVal;
            }
        }
    }

    public class LayerMergeDialog : Form
    {
        private ComboBox cboSrc;
        private Button btnPickSrc;

        private RadioButton rdoPrefix;
        private TextBox txtPrefix;
        private TextBox txtBaseName;
        private Button btnPickName;
        private Label lblPreview;

        private Panel pnlColor;
        private Label lblColorDesc;
        private Button btnChangeColor;
        private CheckBox chkInheritColor;

        private ComboBox cboLinetype;
        private CheckBox chkInheritLinetype;

        private RadioButton rdoPickExist;
        private ComboBox cboTar;
        private Button btnPickTar;

        private Label lblColorBTitle;
        private Panel pnlColorB;
        private Label lblColorDescB;
        private Button btnChangeColorB;
        private CheckBox chkInheritColorB;

        private Label lblLtBTitle;
        private ComboBox cboLinetypeB;
        private CheckBox chkInheritLinetypeB;

        private CheckBox chkByLayer;
        private CheckBox chkVP;
        private Button btnMerge;
        private Button btnCancel;
        private Button btnSetKey;

        private Autodesk.AutoCAD.Colors.Color _chosenColor = null;
        private Autodesk.AutoCAD.Colors.Color _srcColor = null;
        private string _srcLinetype = "Continuous";

        private Autodesk.AutoCAD.Colors.Color _chosenColorB = null;
        private Autodesk.AutoCAD.Colors.Color _tarBOriginalColor = null;
        private string _tarBOriginalLinetype = "Continuous";

        public LayerMergeDialog()
        {
            InitializeComponent();
            RefreshLayerList();
            RefreshLinetypeList();
            rdoPickExist.Checked = true;
            UpdateModeUI(false);
            UpdateTargetPreview();
        }

        private void InitializeComponent()
        {
            this.Text = "XY工具箱 - 图层标准合并与规范器 (XHB)";
            try
            {
                string icoPath = Commands.GetAppIconPath();
                if (!string.IsNullOrEmpty(icoPath))
                {
                    this.Icon = new Icon(icoPath);
                }
            }
            catch { }
            this.Size = new Size(520, 595);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(248, 250, 252);
            this.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            int pad = 16;
            int w = 472;
            int top = 12;

            // 1. 源图层
            GroupBox grpSrc = new GroupBox();
            grpSrc.Text = " 源图层 (要合并/规范化重命名) ";
            grpSrc.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            grpSrc.ForeColor = Color.FromArgb(30, 41, 59);
            grpSrc.Location = new Point(pad, top);
            grpSrc.Size = new Size(w, 65);

            Label lblSrc = new Label();
            lblSrc.Text = "源 图 层:";
            lblSrc.Font = new Font("Microsoft YaHei UI", 9F);
            lblSrc.ForeColor = Color.FromArgb(71, 85, 105);
            lblSrc.Location = new Point(12, 26);
            lblSrc.Size = new Size(60, 22);
            grpSrc.Controls.Add(lblSrc);

            cboSrc = new ComboBox();
            cboSrc.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSrc.Font = new Font("Microsoft YaHei UI", 9F);
            cboSrc.Location = new Point(75, 23);
            cboSrc.Size = new Size(275, 24);
            cboSrc.SelectedIndexChanged += CboSrc_SelectedIndexChanged;
            grpSrc.Controls.Add(cboSrc);

            btnPickSrc = new Button();
            btnPickSrc.Text = "图面拾取...";
            btnPickSrc.Font = new Font("Microsoft YaHei UI", 8.5F);
            btnPickSrc.Location = new Point(360, 22);
            btnPickSrc.Size = new Size(98, 26);
            btnPickSrc.BackColor = Color.FromArgb(241, 245, 249);
            btnPickSrc.Click += BtnPickSrc_Click;
            grpSrc.Controls.Add(btnPickSrc);

            this.Controls.Add(grpSrc);
            top += 74;

            // 2. 目标图层及规范化配置
            GroupBox grpTar = new GroupBox();
            grpTar.Text = " 目标图层 (保留/合并到/规范化命名) ";
            grpTar.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            grpTar.ForeColor = Color.FromArgb(30, 41, 59);
            grpTar.Location = new Point(pad, top);
            grpTar.Size = new Size(w, 288);

            // 模式 A
            rdoPrefix = new RadioButton();
            rdoPrefix.Text = "模式 A：添加前缀 / 自由修改新层名 (无参考图层时推荐)";
            rdoPrefix.Font = new Font("Microsoft YaHei UI", 8.5F);
            rdoPrefix.ForeColor = Color.FromArgb(100, 116, 139);
            rdoPrefix.Location = new Point(12, 22);
            rdoPrefix.Size = new Size(430, 22);
            rdoPrefix.Checked = false;
            rdoPrefix.CheckedChanged += (s, e) => { if (rdoPrefix.Checked) UpdateModeUI(true); };
            grpTar.Controls.Add(rdoPrefix);

            Label lblPrefix = new Label();
            lblPrefix.Text = "前缀(记忆):";
            lblPrefix.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblPrefix.ForeColor = Color.FromArgb(71, 85, 105);
            lblPrefix.Location = new Point(28, 52);
            lblPrefix.Size = new Size(68, 22);
            grpTar.Controls.Add(lblPrefix);

            txtPrefix = new TextBox();
            txtPrefix.Text = LoadLastPrefix();
            txtPrefix.Font = new Font("Consolas", 9.5F, FontStyle.Bold);
            txtPrefix.ForeColor = Color.FromArgb(2, 132, 199);
            txtPrefix.Location = new Point(98, 49);
            txtPrefix.Size = new Size(68, 24);
            txtPrefix.TextChanged += (s, e) => { UpdateTargetPreview(); };
            txtPrefix.Enter += (s, e) => { rdoPrefix.Checked = true; UpdateModeUI(true); };
            grpTar.Controls.Add(txtPrefix);

            Label lblBase = new Label();
            lblBase.Text = "图层名称:";
            lblBase.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblBase.ForeColor = Color.FromArgb(71, 85, 105);
            lblBase.Location = new Point(175, 52);
            lblBase.Size = new Size(60, 22);
            grpTar.Controls.Add(lblBase);

            txtBaseName = new TextBox();
            txtBaseName.Text = "门";
            txtBaseName.Font = new Font("Microsoft YaHei UI", 9F);
            txtBaseName.Location = new Point(238, 49);
            txtBaseName.Size = new Size(118, 24);
            txtBaseName.TextChanged += (s, e) => { UpdateTargetPreview(); };
            txtBaseName.Enter += (s, e) => { rdoPrefix.Checked = true; UpdateModeUI(true); };
            grpTar.Controls.Add(txtBaseName);

            btnPickName = new Button();
            btnPickName.Text = "图面拾取名";
            btnPickName.Font = new Font("Microsoft YaHei UI", 8F);
            btnPickName.Location = new Point(362, 48);
            btnPickName.Size = new Size(95, 25);
            btnPickName.BackColor = Color.FromArgb(241, 245, 249);
            btnPickName.Click += BtnPickName_Click;
            grpTar.Controls.Add(btnPickName);

            // 最终目标层预览
            Label lblPreviewTitle = new Label();
            lblPreviewTitle.Text = "最终目标层:";
            lblPreviewTitle.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblPreviewTitle.ForeColor = Color.FromArgb(71, 85, 105);
            lblPreviewTitle.Location = new Point(28, 81);
            lblPreviewTitle.Size = new Size(68, 22);
            grpTar.Controls.Add(lblPreviewTitle);

            lblPreview = new Label();
            lblPreview.Text = "UDG-门";
            lblPreview.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            lblPreview.ForeColor = Color.FromArgb(16, 185, 129);
            lblPreview.Location = new Point(98, 81);
            lblPreview.Size = new Size(360, 22);
            grpTar.Controls.Add(lblPreview);

            // 图层颜色
            Label lblColor = new Label();
            lblColor.Text = "图层颜色:";
            lblColor.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblColor.ForeColor = Color.FromArgb(71, 85, 105);
            lblColor.Location = new Point(28, 110);
            lblColor.Size = new Size(68, 22);
            grpTar.Controls.Add(lblColor);

            pnlColor = new Panel();
            pnlColor.BackColor = Color.Red;
            pnlColor.BorderStyle = BorderStyle.FixedSingle;
            pnlColor.Location = new Point(98, 109);
            pnlColor.Size = new Size(24, 22);
            grpTar.Controls.Add(pnlColor);

            lblColorDesc = new Label();
            lblColorDesc.Text = "1 (红)";
            lblColorDesc.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblColorDesc.ForeColor = Color.FromArgb(51, 65, 85);
            lblColorDesc.Location = new Point(128, 111);
            lblColorDesc.Size = new Size(55, 20);
            grpTar.Controls.Add(lblColorDesc);

            btnChangeColor = new Button();
            btnChangeColor.Text = "修改颜色...";
            btnChangeColor.Font = new Font("Microsoft YaHei UI", 8F);
            btnChangeColor.Location = new Point(188, 108);
            btnChangeColor.Size = new Size(78, 24);
            btnChangeColor.BackColor = Color.FromArgb(241, 245, 249);
            btnChangeColor.Click += BtnChangeColor_Click;
            grpTar.Controls.Add(btnChangeColor);

            chkInheritColor = new CheckBox();
            chkInheritColor.Text = "继承源层颜色";
            chkInheritColor.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkInheritColor.ForeColor = Color.FromArgb(71, 85, 105);
            chkInheritColor.Checked = true;
            chkInheritColor.Location = new Point(275, 110);
            chkInheritColor.Size = new Size(120, 20);
            chkInheritColor.CheckedChanged += ChkInheritColor_CheckedChanged;
            grpTar.Controls.Add(chkInheritColor);

            // 图层线型设置
            Label lblLt = new Label();
            lblLt.Text = "图层线型:";
            lblLt.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblLt.ForeColor = Color.FromArgb(71, 85, 105);
            lblLt.Location = new Point(28, 140);
            lblLt.Size = new Size(68, 22);
            grpTar.Controls.Add(lblLt);

            cboLinetype = new ComboBox();
            cboLinetype.DropDownStyle = ComboBoxStyle.DropDownList;
            cboLinetype.Font = new Font("Microsoft YaHei UI", 8.5F);
            cboLinetype.Location = new Point(98, 137);
            cboLinetype.Size = new Size(168, 24);
            cboLinetype.SelectedIndexChanged += (s, e) => {
                if (cboLinetype.SelectedItem != null && (string)cboLinetype.SelectedItem != _srcLinetype)
                {
                    chkInheritLinetype.Checked = false;
                }
            };
            grpTar.Controls.Add(cboLinetype);

            chkInheritLinetype = new CheckBox();
            chkInheritLinetype.Text = "继承源层线型";
            chkInheritLinetype.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkInheritLinetype.ForeColor = Color.FromArgb(71, 85, 105);
            chkInheritLinetype.Checked = true;
            chkInheritLinetype.Location = new Point(275, 139);
            chkInheritLinetype.Size = new Size(120, 20);
            chkInheritLinetype.CheckedChanged += (s, e) => {
                if (chkInheritLinetype.Checked && !string.IsNullOrEmpty(_srcLinetype))
                {
                    if (cboLinetype.Items.Contains(_srcLinetype))
                        cboLinetype.SelectedItem = _srcLinetype;
                }
            };
            grpTar.Controls.Add(chkInheritLinetype);

            // 模式 B
            rdoPickExist = new RadioButton();
            rdoPickExist.Text = "模式 B：从图面拾取或下拉选择已有目标图层";
            rdoPickExist.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            rdoPickExist.ForeColor = Color.FromArgb(3, 105, 161);
            rdoPickExist.Location = new Point(12, 175);
            rdoPickExist.Size = new Size(255, 22);
            rdoPickExist.Checked = true;
            rdoPickExist.CheckedChanged += (s, e) => { if (rdoPickExist.Checked) UpdateModeUI(false); };
            grpTar.Controls.Add(rdoPickExist);

            cboTar = new ComboBox();
            cboTar.DropDownStyle = ComboBoxStyle.DropDownList;
            cboTar.Font = new Font("Microsoft YaHei UI", 8.5F);
            cboTar.Location = new Point(270, 173);
            cboTar.Size = new Size(100, 24);
            cboTar.SelectedIndexChanged += (s, e) => { rdoPickExist.Checked = true; UpdateTargetPreview(); OnTargetBChanged(); };
            grpTar.Controls.Add(cboTar);

            btnPickTar = new Button();
            btnPickTar.Text = "拾取目标层...";
            btnPickTar.Font = new Font("Microsoft YaHei UI", 8F);
            btnPickTar.Location = new Point(375, 173);
            btnPickTar.Size = new Size(82, 25);
            btnPickTar.BackColor = Color.FromArgb(241, 245, 249);
            btnPickTar.Click += BtnPickTar_Click;
            grpTar.Controls.Add(btnPickTar);

            // 模式 B 图层颜色设置
            lblColorBTitle = new Label();
            lblColorBTitle.Text = "图层颜色:";
            lblColorBTitle.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblColorBTitle.ForeColor = Color.FromArgb(71, 85, 105);
            lblColorBTitle.Location = new Point(28, 204);
            lblColorBTitle.Size = new Size(68, 22);
            grpTar.Controls.Add(lblColorBTitle);

            pnlColorB = new Panel();
            pnlColorB.BackColor = Color.Yellow;
            pnlColorB.BorderStyle = BorderStyle.FixedSingle;
            pnlColorB.Location = new Point(98, 203);
            pnlColorB.Size = new Size(24, 22);
            grpTar.Controls.Add(pnlColorB);

            lblColorDescB = new Label();
            lblColorDescB.Text = "2 (黄)";
            lblColorDescB.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblColorDescB.ForeColor = Color.FromArgb(51, 65, 85);
            lblColorDescB.Location = new Point(128, 205);
            lblColorDescB.Size = new Size(55, 20);
            grpTar.Controls.Add(lblColorDescB);

            btnChangeColorB = new Button();
            btnChangeColorB.Text = "修改颜色...";
            btnChangeColorB.Font = new Font("Microsoft YaHei UI", 8F);
            btnChangeColorB.Location = new Point(188, 202);
            btnChangeColorB.Size = new Size(78, 24);
            btnChangeColorB.BackColor = Color.FromArgb(241, 245, 249);
            btnChangeColorB.Click += BtnChangeColorB_Click;
            grpTar.Controls.Add(btnChangeColorB);

            chkInheritColorB = new CheckBox();
            chkInheritColorB.Text = "继承源层颜色";
            chkInheritColorB.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkInheritColorB.ForeColor = Color.FromArgb(71, 85, 105);
            chkInheritColorB.Checked = true;
            chkInheritColorB.Location = new Point(275, 204);
            chkInheritColorB.Size = new Size(120, 20);
            chkInheritColorB.CheckedChanged += ChkInheritColorB_CheckedChanged;
            grpTar.Controls.Add(chkInheritColorB);

            // 模式 B 图层线型设置
            lblLtBTitle = new Label();
            lblLtBTitle.Text = "图层线型:";
            lblLtBTitle.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblLtBTitle.ForeColor = Color.FromArgb(71, 85, 105);
            lblLtBTitle.Location = new Point(28, 234);
            lblLtBTitle.Size = new Size(68, 22);
            grpTar.Controls.Add(lblLtBTitle);

            cboLinetypeB = new ComboBox();
            cboLinetypeB.DropDownStyle = ComboBoxStyle.DropDownList;
            cboLinetypeB.Font = new Font("Microsoft YaHei UI", 8.5F);
            cboLinetypeB.Location = new Point(98, 231);
            cboLinetypeB.Size = new Size(168, 24);
            cboLinetypeB.SelectedIndexChanged += (s, e) => {
                if (cboLinetypeB.SelectedItem != null && (string)cboLinetypeB.SelectedItem != _srcLinetype)
                {
                    chkInheritLinetypeB.Checked = false;
                }
            };
            grpTar.Controls.Add(cboLinetypeB);

            chkInheritLinetypeB = new CheckBox();
            chkInheritLinetypeB.Text = "继承源层线型";
            chkInheritLinetypeB.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkInheritLinetypeB.ForeColor = Color.FromArgb(71, 85, 105);
            chkInheritLinetypeB.Checked = true;
            chkInheritLinetypeB.Location = new Point(275, 233);
            chkInheritLinetypeB.Size = new Size(120, 20);
            chkInheritLinetypeB.CheckedChanged += (s, e) => {
                if (chkInheritLinetypeB.Checked && !string.IsNullOrEmpty(_srcLinetype))
                {
                    if (cboLinetypeB.Items.Contains(_srcLinetype))
                        cboLinetypeB.SelectedItem = _srcLinetype;
                }
            };
            grpTar.Controls.Add(chkInheritLinetypeB);

            this.Controls.Add(grpTar);
            top += 298;

            // 3. 合并选项
            GroupBox grpOpt = new GroupBox();
            grpOpt.Text = " 合并与转换选项 (深度穿透处理) ";
            grpOpt.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            grpOpt.ForeColor = Color.FromArgb(30, 41, 59);
            grpOpt.Location = new Point(pad, top);
            grpOpt.Size = new Size(w, 80);

            chkByLayer = new CheckBox();
            chkByLayer.Text = "图元强制 ByLayer 颜色与线型 (穿透图块内部图元，净化图元)";
            chkByLayer.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkByLayer.ForeColor = Color.FromArgb(51, 65, 85);
            chkByLayer.Checked = false;
            chkByLayer.Location = new Point(12, 24);
            chkByLayer.Size = new Size(430, 22);
            grpOpt.Controls.Add(chkByLayer);

            chkVP = new CheckBox();
            chkVP.Text = "继承视口覆盖 (各布局视口内冻结与视口局部覆盖颜色/线型同步)";
            chkVP.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkVP.ForeColor = Color.FromArgb(51, 65, 85);
            chkVP.Checked = true;
            chkVP.Location = new Point(12, 50);
            chkVP.Size = new Size(430, 22);
            grpOpt.Controls.Add(chkVP);

            this.Controls.Add(grpOpt);
            top += 90;

            // 底部按钮栏
            btnSetKey = new Button();
            btnSetKey.Text = "快捷键设置 (XYSZ)...";
            btnSetKey.Font = new Font("Microsoft YaHei UI", 9F);
            btnSetKey.Location = new Point(pad, top);
            btnSetKey.Size = new Size(145, 32);
            btnSetKey.BackColor = Color.White;
            btnSetKey.Click += (s, e) => Commands.ShowShortcutConfigDialog();
            this.Controls.Add(btnSetKey);

            btnMerge = new Button();
            btnMerge.Text = "确定合并 / 极速转换";
            btnMerge.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            btnMerge.ForeColor = Color.White;
            btnMerge.BackColor = Color.FromArgb(14, 165, 233);
            btnMerge.FlatStyle = FlatStyle.Flat;
            btnMerge.FlatAppearance.BorderSize = 0;
            btnMerge.Location = new Point(265, top);
            btnMerge.Size = new Size(140, 32);
            btnMerge.Click += BtnMerge_Click;
            this.Controls.Add(btnMerge);

            btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Font = new Font("Microsoft YaHei UI", 9F);
            btnCancel.Location = new Point(415, top);
            btnCancel.Size = new Size(72, 32);
            btnCancel.BackColor = Color.White;
            btnCancel.Click += (s, e) => this.Close();
            this.Controls.Add(btnCancel);
        }

        private void UpdateModeUI(bool isModeA)
        {
            if (isModeA)
            {
                rdoPrefix.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
                rdoPrefix.ForeColor = Color.FromArgb(3, 105, 161);
                rdoPickExist.Font = new Font("Microsoft YaHei UI", 8.5F);
                rdoPickExist.ForeColor = Color.FromArgb(100, 116, 139);
            }
            else
            {
                rdoPickExist.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
                rdoPickExist.ForeColor = Color.FromArgb(3, 105, 161);
                rdoPrefix.Font = new Font("Microsoft YaHei UI", 8.5F);
                rdoPrefix.ForeColor = Color.FromArgb(100, 116, 139);
            }

            txtPrefix.Enabled = isModeA;
            txtBaseName.Enabled = isModeA;
            btnPickName.Enabled = isModeA;
            btnChangeColor.Enabled = isModeA;
            chkInheritColor.Enabled = isModeA;
            cboLinetype.Enabled = isModeA;
            chkInheritLinetype.Enabled = isModeA;

            cboTar.Enabled = !isModeA;
            btnPickTar.Enabled = !isModeA;
            btnChangeColorB.Enabled = !isModeA;
            chkInheritColorB.Enabled = !isModeA;
            cboLinetypeB.Enabled = !isModeA;
            chkInheritLinetypeB.Enabled = !isModeA;

            if (!isModeA)
            {
                OnTargetBChanged();
            }

            UpdateTargetPreview();
        }

        private void UpdateTargetPreview()
        {
            if (lblPreview == null) return;

            string targetName = "";
            if (rdoPrefix.Checked)
            {
                targetName = (txtPrefix.Text.Trim() + txtBaseName.Text.Trim());
            }
            else
            {
                targetName = cboTar.SelectedItem as string ?? "";
            }

            if (string.IsNullOrEmpty(targetName))
            {
                lblPreview.Text = "(请指定或拾取目标图层)";
                lblPreview.ForeColor = Color.FromArgb(100, 116, 139);
                return;
            }

            bool exists = LayerExistsInDrawing(targetName);
            if (exists)
            {
                lblPreview.Text = targetName + "  (图纸中已存在此层，将直接合并)";
                lblPreview.ForeColor = Color.FromArgb(2, 132, 199);
            }
            else
            {
                lblPreview.Text = targetName + "  (图纸中无此层，确定时自动新建并继承属性)";
                lblPreview.ForeColor = Color.FromArgb(16, 185, 129);
            }
        }

        private bool LayerExistsInDrawing(string layerName)
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                using (doc.LockDocument())
                {
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                        bool res = lt.Has(layerName);
                        tr.Commit();
                        return res;
                    }
                }
            }
            catch { return false; }
        }

        public void RefreshLinetypeList()
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Database db = doc.Database;
                using (doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        LinetypeTable lt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                        cboLinetype.Items.Clear();
                        cboLinetypeB.Items.Clear();
                        foreach (ObjectId id in lt)
                        {
                            LinetypeTableRecord ltr = (LinetypeTableRecord)tr.GetObject(id, OpenMode.ForRead);
                            cboLinetype.Items.Add(ltr.Name);
                            cboLinetypeB.Items.Add(ltr.Name);
                        }
                        tr.Commit();
                    }
                }
                if (cboLinetype.Items.Contains("Continuous"))
                    cboLinetype.SelectedItem = "Continuous";
                else if (cboLinetype.Items.Count > 0)
                    cboLinetype.SelectedIndex = 0;

                if (cboLinetypeB.Items.Contains("Continuous"))
                    cboLinetypeB.SelectedItem = "Continuous";
                else if (cboLinetypeB.Items.Count > 0)
                    cboLinetypeB.SelectedIndex = 0;
            }
            catch { }
        }

        private void CboSrc_SelectedIndexChanged(object sender, EventArgs e)
        {
            string src = cboSrc.SelectedItem as string;
            if (string.IsNullOrEmpty(src)) return;

            // 提取基础层名
            txtBaseName.Text = ExtractBaseLayerName(src);

            // 读取源图层颜色与线型
            ReadSourceLayerProperties(src);

            UpdateTargetPreview();
        }

        private void ReadSourceLayerProperties(string layerName)
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                using (doc.LockDocument())
                {
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                        if (lt.Has(layerName))
                        {
                            LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[layerName], OpenMode.ForRead);
                            _srcColor = ltr.Color;
                            
                            // 读取线型名
                            LinetypeTableRecord ltRec = tr.GetObject(ltr.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord;
                            if (ltRec != null)
                            {
                                _srcLinetype = ltRec.Name;
                            }
                            else
                            {
                                _srcLinetype = "Continuous";
                            }
                        }
                        tr.Commit();
                    }
                }

                if (chkInheritColor.Checked || _chosenColor == null)
                {
                    _chosenColor = _srcColor;
                    UpdateColorDisplay(_srcColor);
                }

                if (chkInheritLinetype.Checked && !string.IsNullOrEmpty(_srcLinetype))
                {
                    if (cboLinetype.Items.Contains(_srcLinetype))
                        cboLinetype.SelectedItem = _srcLinetype;
                }

                if (chkInheritColorB.Checked || _chosenColorB == null)
                {
                    _chosenColorB = _srcColor;
                    UpdateColorBDisplay(_srcColor);
                }

                if (chkInheritLinetypeB.Checked && !string.IsNullOrEmpty(_srcLinetype))
                {
                    if (cboLinetypeB.Items.Contains(_srcLinetype))
                        cboLinetypeB.SelectedItem = _srcLinetype;
                }
            }
            catch { }
        }

        private void OnTargetBChanged()
        {
            if (cboTar == null || cboTar.SelectedItem == null) return;
            string tarName = cboTar.SelectedItem.ToString();
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Database db = doc.Database;
                using (doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                        if (lt.Has(tarName))
                        {
                            LayerTableRecord tarLtr = (LayerTableRecord)tr.GetObject(lt[tarName], OpenMode.ForRead);
                            _tarBOriginalColor = tarLtr.Color;
                            LinetypeTableRecord ltRec = tr.GetObject(tarLtr.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord;
                            _tarBOriginalLinetype = (ltRec != null) ? ltRec.Name : "Continuous";
                        }
                        tr.Commit();
                    }
                }

                if (chkInheritColorB.Checked)
                {
                    _chosenColorB = _srcColor;
                    UpdateColorBDisplay(_srcColor);
                }
                else
                {
                    _chosenColorB = _tarBOriginalColor;
                    UpdateColorBDisplay(_tarBOriginalColor);
                }

                if (chkInheritLinetypeB.Checked && !string.IsNullOrEmpty(_srcLinetype))
                {
                    if (cboLinetypeB.Items.Contains(_srcLinetype))
                        cboLinetypeB.SelectedItem = _srcLinetype;
                }
                else
                {
                    if (cboLinetypeB.Items.Contains(_tarBOriginalLinetype))
                        cboLinetypeB.SelectedItem = _tarBOriginalLinetype;
                }
            }
            catch { }
        }

        private void UpdateColorBDisplay(Autodesk.AutoCAD.Colors.Color c)
        {
            if (c == null) return;
            try
            {
                pnlColorB.BackColor = c.ColorValue;
                short idx = c.ColorIndex;
                lblColorDescB.Text = idx + " (" + GetColorName(idx) + ")";
            }
            catch { }
        }

        private void BtnChangeColorB_Click(object sender, EventArgs e)
        {
            try
            {
                Autodesk.AutoCAD.Windows.ColorDialog dlg = new Autodesk.AutoCAD.Windows.ColorDialog();
                if (_chosenColorB != null) dlg.Color = _chosenColorB;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _chosenColorB = dlg.Color;
                    chkInheritColorB.Checked = false;
                    UpdateColorBDisplay(_chosenColorB);
                }
            }
            catch { }
        }

        private void ChkInheritColorB_CheckedChanged(object sender, EventArgs e)
        {
            if (chkInheritColorB.Checked)
            {
                if (_srcColor != null)
                {
                    _chosenColorB = _srcColor;
                    UpdateColorBDisplay(_srcColor);
                }
            }
            else
            {
                if (_tarBOriginalColor != null)
                {
                    _chosenColorB = _tarBOriginalColor;
                    UpdateColorBDisplay(_tarBOriginalColor);
                }
            }
        }

        private void UpdateColorDisplay(Autodesk.AutoCAD.Colors.Color c)
        {
            if (c == null) return;
            try
            {
                pnlColor.BackColor = c.ColorValue;
                short idx = c.ColorIndex;
                lblColorDesc.Text = idx + " (" + GetColorName(idx) + ")";
            }
            catch { }
        }

        private string GetColorName(short colorIndex)
        {
            switch (colorIndex)
            {
                case 1: return "红";
                case 2: return "黄";
                case 3: return "绿";
                case 4: return "青";
                case 5: return "蓝";
                case 6: return "洋红";
                case 7: return "白/黑";
                case 8: return "灰";
                case 9: return "浅灰";
                default: return "索引" + colorIndex;
            }
        }

        private void BtnChangeColor_Click(object sender, EventArgs e)
        {
            try
            {
                Autodesk.AutoCAD.Windows.ColorDialog dlg = new Autodesk.AutoCAD.Windows.ColorDialog();
                if (_chosenColor != null)
                {
                    dlg.Color = _chosenColor;
                }
                else if (_srcColor != null)
                {
                    dlg.Color = _srcColor;
                }

                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    _chosenColor = dlg.Color;
                    chkInheritColor.Checked = false;
                    UpdateColorDisplay(_chosenColor);
                }
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("调起颜色选择面板失败: " + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ChkInheritColor_CheckedChanged(object sender, EventArgs e)
        {
            if (chkInheritColor.Checked)
            {
                if (_srcColor != null)
                {
                    _chosenColor = _srcColor;
                    UpdateColorDisplay(_srcColor);
                }
            }
        }

        private string ExtractBaseLayerName(string fullLayerName)
        {
            if (string.IsNullOrEmpty(fullLayerName)) return "";

            // 1. 优先提取括号内的中文，如 FF-Door【门】 -> 门
            int idx1 = fullLayerName.IndexOf('【');
            int idx2 = fullLayerName.IndexOf('】');
            if (idx1 >= 0 && idx2 > idx1)
            {
                return fullLayerName.Substring(idx1 + 1, idx2 - idx1 - 1).Trim();
            }

            idx1 = fullLayerName.IndexOf('[');
            idx2 = fullLayerName.IndexOf(']');
            if (idx1 >= 0 && idx2 > idx1)
            {
                return fullLayerName.Substring(idx1 + 1, idx2 - idx1 - 1).Trim();
            }

            idx1 = fullLayerName.IndexOf('（');
            idx2 = fullLayerName.IndexOf('）');
            if (idx1 >= 0 && idx2 > idx1)
            {
                return fullLayerName.Substring(idx1 + 1, idx2 - idx1 - 1).Trim();
            }

            // 2. 查找最后一个分隔符 - 或 _
            int lastSep = Math.Max(fullLayerName.LastIndexOf('-'), fullLayerName.LastIndexOf('_'));
            if (lastSep >= 0 && lastSep < fullLayerName.Length - 1)
            {
                return fullLayerName.Substring(lastSep + 1).Trim();
            }

            return fullLayerName;
        }

        public void RefreshLayerList()
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                List<string> layers = new List<string>();
                using (doc.LockDocument())
                {
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                        foreach (ObjectId id in lt)
                        {
                            LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                            layers.Add(ltr.Name);
                        }
                        tr.Commit();
                    }
                }

                layers.Sort();

                string oldSrc = cboSrc.SelectedItem as string;
                string oldTar = cboTar.SelectedItem as string;

                cboSrc.Items.Clear();
                cboTar.Items.Clear();

                foreach (string l in layers)
                {
                    cboSrc.Items.Add(l);
                    cboTar.Items.Add(l);
                }

                if (!string.IsNullOrEmpty(oldSrc) && cboSrc.Items.Contains(oldSrc)) cboSrc.SelectedItem = oldSrc;
                else if (cboSrc.Items.Count > 0) cboSrc.SelectedIndex = 0;

                if (!string.IsNullOrEmpty(oldTar) && cboTar.Items.Contains(oldTar)) cboTar.SelectedItem = oldTar;
                else if (cboTar.Items.Count > 1) cboTar.SelectedIndex = 1;
                else if (cboTar.Items.Count > 0) cboTar.SelectedIndex = 0;
            }
            catch { }
        }

        private void BtnPickSrc_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string picked = null;
            try
            {
                // 使用 StartUserInteraction 隐藏弹窗并彻底解冻 CAD 主窗口拾取消息
                using (EditorUserInteraction interaction = ed.StartUserInteraction(this))
                {
                    picked = PickLayerFromDrawing("\n>> 请在图面上点选【源图层】图元 (已支持穿透布局视口与嵌套块): ");
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[提示] 拾取异常: " + ex.Message);
            }

            this.Activate();
            if (!string.IsNullOrEmpty(picked))
            {
                if (!cboSrc.Items.Contains(picked)) cboSrc.Items.Add(picked);
                cboSrc.SelectedItem = picked;

                // 用户明确要求：拾取原图层以后需要默认模式B
                rdoPickExist.Checked = true;
                UpdateModeUI(false);
                UpdateTargetPreview();
            }
        }

        private void BtnPickTar_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string picked = null;
            try
            {
                // 使用 StartUserInteraction 隐藏弹窗并彻底解冻 CAD 主窗口拾取消息
                using (EditorUserInteraction interaction = ed.StartUserInteraction(this))
                {
                    picked = PickLayerFromDrawing("\n>> 请在图面上点选【目标图层】图元 (已支持穿透布局视口与嵌套块): ");
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[提示] 拾取异常: " + ex.Message);
            }

            this.Activate();
            if (!string.IsNullOrEmpty(picked))
            {
                rdoPickExist.Checked = true;
                if (!cboTar.Items.Contains(picked)) cboTar.Items.Add(picked);
                cboTar.SelectedItem = picked;
            }
        }

        private void BtnPickName_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string pickedName = null;
            try
            {
                using (EditorUserInteraction interaction = ed.StartUserInteraction(this))
                {
                    PromptNestedEntityOptions opt = new PromptNestedEntityOptions("\n>> 请在图面上点选包含名称的文字或图元 (支持穿透视口): ");
                    PromptNestedEntityResult res = ed.GetNestedEntity(opt);
                    if (res.Status == PromptStatus.OK)
                    {
                        using (doc.LockDocument())
                        {
                            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                            {
                                DBObject obj = tr.GetObject(res.ObjectId, OpenMode.ForRead);
                                Autodesk.AutoCAD.DatabaseServices.Viewport vp = obj as Autodesk.AutoCAD.DatabaseServices.Viewport;
                                if (vp != null && vp.Number > 1)
                                {
                                    string lyr = PickEntityInsideViewport(doc, tr, vp, res.PickedPoint);
                                    if (!string.IsNullOrEmpty(lyr)) pickedName = ExtractBaseLayerName(lyr);
                                }
                                else
                                {
                                    DBText dbText = obj as DBText;
                                    if (dbText != null)
                                    {
                                        pickedName = dbText.TextString.Trim();
                                    }
                                    else
                                    {
                                        MText mText = obj as MText;
                                        if (mText != null)
                                        {
                                            pickedName = mText.Text.Trim();
                                        }
                                        else
                                        {
                                            AttributeReference attRef = obj as AttributeReference;
                                            if (attRef != null)
                                            {
                                                pickedName = attRef.TextString.Trim();
                                            }
                                            else
                                            {
                                                Entity ent = obj as Entity;
                                                if (ent != null)
                                                {
                                                    pickedName = ExtractBaseLayerName(ent.Layer);
                                                }
                                            }
                                        }
                                    }
                                }
                                tr.Commit();
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[提示] 拾取异常: " + ex.Message);
            }

            this.Activate();
            if (!string.IsNullOrEmpty(pickedName))
            {
                txtBaseName.Text = pickedName;
            }
            UpdateTargetPreview();
        }

        private string PickLayerFromDrawing(string prompt)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return null;

            Editor ed = doc.Editor;
            Database db = doc.Database;
            PromptNestedEntityOptions opt = new PromptNestedEntityOptions(prompt);
            opt.AllowNone = false;
            PromptNestedEntityResult res = ed.GetNestedEntity(opt);
            if (res.Status != PromptStatus.OK) return null;

            string layerName = null;
            using (doc.LockDocument())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Entity ent = tr.GetObject(res.ObjectId, OpenMode.ForRead) as Entity;
                    if (ent != null)
                    {
                        // 1. 判断是否在布局空间点中了视口 (用户在图纸空间点击了视口内的模型图元)
                        Autodesk.AutoCAD.DatabaseServices.Viewport vp = ent as Autodesk.AutoCAD.DatabaseServices.Viewport;
                        if (vp != null && vp.Number > 1)
                        {
                            // 穿透布局视口深入模型空间精准溯源
                            layerName = PickEntityInsideViewport(doc, tr, vp, res.PickedPoint);
                        }
                        else
                        {
                            layerName = ent.Layer;
                            // 块内0层图元自动溯源至外层母块图层
                            if (string.Equals(layerName, "0", StringComparison.OrdinalIgnoreCase))
                            {
                                ObjectId[] containers = res.GetContainers();
                                if (containers != null && containers.Length > 0)
                                {
                                    Entity parentEnt = tr.GetObject(containers[0], OpenMode.ForRead) as Entity;
                                    if (parentEnt != null && !string.IsNullOrEmpty(parentEnt.Layer))
                                    {
                                        layerName = parentEnt.Layer;
                                    }
                                }
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            return layerName;
        }

        private string PickEntityInsideViewport(Document doc, Transaction tr, Autodesk.AutoCAD.DatabaseServices.Viewport vp, Point3d psPt)
        {
            Editor ed = doc.Editor;
            string layer = null;
            short oldCvport = 1;
            try
            {
                object cvObj = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CVPORT");
                if (cvObj != null) oldCvport = Convert.ToInt16(cvObj);
            }
            catch { }

            try
            {
                // 1. 先尝试将图纸空间点击点坐标逆向投影到视口模型空间坐标系 (零切换、零黑屏、零命令行杂音)
                try
                {
                    Matrix3d msToPs = vp.CompoundObjectTransform;
                    Point3d msPt = psPt.TransformBy(msToPs.Inverse());

                    double boxSize = vp.ViewHeight * 0.01;
                    Point3d p1 = new Point3d(msPt.X - boxSize, msPt.Y - boxSize, msPt.Z);
                    Point3d p2 = new Point3d(msPt.X + boxSize, msPt.Y + boxSize, msPt.Z);

                    PromptSelectionResult selRes = ed.SelectCrossingWindow(p1, p2);
                    if (selRes.Status == PromptStatus.OK && selRes.Value != null && selRes.Value.Count > 0)
                    {
                        ObjectId pickedId = selRes.Value[0].ObjectId;
                        Entity modelEnt = tr.GetObject(pickedId, OpenMode.ForRead) as Entity;
                        if (modelEnt != null && !string.IsNullOrEmpty(modelEnt.Layer) && modelEnt.Layer != "0")
                        {
                            return modelEnt.Layer;
                        }
                    }
                }
                catch { }

                // 2. 仅在逆投影未直接命中时，才短暂穿透进入视口
                Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("CVPORT", vp.Number);

                // 3. 若坐标几何逆投影未直接命中（如点击了图块非线框缝隙），直接在已激活视口内精准二次拾取
                if (string.IsNullOrEmpty(layer) || layer == "0")
                {
                    PromptNestedEntityOptions nestOpt = new PromptNestedEntityOptions("\n>> [已自动穿透进入视口]，请直接点选视口内目标图元: ");
                    PromptNestedEntityResult nestRes = ed.GetNestedEntity(nestOpt);
                    if (nestRes.Status == PromptStatus.OK)
                    {
                        Entity nestEnt = tr.GetObject(nestRes.ObjectId, OpenMode.ForRead) as Entity;
                        if (nestEnt != null)
                        {
                            layer = nestEnt.Layer;
                            if (string.Equals(layer, "0", StringComparison.OrdinalIgnoreCase))
                            {
                                ObjectId[] conts = nestRes.GetContainers();
                                if (conts != null && conts.Length > 0)
                                {
                                    Entity pEnt = tr.GetObject(conts[0], OpenMode.ForRead) as Entity;
                                    if (pEnt != null && !string.IsNullOrEmpty(pEnt.Layer))
                                    {
                                        layer = pEnt.Layer;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[提示] 视口穿透异常: " + ex.Message);
            }
            finally
            {
                // 4. 无论成功与否，立即恢复回图纸空间！对用户完全透明无感！
                try
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("CVPORT", oldCvport);
                }
                catch { }
            }
            return layer;
        }

        private void BtnMerge_Click(object sender, EventArgs e)
        {
            string src = cboSrc.SelectedItem as string;
            string tar = "";

            if (rdoPrefix.Checked)
            {
                tar = txtPrefix.Text.Trim() + txtBaseName.Text.Trim();
                if (string.IsNullOrEmpty(txtBaseName.Text.Trim()))
                {
                    MessageBox.Show("请指定有效的目标图层名称！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                SaveLastPrefix(txtPrefix.Text.Trim());
            }
            else
            {
                tar = cboTar.SelectedItem as string;
            }

            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(tar))
            {
                MessageBox.Show("请先选择源图层和目标图层！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (string.Equals(src, tar, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("源图层与目标图层不能相同！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 1. 若在模式 A，自动在底层安全建层并继承属性 (颜色 + 线型 + 线宽 + 打印状态)
            string chosenLt = cboLinetype.SelectedItem as string ?? "Continuous";
            if (rdoPrefix.Checked)
            {
                EnsureTargetLayer(src, tar, _chosenColor, chkInheritColor.Checked, chosenLt, chkInheritLinetype.Checked);
            }
            else
            {
                string chosenLtB = cboLinetypeB.SelectedItem as string ?? "Continuous";
                EnsureTargetLayer(src, tar, _chosenColorB, chkInheritColorB.Checked, chosenLtB, chkInheritLinetypeB.Checked);
            }

            // 2. 执行极速原生 .NET 数据库合并 (0.01秒完成，绝不黑屏，绝不卡死，绝无弹窗干扰)
            this.Hide();
            try
            {
                int entCount = 0;
                int vpCount = 0;
                bool ok = FastLayerMerge(src, tar, chkByLayer.Checked, chkVP.Checked, out entCount, out vpCount);
                if (ok)
                {
                    Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                    if (doc != null)
                    {
                        doc.Editor.WriteMessage(string.Format("\n★ [XY工具箱] 图层合并成功: [{0}] -> [{1}] (处理图元: {2}, 视口同步: {3} | 已自动叠加记录到本次工作流)\n", 
                            src, tar, entCount, vpCount));
                    }
                }
                else
                {
                    // Fallback to LISP if needed
                    string bylayerFlag = chkByLayer.Checked ? "T" : "nil";
                    string vpFlag = chkVP.Checked ? "T" : "nil";
                    string lispCmd = string.Format("(execute_layer_merge \"{0}\" \"{1}\" {2} {3}) ", 
                        src.Replace("\"", "\\\""), 
                        tar.Replace("\"", "\\\""), 
                        bylayerFlag, 
                        vpFlag);
                    SendCadCommand(lispCmd);
                }
            }
            finally
            {
                this.Close();
            }
        }

        public static bool FastLayerMerge(string srcName, string tarName, bool forceByLayer, bool inheritVp, out int entCount, out int vpCount)
        {
            entCount = 0;
            vpCount = 0;
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                Database db = doc.Database;
                Editor ed = doc.Editor;

                using (doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                        if (!lt.Has(srcName) || !lt.Has(tarName)) return false;

                        ObjectId srcId = lt[srcName];
                        ObjectId tarId = lt[tarName];

                        // 1. 若当前层为源层，切换至目标层
                        if (db.Clayer == srcId)
                        {
                            db.Clayer = tarId;
                        }

                        // 2. 毫秒级视口属性全量同步 (冻结/解冻 + 视口颜色/线型/线宽字典覆盖，绝不切换空间，绝不触发全图重绘)
                        if (inheritVp)
                        {
                            // A. 同步各布局视口的冻结与解冻状态 (穿透所有图纸空间浮动视口)
                            BlockTable btLayouts = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                            foreach (ObjectId btrId in btLayouts)
                            {
                                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                                if (btr.IsLayout)
                                {
                                    Layout layout = (Layout)tr.GetObject(btr.LayoutId, OpenMode.ForRead);
                                    ObjectIdCollection vpIds = layout.GetViewports();
                                    // 索引 0 为图纸纸张自身总视口，索引 1 起为图纸浮动工作视口
                                    for (int vpIdx = 1; vpIdx < vpIds.Count; vpIdx++)
                                    {
                                        ObjectId vpId = vpIds[vpIdx];
                                        Autodesk.AutoCAD.DatabaseServices.Viewport vp = tr.GetObject(vpId, OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Viewport;
                                        if (vp == null) continue;

                                        // 深度检测源图层是否在视口中被冻结 (支持 API 判断与扩展数据 XData 双重检测)
                                        bool isSrcFrozen = vp.IsLayerFrozenInViewport(srcId);
                                        if (!isSrcFrozen && vp.XData != null)
                                        {
                                            try
                                            {
                                                ResultBuffer xd = vp.GetXDataForApplication("ACAD");
                                                if (xd != null)
                                                {
                                                    foreach (TypedValue tv in xd)
                                                    {
                                                        if (tv.TypeCode == 1003 && string.Equals(Convert.ToString(tv.Value), srcName, StringComparison.OrdinalIgnoreCase))
                                                        {
                                                            isSrcFrozen = true;
                                                            break;
                                                        }
                                                    }
                                                }
                                            }
                                            catch { }
                                        }

                                        bool isTarFrozen = vp.IsLayerFrozenInViewport(tarId);
                                        if (isSrcFrozen && !isTarFrozen)
                                        {
                                            vp.UpgradeOpen();
                                            ObjectIdCollection freezeColl = new ObjectIdCollection(new ObjectId[] { tarId });
                                            vp.FreezeLayersInViewport(freezeColl.GetEnumerator());
                                            vpCount++;
                                        }
                                        else if (!isSrcFrozen && isTarFrozen)
                                        {
                                            vp.UpgradeOpen();
                                            ObjectIdCollection thawColl = new ObjectIdCollection(new ObjectId[] { tarId });
                                            vp.ThawLayersInViewport(thawColl.GetEnumerator());
                                            vpCount++;
                                        }
                                    }
                                }
                            }

                            // B. 深度同步视口覆盖字典 (ADSK_XREC_LAYER_COLOR_OVR 等视口颜色/线型/线宽覆盖)
                            try
                            {
                                LayerTableRecord srcLtrRec = (LayerTableRecord)tr.GetObject(srcId, OpenMode.ForRead);
                                if (srcLtrRec.ExtensionDictionary != ObjectId.Null)
                                {
                                    DBDictionary srcDict = (DBDictionary)tr.GetObject(srcLtrRec.ExtensionDictionary, OpenMode.ForRead);
                                    LayerTableRecord tarLtrRec = (LayerTableRecord)tr.GetObject(tarId, OpenMode.ForWrite);
                                    if (tarLtrRec.ExtensionDictionary == ObjectId.Null)
                                    {
                                        tarLtrRec.CreateExtensionDictionary();
                                    }
                                    DBDictionary tarDict = (DBDictionary)tr.GetObject(tarLtrRec.ExtensionDictionary, OpenMode.ForWrite);

                                    string[] ovrKeys = new string[] {
                                        "ADSK_XREC_LAYER_COLOR_OVR",
                                        "ADSK_XREC_LAYER_LINETYPE_OVR",
                                        "ADSK_XREC_LAYER_LINEWT_OVR",
                                        "ADSK_XREC_LAYER_ALPHA_OVR",
                                        "ADSK_XREC_LAYER_PLOTSTYLE_OVR"
                                    };

                                    foreach (string key in ovrKeys)
                                    {
                                        if (srcDict.Contains(key))
                                        {
                                            ObjectId objId = srcDict.GetAt(key);
                                            DBObject srcObj = tr.GetObject(objId, OpenMode.ForRead);
                                            if (srcObj is Xrecord)
                                            {
                                                Xrecord srcXrec = (Xrecord)srcObj;
                                                Xrecord newXrec = new Xrecord();
                                                newXrec.Data = srcXrec.Data;
                                                if (tarDict.Contains(key))
                                                {
                                                    tarDict.Remove(key);
                                                }
                                                tarDict.SetAt(key, newXrec);
                                                tr.AddNewlyCreatedDBObject(newXrec, true);
                                                vpCount++;
                                            }
                                            else if (srcObj is DBDictionary)
                                            {
                                                DBDictionary srcSubDict = (DBDictionary)srcObj;
                                                DBDictionary tarSubDict;
                                                if (tarDict.Contains(key))
                                                {
                                                    tarSubDict = (DBDictionary)tr.GetObject(tarDict.GetAt(key), OpenMode.ForWrite);
                                                }
                                                else
                                                {
                                                    tarSubDict = new DBDictionary();
                                                    tarDict.SetAt(key, tarSubDict);
                                                    tr.AddNewlyCreatedDBObject(tarSubDict, true);
                                                }
                                                foreach (DBDictionaryEntry entry in srcSubDict)
                                                {
                                                    DBObject subObj = tr.GetObject(entry.Value, OpenMode.ForRead);
                                                    if (subObj is Xrecord)
                                                    {
                                                        Xrecord subXrec = (Xrecord)subObj;
                                                        Xrecord newSubXrec = new Xrecord();
                                                        newSubXrec.Data = subXrec.Data;
                                                        if (tarSubDict.Contains(entry.Key))
                                                        {
                                                            tarSubDict.Remove(entry.Key);
                                                        }
                                                        tarSubDict.SetAt(entry.Key, newSubXrec);
                                                        tr.AddNewlyCreatedDBObject(newSubXrec, true);
                                                        vpCount++;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }

                        // 3. 极速穿透处理所有图元 (支持穿透图块内部图元与块属性，净化图元)
                        HashSet<ObjectId> blocksToPurge = new HashSet<ObjectId>();
                        BlockTable btAll = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);

                        foreach (ObjectId btrId in btAll)
                        {
                            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                            if (btr.IsFromExternalReference) continue;

                            foreach (ObjectId entId in btr)
                            {
                                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                if (ent != null && ent.LayerId == srcId)
                                {
                                    ent.UpgradeOpen();
                                    ent.LayerId = tarId;
                                    if (forceByLayer)
                                    {
                                        ent.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByLayer, 256);
                                        ent.LinetypeId = db.ByLayerLinetype;
                                        ent.LineWeight = LineWeight.ByLayer;
                                    }
                                    ent.RecordGraphicsModified(true);
                                    entCount++;

                                    // 若图元是图块引用，穿透净化其块属性并记录块定义以便内部穿透
                                    BlockReference br = ent as BlockReference;
                                    if (br != null && forceByLayer)
                                    {
                                        blocksToPurge.Add(br.BlockTableRecord);
                                        foreach (ObjectId attId in br.AttributeCollection)
                                        {
                                            AttributeReference att = tr.GetObject(attId, OpenMode.ForWrite) as AttributeReference;
                                            if (att != null)
                                            {
                                                att.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByLayer, 256);
                                                att.LinetypeId = db.ByLayerLinetype;
                                                att.LineWeight = LineWeight.ByLayer;
                                                att.RecordGraphicsModified(true);
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        // 若勾选强制 ByLayer，穿透净化源图层中所有被引用的图块内部子图元
                        if (forceByLayer && blocksToPurge.Count > 0)
                        {
                            foreach (ObjectId blkDefId in blocksToPurge)
                            {
                                try
                                {
                                    BlockTableRecord blkDef = (BlockTableRecord)tr.GetObject(blkDefId, OpenMode.ForRead);
                                    if (blkDef.IsFromExternalReference) continue;
                                    foreach (ObjectId subEntId in blkDef)
                                    {
                                        Entity subEnt = tr.GetObject(subEntId, OpenMode.ForRead) as Entity;
                                        if (subEnt != null)
                                        {
                                            subEnt.UpgradeOpen();
                                            subEnt.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByLayer, 256);
                                            subEnt.LinetypeId = db.ByLayerLinetype;
                                            subEnt.LineWeight = LineWeight.ByLayer;
                                            subEnt.RecordGraphicsModified(true);
                                        }
                                    }
                                }
                                catch { }
                            }
                        }

                        // 4. 安全彻底删除源图层
                        LayerTableRecord srcLtr = (LayerTableRecord)tr.GetObject(srcId, OpenMode.ForWrite);
                        srcLtr.Erase(true);

                        tr.Commit();
                    }
                }

                // 自动接入本次 CAD 任务工作流与规则沉淀流 (HB1 / HB2 实时无感记忆)
                try
                {
                    LayerMappingWorkbench.Services.LayerAlignmentEngine.RecordSessionRule(db, srcName, tarName, forceByLayer);
                }
                catch { }

                // 5. 彻底移除全图 Regen (绝无“正在生成布局/模型”及全屏黑屏)，采用轻量平滑的 UpdateScreen 瞬间就绪
                try
                {
                    doc.Editor.UpdateScreen();
                }
                catch { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool EnsureTargetLayer(string srcName, string tarName, Autodesk.AutoCAD.Colors.Color targetColor, bool inheritColor, string targetLinetype, bool inheritLinetype)
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                Database db = doc.Database;

                using (doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                        LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

                        LayerTableRecord srcLtr = null;
                        if (lt.Has(srcName))
                        {
                            srcLtr = (LayerTableRecord)tr.GetObject(lt[srcName], OpenMode.ForRead);
                        }

                        ObjectId chosenLtId = db.ContinuousLinetype;
                        if (!inheritLinetype && !string.IsNullOrEmpty(targetLinetype) && ltt.Has(targetLinetype))
                        {
                            chosenLtId = ltt[targetLinetype];
                        }
                        else if (srcLtr != null)
                        {
                            chosenLtId = srcLtr.LinetypeObjectId;
                        }

                        if (!lt.Has(tarName))
                        {
                            lt.UpgradeOpen();
                            LayerTableRecord tarLtr = new LayerTableRecord();
                            tarLtr.Name = tarName;

                            // 1. 深度继承源图层属性
                            if (srcLtr != null)
                            {
                                tarLtr.LinetypeObjectId = chosenLtId;
                                tarLtr.LineWeight = srcLtr.LineWeight;
                                tarLtr.IsPlottable = srcLtr.IsPlottable;
                                tarLtr.Description = srcLtr.Description;
                                try { tarLtr.ViewportVisibilityDefault = srcLtr.ViewportVisibilityDefault; } catch { }

                                if (inheritColor || targetColor == null)
                                {
                                    tarLtr.Color = srcLtr.Color;
                                }
                                else
                                {
                                    tarLtr.Color = targetColor;
                                }
                            }
                            else
                            {
                                if (targetColor != null) tarLtr.Color = targetColor;
                                tarLtr.LinetypeObjectId = chosenLtId;
                            }

                            lt.Add(tarLtr);
                            tr.AddNewlyCreatedDBObject(tarLtr, true);
                        }
                        else
                        {
                            // 目标层已存在，更新颜色与线型 (支持模式 A / 模式 B 继承源图层或自定义)
                            LayerTableRecord tarLtr = (LayerTableRecord)tr.GetObject(lt[tarName], OpenMode.ForWrite);
                            if (inheritColor && srcLtr != null)
                            {
                                tarLtr.Color = srcLtr.Color;
                            }
                            else if (targetColor != null)
                            {
                                tarLtr.Color = targetColor;
                            }

                            if (inheritLinetype && srcLtr != null)
                            {
                                tarLtr.LinetypeObjectId = srcLtr.LinetypeObjectId;
                            }
                            else if (chosenLtId != ObjectId.Null)
                            {
                                tarLtr.LinetypeObjectId = chosenLtId;
                            }
                        }
                        tr.Commit();
                    }
                }
                return true;
            }
            catch { return false; }
        }

        private string LoadLastPrefix()
        {
            try
            {
                string appDir = System.IO.Path.GetDirectoryName(typeof(Commands).Assembly.Location);
                string iniPath = System.IO.Path.Combine(appDir, "cmd_config.ini");
                if (System.IO.File.Exists(iniPath))
                {
                    string[] lines = System.IO.File.ReadAllLines(iniPath, System.Text.Encoding.GetEncoding("GBK"));
                    foreach (string line in lines)
                    {
                        if (line.Trim().StartsWith("LastPrefix=", StringComparison.OrdinalIgnoreCase))
                        {
                            string p = line.Substring(line.IndexOf('=') + 1).Trim();
                            if (!string.IsNullOrEmpty(p)) return p;
                        }
                    }
                }
            }
            catch { }
            return "UDG-";
        }

        private void SaveLastPrefix(string prefix)
        {
            try
            {
                string appDir = System.IO.Path.GetDirectoryName(typeof(Commands).Assembly.Location);
                string iniPath = System.IO.Path.Combine(appDir, "cmd_config.ini");
                List<string> lines = new List<string>();
                if (System.IO.File.Exists(iniPath))
                {
                    lines.AddRange(System.IO.File.ReadAllLines(iniPath, System.Text.Encoding.GetEncoding("GBK")));
                }

                bool found = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Trim().StartsWith("LastPrefix=", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = "LastPrefix=" + prefix;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    lines.Add("LastPrefix=" + prefix);
                }
                System.IO.File.WriteAllLines(iniPath, lines, System.Text.Encoding.GetEncoding("GBK"));
            }
            catch { }
        }

        private void SendCadCommand(string cmd)
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    doc.SendStringToExecute(cmd, true, false, false);
                }
            }
            catch { }
        }
    }

    public class ToolboxControl : UserControl
    {
        private Panel pnlBody;
        private ToolTip toolTipHelp;

        private class CategorySection
        {
            public Panel HeaderPanel;
            public Panel ContentPanel;
            public Label ArrowLabel;
            public bool IsExpanded;
            public int ContentHeight;
            public int ItemCount;
            public string Title;
        }

        private List<CategorySection> _sections = new List<CategorySection>();
        private List<string> _measuredTexts = new List<string>();
        private int _scrollY = 0;
        private int _totalContentHeight = 0;
        private WheelScrollFilter _wheelFilter = null;

        private class WheelScrollFilter : IMessageFilter
        {
            private readonly ToolboxControl _owner;
            private const int WM_MOUSEWHEEL = 0x020A;

            public WheelScrollFilter(ToolboxControl owner)
            {
                _owner = owner;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL || _owner == null || _owner.IsDisposed || !_owner.IsHandleCreated || !_owner.Visible)
                    return false;

                Panel body = _owner.pnlBody;
                if (body == null || body.IsDisposed || !body.Visible) return false;

                Point pt = body.PointToClient(Control.MousePosition);
                if (!body.ClientRectangle.Contains(pt)) return false;

                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                if (delta != 0)
                {
                    _owner.ScrollByPixels(-Math.Sign(delta) * 44);
                    return true;
                }
                return false;
            }
        }

        public void RefreshLayerList() { }

        public ToolboxControl()
        {
            InitializeComponent();
        }

        public int GetOptimalPaletteWidth()
        {
            int maxTextW = 92;
            try
            {
                using (Font textFont = new Font("Microsoft YaHei", 9F, FontStyle.Regular))
                {
                    foreach (string s in _measuredTexts)
                    {
                        Size sz = TextRenderer.MeasureText(s, textFont, new Size(600, 32), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                        if (sz.Width > maxTextW) maxTextW = sz.Width;
                    }
                    foreach (CategorySection sec in _sections)
                    {
                        if (!string.IsNullOrEmpty(sec.Title))
                        {
                            Size hsz = TextRenderer.MeasureText(sec.Title, textFont, new Size(600, 32), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                            int need = hsz.Width + 24;
                            if (need > maxTextW) maxTextW = need;
                        }
                    }
                }
            }
            catch { }

            // 左侧图标区 24px + 右侧紧凑边距 6px + AutoCAD PaletteSet 停靠边框 ~8px
            int ideal = maxTextW + 38;
            if (ideal < 132) ideal = 132;
            if (ideal > 210) ideal = 210;
            return ideal;
        }

        private void ScrollByPixels(int deltaY)
        {
            int maxScroll = Math.Max(0, _totalContentHeight - pnlBody.ClientSize.Height);
            int next = Math.Max(0, Math.Min(_scrollY + deltaY, maxScroll));
            if (next != _scrollY)
            {
                _scrollY = next;
                RelayoutSections();
                pnlBody.Invalidate();
            }
        }

        private void InitializeComponent()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | 
                          ControlStyles.UserPaint | 
                          ControlStyles.OptimizedDoubleBuffer | 
                          ControlStyles.ResizeRedraw, true);
            this.DoubleBuffered = true;

            this.Dock = DockStyle.Fill;
            this.BackColor = Color.FromArgb(28, 32, 40);
            this.Font = new Font("SimSun", 9F, FontStyle.Regular, GraphicsUnit.Point);

            toolTipHelp = new ToolTip();
            toolTipHelp.AutoPopDelay = 8000;
            toolTipHelp.InitialDelay = 350;
            toolTipHelp.ReshowDelay = 150;
            toolTipHelp.ShowAlways = true;

            // 纯净紧凑模式：移除内部多余 Header 与 ─/✕ 按钮，对齐海龙与天正纯粹直通布局

            // 2. 中间卡片手风琴容器 (禁用系统白色滚动条，对齐海龙/天正无白边炭黑直通布局，支持鼠标滚轮滑动)
            pnlBody = new Panel();
            pnlBody.Dock = DockStyle.Fill;
            pnlBody.AutoScroll = false;
            pnlBody.BackColor = Color.FromArgb(33, 37, 44);
            this.Controls.Add(pnlBody);
            pnlBody.BringToFront();

            pnlBody.Resize += (s, e) => RelayoutSections();
            pnlBody.Paint += (s, e) => {
                int clientH = pnlBody.ClientSize.Height;
                int maxScroll = _totalContentHeight - clientH;
                if (maxScroll > 4 && clientH > 20)
                {
                    // 仅在内容超出可视高时绘制极细暗色调位置提示条(2px)，绝不出现刺眼系统白边
                    int thumbH = Math.Max(24, (int)((double)clientH * clientH / _totalContentHeight));
                    int trackRange = clientH - thumbH - 4;
                    int thumbY = 2 + (int)(trackRange * ((double)_scrollY / maxScroll));
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(72, 82, 98)))
                    {
                        e.Graphics.FillRectangle(br, pnlBody.ClientSize.Width - 2, thumbY, 2, thumbH);
                    }
                }
            };

            BuildHailongFunctionalSections();
        }

        private static string ResolveHotkey(Dictionary<string, string> custom, string key, string fallback)
        {
            string val;
            if (custom != null && custom.TryGetValue(key, out val) && !string.IsNullOrEmpty(val))
            {
                return val;
            }
            return fallback;
        }

        public void RefreshSectionsKeepState()
        {
            Dictionary<string, bool> expMap = new Dictionary<string, bool>();
            foreach (CategorySection sec in _sections)
            {
                expMap[sec.Title] = sec.IsExpanded;
            }
            BuildHailongFunctionalSections(expMap);
        }

        private void BuildHailongFunctionalSections()
        {
            BuildHailongFunctionalSections(null);
        }

        private void BuildHailongFunctionalSections(Dictionary<string, bool> expMap)
        {
            pnlBody.Controls.Clear();
            _sections.Clear();
            _measuredTexts.Clear();
            Dictionary<string, string> hk = Commands.LoadShortcutIniFirstAliases();

            bool exp1 = (expMap != null && expMap.ContainsKey("图层工具")) ? expMap["图层工具"] : true;
            bool exp2 = (expMap != null && expMap.ContainsKey("图块与文字")) ? expMap["图块与文字"] : true;
            bool expLine = (expMap != null && expMap.ContainsKey("线条工具")) ? expMap["线条工具"] : true;
            bool exp3 = (expMap != null && expMap.ContainsKey("辅助工具")) ? expMap["辅助工具"] : false;
            bool exp4 = (expMap != null && expMap.ContainsKey("系统设置")) ? expMap["系统设置"] : true;

            // 分类 1: 图层工具 (默认展开，单行高密度排布)
            CategorySection sec1 = CreateCategorySection("图层工具", 10, exp1);
            AddItemRowToSection(sec1, "🎨", "图层合并", ResolveHotkey(hk, "CMD_MERGE", "XHB"), 
                "图层合并 (XHB)\n弹出独立可视化面板：前缀规范/层名修改/颜色线型/属性继承", 
                () => Commands.ShowLayerMergeDialog());
            AddItemRowToSection(sec1, "⚡", "极速合层", ResolveHotkey(hk, "CMD_MERGE_QUICK", "XJH"), 
                "极速合层 (XJH)\n免弹窗图面直选：连续点选源图元与目标图元，秒级彻底合并", 
                () => SendCadCommand("_.XJH "));
            AddItemRowToSection(sec1, "🧹", "清理空层", ResolveHotkey(hk, "CMD_LAYER_PURGE", "XQTC"), 
                "清理空层 (XQTC)\n0.05秒极速物理安全移除全部未使用空图层 (绝对保护0层/Defpoints/当前层)", 
                () => SendCadCommand("_.XQTC "));
            AddItemRowToSection(sec1, "❄️", "穿透冻结", ResolveHotkey(hk, "CMD_FREEZE_DEEP", "XDJ"), 
                "穿透冻结 (XDJ)\n穿透嵌套块深度拾取子图元，视口/模型即时冻结图层 [连续点选时敲U撤销] (别名: XDK, XDF)", 
                () => SendCadCommand("_.XDJ "));
            AddItemRowToSection(sec1, "☀️", "逐步解冻", ResolveHotkey(hk, "CMD_FREEZE_THAW", "XJD"), 
                "逐步解冻 (XJD)\n单步逐级恢复历史冻结图层，连续回车逐步倒退，不干扰绘图 (全解命令: XHF)", 
                () => SendCadCommand("_.XJD "));
            AddItemRowToSection(sec1, "🔬", "图层对比", ResolveHotkey(hk, "CMD_LAYER_COMPARE", "LYC"), 
                "图层对比 (LYC / LYCOMPARE)\n加载引用图纸，自动比对图层/线型/颜色，智能评分并一键合并", 
                () => Commands.ShowLayerCompareDialog());
            AddItemRowToSection(sec1, "📐", "智能对位", ResolveHotkey(hk, "CMD_LAYER_WORKBENCH", "XDB"), 
                "智能对位工作台 (XDB / LMW_WORKBENCH)\n双栏施工图图层智能对标看板：语义加权对齐、持久化CSV映射与块深度穿透合并", 
                () => Commands.ShowLayerMappingWorkbenchCommand());
            AddItemRowToSection(sec1, "👁️", "视口图层", ResolveHotkey(hk, "CMD_VP_OVERRIDE", "XST"), 
                "视口图层 (XST / XY_VPOVERRIDE)\n悬浮弹窗穿透拾取图层，快速修改当前视口的颜色与线型覆盖", 
                () => ViewportLayerForm.ShowFloatingPalette());
            AddItemRowToSection(sec1, "🪟", "视口移植", ResolveHotkey(hk, "CMD_VP_CLONE", "XSYZ"), 
                "视口无损移植 (XSYZ / LMW_VPCLONE)\n跨外部DWG视口抽取引擎：无损克隆非矩形剪裁边界、DCS几何与视口覆盖", 
                () => Commands.ShowViewportCloneCommand());
            RegisterSection(sec1);

            // 分类 2: 图块与文字工具 (默认展开，方便直观查看)
            CategorySection sec2 = CreateCategorySection("图块与文字", 10, exp2);
            AddItemRowToSection(sec2, "🎯", "文字筛选", "XTX", 
                "智能文字选择 (XTX / XSW)\n吸管点选参考文字，按字高容差/字体样式/颜色随层极速筛选选中并置入夹点", 
                () => SendCadCommand("_.XTX "));
            AddItemRowToSection(sec2, "🎛️", "文字看板", "XTXD", 
                "一体化文字过滤与换字体看板 (XTXD / XGZ / HZT)\n支持直接改图面已选文字，或按条件筛选：一键换字体(宋体/仿宋/SHX等)、改字高、改文字方向(角度/横竖排)、改颜色图层", 
                () => SendCadCommand("_.XTXD "));
            AddItemRowToSection(sec2, "🅰️", "字体修复", "XZT", 
                "字体修复工作台 (XZT / FONTFIX)\n自动体检当前图纸缺失字体，智能匹配替换最兼容字体，彻底消除 ????? 乱码并可固化至 acad.fmp", 
                () => OpenFontFixWorkbench());
            AddItemRowToSection(sec2, "✂️", "穿透删除", ResolveHotkey(hk, "CMD_BLOCK_ERASE", "KSC"), 
                "穿透删除 (KSC)\n免炸开直接点选或框选穿透删除块内图元，按 M 键自由切换【同名块全部联动】或【仅改当前(独占)】模式 (别名: XSC, BDE)", 
                () => SendCadCommand("KSC "));
            AddItemRowToSection(sec2, "📑", "穿透复制", ResolveHotkey(hk, "CMD_BLOCK_COPY", "KFZ"), 
                "穿透复制 (KFZ)\n穿透大块/Xref框选原位复制物体：右拉蓝框全包/左拉绿框交叉，遇到块中块自动保留为完整子块不炸碎 (别名: XKF, XKC, NCOPYBOX)", 
                () => SendCadCommand("_.KFZ "));
            AddItemRowToSection(sec2, "🎨", "改块内线", ResolveHotkey(hk, "CMD_BLOCK_STYLE", "KYS"), 
                "块内改色与线型 (KYS / XKS / KYX)\n免炸开穿透单点或拉框修改块内线条颜色、线型与线型比例：支持联动同名块/独占克隆当前块(M)、吸管格式刷(S)、保护文字标注及步进撤销(U)", 
                () => SendCadCommand("_.KYS "));
            AddItemRowToSection(sec2, "🧭", "块字转正", ResolveHotkey(hk, "CMD_UPRIGHT_PANEL", "XZZ"), 
                "图块与文字转正纠偏悬浮面板 (XZZ | 命令行直达: XKZZ / XKZ)\n集成了【翻正反字(XFZ)】【成组协同转正】【单字原地转正】【仅防倒置】【整块标签回正】，支持自定义目标角度与旋转/镜像实时自动修正", 
                () => SendCadCommand("_.XZZ "));
            AddItemRowToSection(sec2, "✏️", "框选拖拽", ResolveHotkey(hk, "CMD_BLOCK_STRETCH", "XKB"), 
                "原位编块 (XKB / XLS)\n免在位编辑/免炸开，直接外部框选块内线条静默S拉伸或M平移，像没成块一样无感修改", 
                () => SendCadCommand("_.XSTRETCH "));
            AddItemRowToSection(sec2, "🚪", "改属性字", ResolveHotkey(hk, "CMD_MOVE_TEXT", "XSY"), 
                "门窗编号精修 (XSY / MW / MY / XGA)\n专为天正门窗导出块($DorLib等)与图块属性打造：一键合并分段编号、改字体(宋体/仿宋/SHX)/字高/图层颜色、实时拖拽平移(自动保持镜像与旋转门块严格对称)", 
                () => SendCadCommand("_.XSY "));
            AddItemRowToSection(sec2, "🧹", "图块归零", ResolveHotkey(hk, "CMD_BLOCK_ZERO", "XGL"), 
                "图块归零 (XGL)\n穿透嵌套块，彻底清洗全图所有图块内部图元至0层，颜色线型归ByLayer", 
                () => SendCadCommand("XGL "));
            AddItemRowToSection(sec2, "🛠️", "参照编辑", ResolveHotkey(hk, "CMD_XREF_QUICKEDIT", "XGW"),
                "外参快改 (XGW / XZK / XTB)\n把外部参照直接解开当普通图改，支持修剪拉伸删除，改完自动存回原文件并还原参照（含塞进底图 XTR / 点删底图 XWS）",
                () => Commands.ShowXrefQuickEditCommand());
            RegisterSection(sec2);

            // 分类: 线条工具 (默认展开)
            CategorySection secLine = CreateCategorySection("线条工具", 2, expLine);
            AddItemRowToSection(secLine, "📏", "虚线比例", "XXBL",
                "虚线比例智能调节 (XXBL / XY_LINETYPE_SCALE)\n支持拾取样板线实时微调后全图/框选同步（跨线型按视觉疏密折算），以及当前图纸虚线清单一键适配或单独调整",
                () => SendCadCommand("_.XXBL "));
            AddItemRowToSection(secLine, "🖌️", "虚线格式刷", "XXGS",
                "极速虚线比例刷 (XXGS)\n命令行极速流：点选样板虚线 -> 敲 D(×2)/H(÷2) 或输数字实时预览 -> 回车一键同步全图同线型或框选范围",
                () => SendCadCommand("_.XXGS "));
            RegisterSection(secLine);

            // 分类 3: 辅助工具 (默认折叠)
            CategorySection sec3 = CreateCategorySection("辅助工具", 5, exp3);
            AddItemRowToSection(sec3, "🔄", "视口重置", "SK0", 
                "视口重置 (SK0)\n一键快速清除当前图纸布局视口内多余的图层颜色与线型覆盖", 
                () => SendCadCommand("SK0 "));
            AddItemRowToSection(sec3, "🗑️", "深度清理", "XQL", 
                "深度清理 (XQL)\n深度物理清理全图无用废弃图层、孤立图块、注册应用与无效字典", 
                () => SendCadCommand("XQL "));
            AddItemRowToSection(sec3, "🔍", "图纸对比", "XYDB",
                "智能图纸深度对比 (XYDB / TDB)\n支持跨图/同图框选对比、两点配准、块与天正穿透对比、文字明细对照、一键聚簇生成零间隙云线与变更清单",
                () => SendCadCommand("_.XYDB "));
            AddItemRowToSection(sec3, "⏱️", "工时统计", "XYGS",
                "防篡改隐形施工图工时追踪与看板 (XYGS / GS / WORKTIME / XYGS_SEAL)\n真实有效画图工时无感自动记录（空闲自动暂停并剔除挂机尾数），HMAC-SHA256签名隐形加密存于DWG内部字典，支持定稿永久封存停表及项目文件夹批量导出CSV/CAD表格",
                () => SendCadCommand("_.XYGS "));
            AddItemRowToSection(sec3, "🔁", "智能翻图", "XYFT",
                "施工图智能翻图与工作流引擎 (XYFT / XYWF)\n支持底图一键转Xref、智能镜像防反字、动态块Flip/静态块视觉中心映射、T0/T1逆向快照提取工作流、拓扑匹配与碰撞审图红云线",
                () => SendCadCommand("_.XYFT "));
            RegisterSection(sec3);

            // 分类 4: 系统设置 (默认展开)
            CategorySection sec4 = CreateCategorySection("系统设置", 6, exp4);
            AddItemRowToSection(sec4, "🏝️", "灵动岛", "XLD",
                "CAD 灵动岛全局聚合搜索器 (XLD / ISLAND_SHOW)\n自动抓取天正/源泉/燕秀/工具箱命令与菜单，支持中文与拼音首字母秒搜执行",
                () => Commands.ShowDynamicIslandCommand());
            AddItemRowToSection(sec4, "📌", "灵动岛自启", "XLD_AUTO",
                "一键切换 CAD 灵动岛永久开机自启 (XLD_AUTO)\n开启后每次打开 AutoCAD 自动挂载顶部灵动岛，关闭后仅按需点击唤醒",
                () => Commands.ToggleDynamicIslandAutoloadCommand());
            AddItemRowToSection(sec4, "⌨️", "输入切换", ResolveHotkey(hk, "CMD_IME", "XSR"), 
                "输入切换 (XSR)\n智能输入法自动切换：画图命令保持纯英文盲打，文字编辑自动切中文 (别名: XSRF, IME)", 
                () => SendCadCommand("_.XSR "));
            AddItemRowToSection(sec4, "⚙️", "快捷设置", "XKJ", 
                "快捷设置 (XKJ)\n自定义快捷键与别名管理配置窗口，修改即刻存盘热重载", 
                () => Commands.ShowShortcutConfigDialog());
            AddItemRowToSection(sec4, "🚀", "程序重载", ResolveHotkey(hk, "CMD_RELOAD", "XCZ"), 
                "程序重载 (XCZ)\n无需重启 AutoCAD，一秒级热重载最新核心代码与所有快捷键", 
                () => SendCadCommand("XCZ "));
            AddItemRowToSection(sec4, "🔄", "在线更新", ResolveHotkey(hk, "CMD_UPDATE", "XGX"), 
                "在线更新 (XGX / UPDATE)\n智能检测云端最新版本并一键极速在线升级", 
                () => UpdateService.CheckForUpdates(false));
            RegisterSection(sec4);

            RelayoutSections();
        }

        private CategorySection CreateCategorySection(string title, int itemCount, bool defaultExpanded)
        {
            CategorySection sec = new CategorySection();
            sec.Title = title;
            sec.ItemCount = itemCount;
            sec.IsExpanded = defaultExpanded;
            sec.ContentHeight = 0;

            // 头部折叠条 Panel (海龙标准紧凑高 22px)
            Panel pnlH = new Panel();
            pnlH.Height = 22;
            pnlH.Cursor = Cursors.Hand;
            pnlH.BackColor = defaultExpanded ? Color.FromArgb(36, 42, 52) : Color.FromArgb(28, 32, 40);

            Label arrow = new Label();
            arrow.Text = defaultExpanded ? "▼" : "▶";
            arrow.Font = new Font("SimSun", 7F, FontStyle.Regular);
            arrow.ForeColor = defaultExpanded ? Color.FromArgb(97, 175, 239) : Color.FromArgb(160, 170, 185);
            arrow.Location = new Point(2, 4);
            arrow.Size = new Size(12, 14);
            arrow.UseCompatibleTextRendering = true;
            pnlH.Controls.Add(arrow);
            sec.ArrowLabel = arrow;

            Label lblTitle = new Label();
            lblTitle.Text = title;
            lblTitle.Font = new Font("SimSun", 9F, FontStyle.Regular);
            lblTitle.ForeColor = Color.FromArgb(235, 240, 245);
            lblTitle.Location = new Point(16, 4);
            lblTitle.Size = new Size(128, 14);
            lblTitle.UseCompatibleTextRendering = true;
            pnlH.Controls.Add(lblTitle);

            // 底部 1px 细线
            pnlH.Paint += (s, e) => {
                using (Pen p = new Pen(Color.FromArgb(20, 23, 28)))
                {
                    e.Graphics.DrawLine(p, 0, pnlH.Height - 1, pnlH.Width, pnlH.Height - 1);
                }
            };

            Action toggleExpand = () => {
                sec.IsExpanded = !sec.IsExpanded;
                UpdateSectionHeaderStyle(sec);
                RelayoutSections();
            };

            pnlH.Click += (s, e) => toggleExpand();
            foreach (Control c in pnlH.Controls)
            {
                c.Cursor = Cursors.Hand;
                c.Click += (s, e) => toggleExpand();
            }

            sec.HeaderPanel = pnlH;

            // 内容容器 Panel
            Panel pnlC = new Panel();
            pnlC.BackColor = Color.FromArgb(22, 25, 31);
            pnlC.Visible = defaultExpanded;
            sec.ContentPanel = pnlC;

            return sec;
        }

        private void UpdateSectionHeaderStyle(CategorySection sec)
        {
            if (sec.IsExpanded)
            {
                sec.HeaderPanel.BackColor = Color.FromArgb(36, 42, 52);
                sec.ArrowLabel.Text = "▼";
                sec.ArrowLabel.ForeColor = Color.FromArgb(97, 175, 239);
            }
            else
            {
                sec.HeaderPanel.BackColor = Color.FromArgb(28, 32, 40);
                sec.ArrowLabel.Text = "▶";
                sec.ArrowLabel.ForeColor = Color.FromArgb(160, 170, 185);
            }
            sec.HeaderPanel.Invalidate();
        }

        private void AddItemRowToSection(CategorySection sec, string iconGlyph, string title, string hotkey, string desc, Action onClick)
        {
            int rowY = sec.ContentHeight;
            int rowH = 22; // 海龙经典紧凑行高 22px
            string displayText = string.Format("{0}<{1}>", title, hotkey.ToLower());
            _measuredTexts.Add(displayText);

            Panel row = new Panel();
            row.Location = new Point(0, rowY);
            row.Size = new Size(104, rowH);
            row.BackColor = Color.FromArgb(22, 25, 31);
            row.Cursor = Cursors.Hand;

            bool isHover = false;

            row.Paint += (s, e) => {
                Graphics g = e.Graphics;
                if (isHover)
                {
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(38, 56, 84)))
                    {
                        g.FillRectangle(sb, 0, 0, row.Width, row.Height);
                    }
                }

                // 底部分割线
                using (Pen p = new Pen(Color.FromArgb(28, 32, 40)))
                {
                    g.DrawLine(p, 2, row.Height - 1, row.Width - 2, row.Height - 1);
                }

                // 1. 图标 Glyph (16x16 居中)
                using (Font iconFont = new Font("Segoe UI Emoji", 8F, FontStyle.Regular))
                {
                    TextRenderer.DrawText(g, iconGlyph, iconFont, new Rectangle(2, 1, 20, 20), Color.White,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }

                // 2. 纯白高对比功能名与快捷键 (微软简繁原生清晰字体，100% 杜绝 WinForms 控件折叠消失)
                using (Font textFont = new Font("Microsoft YaHei", 9F, FontStyle.Regular))
                {
                    Color textColor = isHover ? Color.White : Color.FromArgb(235, 240, 248);
                    int textWidth = Math.Max(40, row.Width - 26);
                    TextRenderer.DrawText(g, displayText, textFont, new Rectangle(24, 0, textWidth, row.Height), textColor,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                }
            };

            row.MouseEnter += (s, e) => {
                isHover = true;
                row.Invalidate();
            };
            row.MouseLeave += (s, e) => {
                isHover = false;
                row.Invalidate();
            };
            row.Click += (s, e) => onClick();

            toolTipHelp.SetToolTip(row, desc);

            sec.ContentPanel.Controls.Add(row);
            sec.ContentHeight += rowH;
        }

        private void RegisterSection(CategorySection sec)
        {
            sec.ContentPanel.Height = sec.ContentHeight;
            pnlBody.Controls.Add(sec.HeaderPanel);
            pnlBody.Controls.Add(sec.ContentPanel);
            _sections.Add(sec);
            // 始终保证「系统设置」栏处于最后一栏
            if (_sections.Count > 1 && !string.Equals(sec.Title, "系统设置", StringComparison.Ordinal))
            {
                List<CategorySection> sysList = _sections.FindAll(s => string.Equals(s.Title, "系统设置", StringComparison.Ordinal));
                if (sysList.Count > 0)
                {
                    _sections.RemoveAll(s => string.Equals(s.Title, "系统设置", StringComparison.Ordinal));
                    _sections.AddRange(sysList);
                }
            }
            if (this.IsHandleCreated && Commands.PaletteSetInstance != null)
            {
                try { this.BeginInvoke(new Action(() => EnsureIdealInitialWidthOnPalette())); } catch { }
            }
        }

        private void RelayoutSections()
        {
            if (pnlBody == null) return;
            pnlBody.SuspendLayout();

            int totalH = 4;
            foreach (CategorySection sec in _sections)
            {
                totalH += sec.HeaderPanel.Height;
                if (sec.IsExpanded) totalH += sec.ContentHeight + 2;
            }
            _totalContentHeight = totalH;

            int maxScroll = Math.Max(0, _totalContentHeight - pnlBody.ClientSize.Height);
            if (_scrollY > maxScroll) _scrollY = maxScroll;
            if (_scrollY < 0) _scrollY = 0;

            int currentY = 4 - _scrollY;
            int rightReserve = (maxScroll > 4) ? 5 : 4;
            int availWidth = pnlBody.ClientSize.Width - rightReserve;
            if (availWidth < 60) availWidth = 120;

            foreach (CategorySection sec in _sections)
            {
                sec.HeaderPanel.Location = new Point(2, currentY);
                sec.HeaderPanel.Width = availWidth;
                currentY += sec.HeaderPanel.Height;

                if (sec.IsExpanded)
                {
                    sec.ContentPanel.Visible = true;
                    sec.ContentPanel.Location = new Point(2, currentY);
                    sec.ContentPanel.Width = availWidth;
                    foreach (Control row in sec.ContentPanel.Controls)
                    {
                        row.Width = availWidth;
                    }
                    currentY += sec.ContentHeight + 2;
                }
                else
                {
                    sec.ContentPanel.Visible = false;
                }
            }

            pnlBody.ResumeLayout();
            pnlBody.Invalidate();
        }

        private void EnsureIdealInitialWidthOnPalette()
        {
            if (Commands.PaletteSetInstance == null) return;
            int idealW = GetOptimalPaletteWidth();
            int curW = Commands.PaletteSetInstance.Size.Width;
            // 若当前宽度偏窄(遮挡文字)或明显偏宽(旧白滚动条遗留过多留白)，自动矫正为恰到好处的紧凑宽度
            if (curW < idealW - 6 || curW > idealW + 24)
            {
                Commands.EnforceDockedPaletteWidth(Commands.PaletteSetInstance, idealW);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_wheelFilter == null)
            {
                _wheelFilter = new WheelScrollFilter(this);
                try { System.Windows.Forms.Application.AddMessageFilter(_wheelFilter); } catch { }
            }
            try
            {
                this.BeginInvoke(new Action(() => EnsureIdealInitialWidthOnPalette()));
            }
            catch { }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (this.Visible && Commands.PaletteSetInstance != null)
            {
                try
                {
                    this.BeginInvoke(new Action(() => EnsureIdealInitialWidthOnPalette()));
                }
                catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _wheelFilter != null)
            {
                try { System.Windows.Forms.Application.RemoveMessageFilter(_wheelFilter); } catch { }
                _wheelFilter = null;
            }
            base.Dispose(disposing);
        }

        private void SendCadCommand(string cmd)
        {
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    doc.SendStringToExecute(cmd, true, false, false);
                }
            }
            catch { }
        }
    }

    public class ToolboxFloatingForm : Form
    {
        private static ToolboxFloatingForm _instance = null;
        private ToolboxControl _control = null;
        private bool _isMiniMode = false;
        private int _expandedHeight = 620;
        private const int MINI_HEIGHT = 30;

        public static ToolboxFloatingForm Instance
        {
            get { return _instance; }
        }

        public ToolboxFloatingForm()
        {
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.Manual;
            this.BackColor = Color.FromArgb(18, 20, 25);
            this.Width = 108;
            this.Height = _expandedHeight;
            this.MinimumSize = new Size(80, MINI_HEIGHT);
            this.DoubleBuffered = true;

            InitPosition();

            _control = new ToolboxControl();
            this.Width = _control.GetOptimalPaletteWidth();
            _control.Dock = DockStyle.Fill;
            this.Controls.Add(_control);

            this.Paint += (s, e) => {
                using (Pen p = new Pen(Color.FromArgb(56, 64, 78)))
                {
                    e.Graphics.DrawRectangle(p, 0, 0, this.Width - 1, this.Height - 1);
                }
            };
        }

        private void InitPosition()
        {
            try
            {
                System.Windows.Forms.Screen screen = System.Windows.Forms.Screen.PrimaryScreen;
                int defaultX = 260;
                int defaultY = 160;

                if (screen != null)
                {
                    // 默认停靠在主屏幕右侧区域，绝不遮挡天正占据的左侧屏幕
                    defaultX = screen.WorkingArea.Right - this.Width - 25;
                    defaultY = screen.WorkingArea.Top + 140;

                    if (defaultX + this.Width > screen.WorkingArea.Right)
                        defaultX = screen.WorkingArea.Right - this.Width - 10;
                    if (defaultX < screen.WorkingArea.Left)
                        defaultX = screen.WorkingArea.Left + 10;
                    if (defaultY + this.Height > screen.WorkingArea.Bottom)
                        defaultY = screen.WorkingArea.Bottom - this.Height - 10;
                    if (defaultY < screen.WorkingArea.Top)
                        defaultY = screen.WorkingArea.Top + 10;
                }

                this.Location = new Point(defaultX, defaultY);
            }
            catch { }
        }

        public void ToggleMiniMode()
        {
            if (_isMiniMode)
            {
                this.Height = _expandedHeight;
                _isMiniMode = false;
            }
            else
            {
                if (this.Height > MINI_HEIGHT) _expandedHeight = this.Height;
                this.Height = MINI_HEIGHT;
                _isMiniMode = true;
            }
            this.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                this.Hide();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public static void ShowForm()
        {
            try
            {
                EnsureInstance();
                if (_instance.WindowState == FormWindowState.Minimized)
                    _instance.WindowState = FormWindowState.Normal;
                _instance.Show();
                _instance.BringToFront();
            }
            catch { }
        }

        public static void ToggleShow()
        {
            try
            {
                EnsureInstance();
                if (_instance.Visible)
                {
                    _instance.Hide();
                }
                else
                {
                    if (_instance.WindowState == FormWindowState.Minimized)
                        _instance.WindowState = FormWindowState.Normal;
                    _instance.Show();
                    _instance.BringToFront();
                    _instance.Activate();
                }
            }
            catch (System.Exception ex)
            {
                Autodesk.AutoCAD.ApplicationServices.Application.ShowAlertDialog("呼出XY工具箱失败:\n" + ex.Message);
            }
        }

        private static void EnsureInstance()
        {
            Commands.EnsureLspLoaded();
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new ToolboxFloatingForm();
                Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(null, _instance, false);
            }
        }

        public static void HideForm()
        {
            try
            {
                if (_instance != null && !_instance.IsDisposed)
                {
                    _instance.Hide();
                }
            }
            catch { }
        }
    }

    public class AttributeTextMoveJig : DrawJig
    {
        /// <summary>
        /// 纯数据结构，仅含值类型，不持有任何 DBObject 引用
        /// 专用于 Jig 预览，彻底避免事务外访问游离 DBObject 导致 Access Violation 崩溃
        /// </summary>
        public struct JigPreviewData
        {
            public string Text;
            public Point3d AnchorPos;    // WCS 下文字基准锚点
            public AttachmentPoint Justify;
            public double Rotation;
            public double Height;
            public double WidthFactor;
        }

        private class PreviewItem
        {
            public string Text;
            public Point3d BasePos;
            public Vector3d Direction;
            public Vector3d Normal;
            public double Height;
            public double WidthFactor;
            public DBText Entity;
        }

        private Point3d _basePoint;
        private Point3d _currentPoint;
        private List<PreviewItem> _previewItems;

        public Vector3d DisplacementVector
        {
            get { return _basePoint.GetVectorTo(_currentPoint); }
        }

        /// <summary>
        /// 推荐构造函数：接受纯值数据，无任何 DBObject 引用，不会因事务生命周期问题崩溃
        /// </summary>
        public AttributeTextMoveJig(Point3d basePoint, List<JigPreviewData> previews)
        {
            _basePoint    = basePoint;
            _currentPoint = basePoint;
            _previewItems = new List<PreviewItem>();

            if (previews == null || previews.Count == 0)
            {
                _previewItems.Add(new PreviewItem {
                    Text = "文字", BasePos = basePoint,
                    Direction = Vector3d.XAxis, Normal = Vector3d.ZAxis,
                    Height = 200.0, WidthFactor = 0.7, Entity = null
                });
                return;
            }

            foreach (JigPreviewData d in previews)
            {
                if (string.IsNullOrEmpty(d.Text)) continue;
                try
                {
                    double rot = d.Rotation;
                    Vector3d dir = new Vector3d(Math.Cos(rot), Math.Sin(rot), 0);
                    Vector3d up  = new Vector3d(-Math.Sin(rot), Math.Cos(rot), 0);
                    double h  = d.Height > 0.001 ? d.Height : 200.0;
                    double wf = d.WidthFactor > 0.01 ? d.WidthFactor : 0.7;

                    // 把锚点还原为 BaseLeft（文字起始点），供 WorldDraw Text() 直接使用
                    Point3d baseLeft = ResolveBaseLeft(d.AnchorPos, d.Justify, d.Text, h, wf, dir, up);

                    _previewItems.Add(new PreviewItem {
                        Text = d.Text, BasePos = baseLeft,
                        Direction = dir, Normal = Vector3d.ZAxis,
                        Height = h, WidthFactor = wf, Entity = null
                    });
                }
                catch { }
            }

            if (_previewItems.Count == 0)
            {
                _previewItems.Add(new PreviewItem {
                    Text = previews[0].Text ?? "文字", BasePos = basePoint,
                    Direction = Vector3d.XAxis, Normal = Vector3d.ZAxis,
                    Height = previews[0].Height > 0.001 ? previews[0].Height : 200.0,
                    WidthFactor = 0.7, Entity = null
                });
            }
        }

        /// <summary>
        /// 把任意对齐方式的锚点反解为 BaseLeft 起点
        /// </summary>
        private static Point3d ResolveBaseLeft(Point3d anchor, AttachmentPoint justify, string text,
            double h, double wf, Vector3d dir, Vector3d up)
        {
            if (justify == AttachmentPoint.BaseLeft) return anchor;

            double charW = h * wf;
            double totalLen = 0;
            foreach (char c in text)
                totalLen += (c <= 127) ? charW * 0.65 : charW * 1.0;

            double uOff = 0, vOff = 0;
            switch (justify)
            {
                case AttachmentPoint.BaseCenter:   uOff = totalLen * 0.5; vOff = 0; break;
                case AttachmentPoint.BaseRight:    uOff = totalLen;       vOff = 0; break;
                case AttachmentPoint.BottomLeft:   uOff = 0;              vOff = -h * 0.15; break;
                case AttachmentPoint.BottomCenter: uOff = totalLen * 0.5; vOff = -h * 0.15; break;
                case AttachmentPoint.BottomRight:  uOff = totalLen;       vOff = -h * 0.15; break;
                case AttachmentPoint.MiddleLeft:   uOff = 0;              vOff = h * 0.4; break;
                case AttachmentPoint.MiddleCenter:
                case AttachmentPoint.MiddleMid:    uOff = totalLen * 0.5; vOff = h * 0.4; break;
                case AttachmentPoint.MiddleRight:  uOff = totalLen;       vOff = h * 0.4; break;
                case AttachmentPoint.TopLeft:      uOff = 0;              vOff = h * 0.85; break;
                case AttachmentPoint.TopCenter:    uOff = totalLen * 0.5; vOff = h * 0.85; break;
                case AttachmentPoint.TopRight:     uOff = totalLen;       vOff = h * 0.85; break;
                default:                           uOff = totalLen * 0.5; vOff = h * 0.4;  break;
            }
            return anchor - dir * uOff - up * vOff;
        }

        /// <summary>
        /// 兼容旧调用：从 AttributeReference 集合构造（在事务内调用才安全）
        /// 注意：attRefs 必须在事务内处于有效 Open 状态时调用此构造函数
        /// </summary>
        public AttributeTextMoveJig(Point3d basePoint, IEnumerable<AttributeReference> attRefs, Database db = null, string fallbackText = null, double fallbackHeight = 0)
        {
            _basePoint    = basePoint;
            _currentPoint = basePoint;
            _previewItems = new List<PreviewItem>();

            if (attRefs != null)
            {
                foreach (AttributeReference att in attRefs)
                {
                    if (att == null || att.IsErased || !att.IsReadEnabled) continue;

                    string textStr = att.TextString;
                    if (string.IsNullOrEmpty(textStr) && !string.IsNullOrEmpty(fallbackText))
                        textStr = fallbackText;
                    if (string.IsNullOrEmpty(textStr)) continue;

                    try
                    {
                        double h = att.Height > 0.001 ? att.Height : (fallbackHeight > 0.001 ? fallbackHeight : 200.0);
                        double wf = att.WidthFactor > 0.01 ? att.WidthFactor : 0.7;
                        double rot = att.Rotation;
                        Vector3d dir = new Vector3d(Math.Cos(rot), Math.Sin(rot), 0);
                        Vector3d up  = new Vector3d(-Math.Sin(rot), Math.Cos(rot), 0);

                        Point3d textAnchor = (att.Justify == AttachmentPoint.BaseLeft)
                            ? att.Position
                            : (att.AlignmentPoint != Point3d.Origin ? att.AlignmentPoint : att.Position);

                        Point3d baseLeft = ResolveBaseLeft(textAnchor, att.Justify, textStr, h, wf, dir, up);

                        _previewItems.Add(new PreviewItem {
                            Text = textStr, BasePos = baseLeft,
                            Direction = dir, Normal = Vector3d.ZAxis,
                            Height = h, WidthFactor = wf, Entity = null
                        });
                    }
                    catch { }
                }
            }

            if (_previewItems.Count == 0)
            {
                string fb = !string.IsNullOrEmpty(fallbackText) ? fallbackText : "门窗";
                double fbh = fallbackHeight > 0.001 ? fallbackHeight : 200.0;
                _previewItems.Add(new PreviewItem {
                    Text = fb, BasePos = basePoint,
                    Direction = Vector3d.XAxis, Normal = Vector3d.ZAxis,
                    Height = fbh, WidthFactor = 0.7, Entity = null
                });
            }
        }

        public AttributeTextMoveJig(Point3d basePoint, AttributeReference attRef, Database db = null, string fallbackText = null, double fallbackHeight = 0)
            : this(basePoint, attRef != null ? new AttributeReference[] { attRef } : null, db, fallbackText, fallbackHeight)
        {
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            JigPromptPointOptions opt = new JigPromptPointOptions();
            opt.Message      = "\n>> 指定平移目标点: ";
            opt.BasePoint    = _basePoint;
            opt.UseBasePoint = true;
            opt.Cursor       = CursorType.RubberBand;
            opt.UserInputControls = UserInputControls.Accept3dCoordinates |
                                    UserInputControls.NoZeroResponseAccepted |
                                    UserInputControls.GovernedByOrthoMode;

            PromptPointResult res = prompts.AcquirePoint(opt);
            if (res.Status == PromptStatus.Cancel || res.Status == PromptStatus.Error)
                return SamplerStatus.Cancel;

            if (res.Value.IsEqualTo(_currentPoint, new Tolerance(1e-6, 1e-6)))
                return SamplerStatus.NoChange;

            _currentPoint = res.Value;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            if (_previewItems == null || _previewItems.Count == 0) return true;

            try
            {
                Vector3d disp = _basePoint.GetVectorTo(_currentPoint);
                Matrix3d mat  = Matrix3d.Displacement(disp);

                // 强制将渲染笔刷设置为亮黄色（AutoCAD 交互拖拽标准醒目色）
                draw.SubEntityTraits.Color = 2;

                foreach (PreviewItem item in _previewItems)
                {
                    Point3d curPos = item.BasePos + disp;

                    // 1. 核心高优先级：直接调用 AutoCAD 显卡矢量原语 Text() 绘制！
                    // 彻底绕过 DBText 内存图元因未写入数据库无法加载 SHX 字体定义（如天正 txt.shx/hztxt.shx）导致的空白吞没问题！
                    bool nativeDrawn = false;
                    try
                    {
                        nativeDrawn = draw.Geometry.Text(curPos, item.Normal, item.Direction, item.Height, item.WidthFactor, 0.0, item.Text);
                    }
                    catch { }

                    // 2. 双通道保障：如果底层 Text() 未生效，调用 PushModelTransform + Draw(Entity)
                    if (!nativeDrawn && item.Entity != null)
                    {
                        try
                        {
                            draw.Geometry.PushModelTransform(mat);
                            draw.Geometry.Draw(item.Entity);
                            draw.Geometry.PopModelTransform();
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return true;
        }
    }

    // ========================================================
    // 输入法智能自动切换管理器 (ImeAutoSwitchManager)
    // 工业级高内聚完全隔离输入法驱动 (完美支持 搜狗拼音 / 微软拼音 / 微信输入法)：
    // 1. 严格进程沙箱隔离：仅作用于 AutoCAD 进程内部窗口，绝不污染微信、QQ、浏览器、Word等外部软件！
    // 2. 零键盘布局污染：绝不向 Windows 注册表与系统加载 US 0409 键盘，系统输入法列表始终干净纯正；
    // 3. 绘图与命令快捷键状态：AutoCAD 视口自动置为纯英文半角盲打，彻底杜绝误弹拼音候选框；
    // 4. 文字与多行文本编辑：AutoCAD 自动开启中文输入法模式，直接拼音输入汉字；
    // 5. 命令结束 / ESC取消 / 视口失焦切回：瞬间无感恢复纯英文盲打；切出到其他软件时静默不干涉；
    // 6. 全链路事件静默监听：
    //    - Document.CommandWillStart / CommandEnded / CommandCancelled / CommandFailed
    //    - Document.LispWillStart / LispEnded / LispCancelled
    //    - Editor.PromptingForString (智能提示词语义分析，区分文字输入与选项选择) / PromptedForString
    //    - Editor.EnteringQuiescentState
    //    - Application.PreTranslateMessage (仅按键 A-Z/0-9/ESC 与激活拦截，零鼠标开销)
    //    - 实时读取 CMDNAMES 环境变量，权威判定真实文字编辑上下文
    // ========================================================
    public static class ImeAutoSwitchManager
    {
        private static bool _enabled = true;
        private static bool _initialized = false;
        private static bool _isInTextCommand = false;
        private static uint _cadPid = 0;

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[] lpList);

        [DllImport("user32.dll")]
        private static extern bool UnloadKeyboardLayout(IntPtr hkl);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("imm32.dll")]
        private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

        [DllImport("imm32.dll")]
        private static extern bool ImmGetConversionStatus(IntPtr hIMC, out int conversion, out int sentence);

        [DllImport("imm32.dll")]
        private static extern bool ImmSetConversionStatus(IntPtr hIMC, int conversion, int sentence);

        [DllImport("imm32.dll")]
        private static extern bool ImmGetOpenStatus(IntPtr hIMC);

        [DllImport("imm32.dll")]
        private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool open);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        private const byte VK_ESCAPE = 0x1B;
        private const uint WM_IME_CONTROL = 0x0283;
        private const int IMC_GETOPENSTATUS = 0x0005;
        private const int IMC_SETOPENSTATUS = 0x0006;
        private const int IMC_GETCONVERSIONMODE = 0x0001;
        private const int IMC_SETCONVERSIONMODE = 0x0002;
        private const int IME_CMODE_ALPHANUMERIC = 0x0000;
        private const int IME_CMODE_NATIVE = 0x0001;

        // 全面覆盖所有原生文字、标注、多引线、表格、天正建筑与海龙文字命令
        private static readonly HashSet<string> TextCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TEXTEDIT", "TEXT", "DTEXT", "-TEXT", "MTEXT", "-MTEXT", "MTEDIT", "DDEDIT", "ED", "T", "MT", "DT",
            "ATTEDIT", "EATTEDIT", "-ATTEDIT", "ATTDEF", "-ATTDEF", "DDATTE", "BATTMAN", "FIND", "GATTE",
            "QLEADER", "LEADER", "MLEADER", "MLEADEREDIT", "DIMEDIT", "DIMTEDIT", "TEDIT", "TABLEDIT", "TABLE",
            "STYLE", "SPELL", "CHANGETEXT", "SCALETEXT", "JUSTIFYTEXT", "TXT2MTXT", "ARCTEXT", "RTEXT", "TCOUNT",
            // 天正建筑系列常用文字命令
            "TCH_TEXT", "TCH_MTEXT", "TCH_TEXTEDIT", "TCH_EDITTEXT", "TCH_DIM", "TCH_DIMEDIT", "TCH_WZ", "WZ", "DZ",
            "TCH_DRAWINGNAME", "TCH_INDEX", "TCH_DOOR_NUM", "TCH_WINDOW_NUM", "TCH_ELEV_SYM",
            "TCH_TABLE", "TCH_TABLEEDIT", "BG", "BGBJ", "TCH_BG", "TCH_BGBJ", "TCH_TITLE", "TCH_FIND",
            "TCH_LEADER", "TCH_YINCHU", "TCH_SECTION", "TCH_ROOM_NAME", "FJMC", "TCH_FJMC"
        };

        private static bool IsAutoCadWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            if (_cadPid == 0)
            {
                try
                {
                    _cadPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                }
                catch { }
            }
            uint pid = 0;
            GetWindowThreadProcessId(hWnd, out pid);
            return pid == _cadPid;
        }

        private static List<IntPtr> GetCadTargetWindows()
        {
            List<IntPtr> list = new List<IntPtr>();
            HashSet<IntPtr> seen = new HashSet<IntPtr>();

            Action<IntPtr> addWnd = (w) =>
            {
                if (w != IntPtr.Zero && !seen.Contains(w) && IsAutoCadWindow(w))
                {
                    seen.Add(w);
                    list.Add(w);
                }
            };

            addWnd(GetFocus());

            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Window != null)
                {
                    addWnd(doc.Window.Handle);
                }
                IntPtr mainWnd = Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle;
                addWnd(mainWnd);
            }
            catch { }

            IntPtr fg = GetForegroundWindow();
            if (IsAutoCadWindow(fg))
            {
                addWnd(fg);
            }

            return list;
        }

        private static void CleanGlobal0409Layout()
        {
            try
            {
                int count = GetKeyboardLayoutList(0, null);
                if (count > 0)
                {
                    IntPtr[] layouts = new IntPtr[count];
                    GetKeyboardLayoutList(count, layouts);
                    foreach (IntPtr l in layouts)
                    {
                        long val = l.ToInt64() & 0xFFFF;
                        if (val == 0x0409)
                        {
                            UnloadKeyboardLayout(l);
                        }
                    }
                }
            }
            catch { }
        }

        public static string CleanCommandName(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return "";
            string s = cmd.Trim();
            while (s.Length > 0 && (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase) ||
                                  s.StartsWith("c:", StringComparison.OrdinalIgnoreCase) ||
                                  s.StartsWith("_") || s.StartsWith("'") || s.StartsWith(".")))
            {
                if (s.StartsWith("C:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("c:", StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(2);
                }
                else
                {
                    s = s.Substring(1);
                }
                s = s.Trim();
            }
            return s;
        }

        public static bool IsTextEditingCommand(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return false;
            string clean = CleanCommandName(cmd);
            if (string.IsNullOrEmpty(clean)) return false;

            if (TextCommands.Contains(clean)) return true;

            string upper = clean.ToUpperInvariant();
            if (upper.Contains("TEXT") || upper.Contains("MTEXT") || upper.Contains("DTEXT"))
            {
                if (!upper.Contains("LAYER") && !upper.Contains("STYLE") && !upper.Contains("SCR"))
                    return true;
            }
            if (upper.Contains("ATTEDIT") || upper.Contains("ATTDEF") || upper.Contains("BATTMAN")) return true;
            if (upper.Contains("TABLEDIT") || upper.Contains("DIMEDIT") || upper.Contains("TEDIT") || upper.Contains("MLEADER")) return true;
            if (upper.StartsWith("TCH_") && (upper.Contains("TEXT") || upper.Contains("WZ") || upper.Contains("DZ") || upper.Contains("DIM") || upper.Contains("BG") || upper.Contains("SYM") || upper.Contains("NUM") || upper.Contains("NAME"))) return true;
            if (upper == "WZ" || upper == "DZ" || upper == "FJMC" || upper == "BG" || upper == "BGBJ" || upper == "ED" || upper == "FIND" || upper == "T" || upper == "DT" || upper == "MT") return true;

            return false;
        }

        private static bool IsTextLispExpression(string expr)
        {
            if (string.IsNullOrEmpty(expr)) return false;
            string upper = expr.ToUpperInvariant();
            if (upper.Contains("C:WZ") || upper.Contains("C:DZ") || upper.Contains("C:FJMC") ||
                upper.Contains("C:BGBJ") || upper.Contains("C:BG") || upper.Contains("C:ED") ||
                upper.Contains("TCH_TEXT") || upper.Contains("TCH_WZ") || upper.Contains("TCH_DZ") ||
                upper.Contains("TEXT") || upper.Contains("MTEXT") || upper.Contains("DTEXT"))
            {
                return true;
            }
            return false;
        }

        public static bool IsInTextCommandContext()
        {
            try
            {
                object cmdVar = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CMDNAMES");
                if (cmdVar != null)
                {
                    string cmdNames = cmdVar.ToString();
                    if (!string.IsNullOrEmpty(cmdNames))
                    {
                        string[] parts = cmdNames.Split(new char[] { '\'', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        foreach (string part in parts)
                        {
                            if (IsTextEditingCommand(part))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsDynamicIslandActive()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero)
                {
                    System.Text.StringBuilder titleSb = new System.Text.StringBuilder(128);
                    GetWindowText(fg, titleSb, 128);
                    if (string.Equals(titleSb.ToString(), "CAD Dynamic Island", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool IsInRealTextEditing()
        {
            try
            {
                if (IsDynamicIslandActive()) return true;
                if (IsInTextCommandContext()) return true;

                IntPtr focusWnd = GetFocus();
                if (focusWnd != IntPtr.Zero && IsAutoCadWindow(focusWnd))
                {
                    System.Text.StringBuilder sb = new System.Text.StringBuilder(256);
                    GetClassName(focusWnd, sb, 256);
                    string cls = sb.ToString();

                    if (cls.IndexOf("InPlaceTextEditor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        cls.IndexOf("InPlaceEditor", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool IsTextPrompt(string p)
        {
            if (string.IsNullOrEmpty(p)) return false;
            string upper = p.ToUpperInvariant();
            if (p.Contains("文字") || p.Contains("文本") || p.Contains("输入") || p.Contains("内容") ||
                p.Contains("说明") || p.Contains("名称") || p.Contains("标题") || p.Contains("标高") ||
                p.Contains("注释") || p.Contains("标注内容") || p.Contains("填写") ||
                upper.Contains("TEXT") || upper.Contains("STRING") || upper.Contains("NAME") ||
                upper.Contains("DESC") || upper.Contains("NOTE") || upper.Contains("TITLE"))
            {
                // 排除选项提示词，如 "[是(Y)/否(N)]" 或 "[设置(S)/全部(A)]"
                if ((p.Contains("[") || p.Contains("<")) &&
                    (upper.Contains("/S") || upper.Contains("/A") || upper.Contains("/Y") || upper.Contains("/N") || upper.Contains("/O")))
                {
                    return false;
                }
                return true;
            }
            return false;
        }

        public static bool Enabled
        {
            get { return _enabled; }
            set { _enabled = value; }
        }

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                _cadPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

                // 启动时静默清理历史遗留的 0409 键盘布局，保证系统干净
                CleanGlobal0409Layout();

                DocumentCollection dm = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
                dm.DocumentActivated += (s, e) => { if (e.Document != null) AttachDocument(e.Document); };
                dm.DocumentCreated += (s, e) => { if (e.Document != null) AttachDocument(e.Document); };

                if (dm.MdiActiveDocument != null)
                {
                    AttachDocument(dm.MdiActiveDocument);
                }

                // 挂接按键与激活拦截预处理
                Autodesk.AutoCAD.ApplicationServices.Application.PreTranslateMessage += OnPreTranslateMessage;

                // 启动默认置为纯英文盲打状态
                SetImeEnglish();
            }
            catch { }
        }

        private static void AttachDocument(Document doc)
        {
            try
            {
                doc.CommandWillStart -= OnCommandWillStart;
                doc.CommandEnded -= OnCommandEnded;
                doc.CommandCancelled -= OnCommandCancelled;
                doc.CommandFailed -= OnCommandFailed;
                doc.LispWillStart -= OnLispWillStart;
                doc.LispEnded -= OnLispEnded;
                doc.LispCancelled -= OnLispCancelled;

                doc.CommandWillStart += OnCommandWillStart;
                doc.CommandEnded += OnCommandEnded;
                doc.CommandCancelled += OnCommandCancelled;
                doc.CommandFailed += OnCommandFailed;
                doc.LispWillStart += OnLispWillStart;
                doc.LispEnded += OnLispEnded;
                doc.LispCancelled += OnLispCancelled;

                if (doc.Editor != null)
                {
                    doc.Editor.PromptingForString -= OnPromptingForString;
                    doc.Editor.PromptedForString -= OnPromptedForString;
                    doc.Editor.EnteringQuiescentState -= OnEnteringQuiescentState;

                    doc.Editor.PromptingForString += OnPromptingForString;
                    doc.Editor.PromptedForString += OnPromptedForString;
                    doc.Editor.EnteringQuiescentState += OnEnteringQuiescentState;
                }

                // 切换文档时自动置为英文
                if (_enabled && !IsInRealTextEditing())
                {
                    _isInTextCommand = false;
                    SetImeEnglish();
                }
            }
            catch { }
        }

        private static void OnPromptingForString(object sender, PromptStringOptionsEventArgs e)
        {
            if (!_enabled) return;
            string p = (e != null && e.Options != null) ? (e.Options.Message ?? "") : "";
            if (IsTextPrompt(p) || IsInTextCommandContext())
            {
                _isInTextCommand = true;
                SetImeChinese();
            }
        }

        private static void OnPromptedForString(object sender, PromptStringResultEventArgs e)
        {
            if (!_enabled) return;
            if (!IsInTextCommandContext() && !IsInRealTextEditing())
            {
                _isInTextCommand = false;
                SetImeEnglish();
            }
        }

        private static void OnEnteringQuiescentState(object sender, EventArgs e)
        {
            if (!_enabled) return;
            if (!IsInRealTextEditing())
            {
                _isInTextCommand = false;
                SetImeEnglish();
            }
        }

        private static void OnLispWillStart(object sender, LispWillStartEventArgs e)
        {
            if (!_enabled) return;
            if (IsTextLispExpression(e.FirstLine))
            {
                _isInTextCommand = true;
                SetImeChinese();
            }
        }

        private static void OnLispEnded(object sender, EventArgs e)
        {
            if (!_enabled) return;
            if (!IsInRealTextEditing())
            {
                _isInTextCommand = false;
                SetImeEnglish();
            }
        }

        private static void OnLispCancelled(object sender, EventArgs e)
        {
            if (!_enabled) return;
            _isInTextCommand = false;
            SetImeEnglish();
        }

        private static void OnCommandWillStart(object sender, CommandEventArgs e)
        {
            if (WorkflowEngine.Engine.WorkflowRuntimeState.IsReplaying) return;
            if (!_enabled) return;
            string cmd = e.GlobalCommandName;
            if (IsTextEditingCommand(cmd))
            {
                _isInTextCommand = true;
                SetImeChinese();
            }
            else
            {
                _isInTextCommand = false;
                SetImeEnglish();
            }
        }

        private static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            if (WorkflowEngine.Engine.WorkflowRuntimeState.IsReplaying) return;
            if (!_enabled) return;
            if (IsInRealTextEditing())
            {
                _isInTextCommand = true;
                SetImeChinese();
            }
            else
            {
                _isInTextCommand = false;
                SetImeEnglish();
            }
        }

        private static void OnCommandCancelled(object sender, CommandEventArgs e)
        {
            if (!_enabled) return;
            _isInTextCommand = false;
            SetImeEnglish();
        }

        private static void OnCommandFailed(object sender, CommandEventArgs e)
        {
            if (!_enabled) return;
            _isInTextCommand = false;
            SetImeEnglish();
        }

        private static void OnPreTranslateMessage(object sender, PreTranslateMessageEventArgs e)
        {
            if (!_enabled) return;
            try
            {
                uint msg = (uint)e.Message.message;

                // 1. ESC 键按下 (WM_KEYDOWN 0x0100): 强制撤销文字模式并恢复纯英文盲打
                if (msg == 0x0100 && e.Message.wParam.ToInt32() == VK_ESCAPE)
                {
                    _isInTextCommand = false;
                    SetImeEnglish();
                    return;
                }

                // 2. 窗口激活 (WM_ACTIVATE 0x0006):
                if (msg == 0x0006)
                {
                    int wParamVal = e.Message.wParam.ToInt32() & 0xFFFF;
                    // WA_INACTIVE (0): CAD 正在失去焦点 (用户切到微信/浏览器/QQ/Word等) -> 坚决不执行任何操作，严禁干扰外部软件！
                    if (wParamVal == 0)
                    {
                        return;
                    }

                    // WA_ACTIVE (1) or WA_CLICKACTIVE (2): CAD 重新获取焦点
                    if (!_isInTextCommand && !IsInTextCommandContext() && !IsInRealTextEditing())
                    {
                        SetImeEnglish();
                    }
                    return;
                }

                // 3. 正在文字编辑模式中：完全放行，绝不干扰用户输入拼音或中英混输
                if (_isInTextCommand || IsInTextCommandContext())
                {
                    return;
                }

                // 4. 非文字状态下，按字母键 (A-Z, 0x41-0x5A) 或数字键 (0-9, 0x30-0x39) 准备输入CAD快捷键时：
                // 仅对 CAD 自身焦点窗口检测输入法是否开启，若开启则静默关闭，杜绝误弹拼音候选框
                if (msg == 0x0100)
                {
                    int vk = e.Message.wParam.ToInt32();
                    if ((vk >= 0x41 && vk <= 0x5A) || (vk >= 0x30 && vk <= 0x39))
                    {
                        IntPtr focusWnd = GetFocus();
                        if (IsAutoCadWindow(focusWnd))
                        {
                            IntPtr hIMC = ImmGetContext(focusWnd);
                            if (hIMC != IntPtr.Zero)
                            {
                                bool open = ImmGetOpenStatus(hIMC);
                                ImmReleaseContext(focusWnd, hIMC);
                                if (open)
                                {
                                    SetImeEnglish();
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public static void SetImeEnglish()
        {
            if (!_enabled) return;
            if (IsDynamicIslandActive()) return;
            try
            {
                List<IntPtr> targets = GetCadTargetWindows();
                foreach (IntPtr w in targets)
                {
                    // 1. 关闭 IMM 上下文输入状态
                    IntPtr hIMC = ImmGetContext(w);
                    if (hIMC != IntPtr.Zero)
                    {
                        ImmSetConversionStatus(hIMC, IME_CMODE_ALPHANUMERIC, 0);
                        ImmSetOpenStatus(hIMC, false);
                        ImmReleaseContext(w, hIMC);
                    }

                    // 2. 发送 WM_IME_CONTROL 到默认 IME 窗口
                    IntPtr imeWnd = ImmGetDefaultIMEWnd(w);
                    if (imeWnd != IntPtr.Zero)
                    {
                        SendMessage(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, IntPtr.Zero);
                        SendMessage(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, IntPtr.Zero);
                    }
                }
            }
            catch { }
        }

        public static void SetImeChinese()
        {
            if (!_enabled) return;
            try
            {
                List<IntPtr> targets = GetCadTargetWindows();
                foreach (IntPtr w in targets)
                {
                    // 1. 开启 IMM 上下文输入状态
                    IntPtr hIMC = ImmGetContext(w);
                    if (hIMC != IntPtr.Zero)
                    {
                        ImmSetOpenStatus(hIMC, true);
                        ImmSetConversionStatus(hIMC, IME_CMODE_NATIVE, 0);
                        ImmReleaseContext(w, hIMC);
                    }

                    // 2. 发送 WM_IME_CONTROL 到默认 IME 窗口
                    IntPtr imeWnd = ImmGetDefaultIMEWnd(w);
                    if (imeWnd != IntPtr.Zero)
                    {
                        SendMessage(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, (IntPtr)1);
                        SendMessage(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)IME_CMODE_NATIVE);
                    }
                }
            }
            catch { }
        }

        public static void ToggleOrReport()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc != null ? doc.Editor : null;

            _enabled = !_enabled;
            if (_enabled)
            {
                CleanGlobal0409Layout();
                SetImeEnglish();
                if (ed != null)
                {
                    ed.WriteMessage("\n★ [XY工具箱] 输入法智能自动切换已【开启】(仅作用于AutoCAD，绘图盲打英文，文字自动中文)");
                    ed.WriteMessage("\n   [完全隔离] 零全局污染，微信/浏览器/Word等外部软件输入法状态完全独立不受干扰");
                    ed.WriteMessage("\n   [兼容保证] 完美适配搜狗拼音、微软拼音、微信输入法、百度输入法\n");
                }
            }
            else
            {
                if (ed != null)
                {
                    ed.WriteMessage("\n★ [XY工具箱] 输入法智能自动切换已【关闭】(恢复CAD原生手动切换)\n");
                }
            }
        }
    }
}
}