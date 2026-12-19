using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Customization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadDynamicIsland
{
    /// <summary>
    /// 聚合后的 CAD 插件命令条目
    /// </summary>
    public class PluginCommandItem
    {
        public string Title { get; set; } = string.Empty;
        public string Macro { get; set; } = string.Empty;
        public string CommandName { get; set; } = string.Empty;
        public string SourcePlugin { get; set; } = string.Empty;
        public string PinyinInitials { get; set; } = string.Empty;

        public string RightDisplayText =>
            string.IsNullOrEmpty(CommandName) || string.Equals(CommandName, Title, StringComparison.OrdinalIgnoreCase)
                ? $"[{SourcePlugin}]"
                : $"[{SourcePlugin}] {CommandName}";

        public string ShortCommandText =>
            string.IsNullOrEmpty(CommandName) ? string.Empty : CommandName;
    }

    public class PluginColumnResult
    {
        public string CategoryName { get; set; } = string.Empty;
        public List<PluginCommandItem> Items { get; set; } = new List<PluginCommandItem>();
    }

    /// <summary>
    /// 多源插件命令扫描与拼音检索索引器
    /// </summary>
    public class CommandIndexer
    {
        private readonly object _syncLock = new object();
        private List<PluginCommandItem> _items = new List<PluginCommandItem>();
        private readonly Dictionary<string, int> _usageCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private static string UsageHistoryPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CadDynamicIsland",
            "usage_history.txt");

        public CommandIndexer()
        {
            LoadUsageHistory();
        }

        private void LoadUsageHistory()
        {
            try
            {
                if (!File.Exists(UsageHistoryPath)) return;
                string[] lines = File.ReadAllLines(UsageHistoryPath, System.Text.Encoding.UTF8);

                lock (_syncLock)
                {
                    _usageCounts.Clear();
                    foreach (string raw in lines)
                    {
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        int sep = raw.IndexOf('|');
                        if (sep <= 0 || sep >= raw.Length - 1) continue;

                        if (int.TryParse(raw.Substring(0, sep), out int cnt) && cnt > 0)
                        {
                            string macro = raw.Substring(sep + 1).Trim();
                            if (string.Equals(macro, "XSK", StringComparison.OrdinalIgnoreCase)) macro = "XY_VPOVERRIDE";
                            else if (string.Equals(macro, "XGW", StringComparison.OrdinalIgnoreCase)) macro = "XY_XREFEDIT";
                            if (!string.IsNullOrEmpty(macro))
                            {
                                _usageCounts.TryGetValue(macro, out int existing);
                                _usageCounts[macro] = existing + cnt;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void SaveUsageHistory()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                lock (_syncLock)
                {
                    foreach (var kv in _usageCounts)
                    {
                        if (kv.Value > 0 && !string.IsNullOrEmpty(kv.Key))
                        {
                            sb.Append(kv.Value).Append('|').AppendLine(kv.Key.Replace("\r", " ").Replace("\n", " "));
                        }
                    }
                }

                string dir = Path.GetDirectoryName(UsageHistoryPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(UsageHistoryPath, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch
            {
            }
        }

        public int TotalCount
        {
            get
            {
                lock (_syncLock)
                {
                    return _items.Count;
                }
            }
        }

        public void RecordUsage(PluginCommandItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Macro)) return;
            lock (_syncLock)
            {
                _usageCounts.TryGetValue(item.Macro, out int cur);
                _usageCounts[item.Macro] = cur + 1;
            }
            SaveUsageHistory();
        }

        public bool RemoveUsage(PluginCommandItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Macro)) return false;
            bool removed;
            lock (_syncLock)
            {
                removed = _usageCounts.Remove(item.Macro);
            }
            if (removed) SaveUsageHistory();
            return removed;
        }

        internal sealed class IndexerSnapshot
        {
            internal List<CuixTarget> CuixTargets = new List<CuixTarget>();
            internal List<PluginCommandItem> LispCommands = new List<PluginCommandItem>();
            internal string AcadPaths = string.Empty;
            internal string AcadVer = string.Empty;
        }

        /// <summary>
        /// 仅在 AutoCAD UI 主线程毫秒级采集内存句柄与路径变量，不进行耗时的磁盘 IO 与压缩包解析
        /// </summary>
        internal IndexerSnapshot CaptureMainThreadSnapshot()
        {
            var snap = new IndexerSnapshot();
            snap.CuixTargets = CollectLoadedCuixFiles();
            try { snap.AcadPaths = Convert.ToString(AcadApp.GetSystemVariable("ACAD")) ?? string.Empty; } catch { }
            try { snap.AcadVer = Convert.ToString(AcadApp.GetSystemVariable("ACADVER")) ?? string.Empty; } catch { }
            CollectLoadedLispCommands(snap.LispCommands);
            return snap;
        }

        /// <summary>
        /// 纯后台线程执行：解析 .cuix 压缩包、扫描外部菜单、反射 .NET 程序集并去重，完全不阻塞 CAD 主界面
        /// </summary>
        internal int BuildIndexFromSnapshot(IndexerSnapshot snapshot)
        {
            if (snapshot == null) return 0;
            var collected = new List<PluginCommandItem>();

            var parsedCuixPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in snapshot.CuixTargets)
            {
                try
                {
                    if (!string.IsNullOrEmpty(target.FilePath)) parsedCuixPaths.Add(target.FilePath);
                    ParseCuixFile(target.FilePath, target.GroupName, collected);
                }
                catch
                {
                }
            }

            CollectToolboxManifestCommands(collected);
            CollectExternalPluginMenus(parsedCuixPaths, collected, snapshot.AcadPaths, snapshot.AcadVer);
            CollectLoadedDotNetCommands(collected);
            if (snapshot.LispCommands != null && snapshot.LispCommands.Count > 0)
            {
                collected.AddRange(snapshot.LispCommands);
            }

            var deduped = DeduplicateCommands(collected);
            lock (_syncLock)
            {
                _items = deduped;
            }
            return deduped.Count;
        }

        /// <summary>
        /// 必须在 AutoCAD UI 主线程收集路径与内存符号，磁盘 .cuix 解析快速完成并更新索引
        /// </summary>
        public int RebuildIndex()
        {
            return BuildIndexFromSnapshot(CaptureMainThreadSnapshot());
        }

        internal class CuixTarget
        {
            public string GroupName { get; set; } = string.Empty;
            public string FilePath { get; set; } = string.Empty;
        }

        private List<CuixTarget> CollectLoadedCuixFiles()
        {
            var list = new List<CuixTarget>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                object menuGroups = AcadApp.MenuGroups;
                if (menuGroups is IEnumerable enumerable)
                {
                    foreach (object mg in enumerable)
                    {
                        if (mg == null) continue;
                        try
                        {
                            Type mgType = mg.GetType();
                            string name = Convert.ToString(mgType.InvokeMember("Name", BindingFlags.GetProperty, null, mg, null)) ?? "MENU";
                            string fileName = Convert.ToString(mgType.InvokeMember("MenuFileName", BindingFlags.GetProperty, null, mg, null)) ?? string.Empty;
                            if (!string.IsNullOrEmpty(fileName))
                            {
                                string resolved = ResolveCuixPath(fileName);
                                if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved) && seenPaths.Add(resolved))
                                {
                                    list.Add(new CuixTarget { GroupName = name, FilePath = resolved });
                                }
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            // 兜底补充 MAINMENU / ENTERPRISEMENU 系统变量指向的主 CUIX
            try
            {
                foreach (string sysVar in new[] { "MENUNAME", "ENTERPRISEMENU" })
                {
                    object val = AcadApp.GetSystemVariable(sysVar);
                    string raw = val?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(raw) && !string.Equals(raw, ".", StringComparison.Ordinal))
                    {
                        string resolved = ResolveCuixPath(raw);
                        if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved) && seenPaths.Add(resolved))
                        {
                            list.Add(new CuixTarget
                            {
                                GroupName = Path.GetFileNameWithoutExtension(resolved),
                                FilePath = resolved
                            });
                        }
                    }
                }
            }
            catch
            {
            }

            return list;
        }

        private static string ResolveCuixPath(string pathOrBase)
        {
            if (string.IsNullOrEmpty(pathOrBase)) return string.Empty;
            if (File.Exists(pathOrBase)) return Path.GetFullPath(pathOrBase);

            foreach (string ext in new[] { ".cuix", ".cui", ".mnu" })
            {
                string candidate = Path.ChangeExtension(pathOrBase, ext);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            return pathOrBase;
        }

        private void ParseCuixFile(string cuixPath, string fallbackSource, List<PluginCommandItem> output)
        {
            CustomizationSection section = new CustomizationSection(cuixPath, true);
            MenuGroup mg = section.MenuGroup;
            if (mg == null) return;

            string sourceName = string.IsNullOrWhiteSpace(mg.Name) ? fallbackSource : mg.Name.Trim();

            // 构建 MacroID -> MenuMacro 索引，兼容 Ribbon 与菜单引用
            var macroById = new Dictionary<string, MenuMacro>(StringComparer.OrdinalIgnoreCase);
            if (mg.MacroGroups != null)
            {
                foreach (MacroGroup macroGroup in mg.MacroGroups)
                {
                    if (macroGroup?.MenuMacros == null) continue;
                    foreach (MenuMacro mm in macroGroup.MenuMacros)
                    {
                        if (mm != null && !string.IsNullOrEmpty(mm.ElementID))
                        {
                            macroById[mm.ElementID] = mm;
                        }
                    }
                }
            }

            // A. 解析 Ribbon 选项卡与面板
            if (mg.RibbonRoot != null)
            {
                var tabById = new Dictionary<string, RibbonTabSource>(StringComparer.OrdinalIgnoreCase);
                if (mg.RibbonRoot.RibbonTabSources != null)
                {
                    foreach (RibbonTabSource tab in mg.RibbonRoot.RibbonTabSources)
                    {
                        if (tab != null && !string.IsNullOrEmpty(tab.ElementID))
                        {
                            tabById[tab.ElementID] = tab;
                        }
                    }
                }

                var panelById = new Dictionary<string, RibbonPanelSource>(StringComparer.OrdinalIgnoreCase);
                if (mg.RibbonRoot.RibbonPanelSources != null)
                {
                    foreach (RibbonPanelSource panel in mg.RibbonRoot.RibbonPanelSources)
                    {
                        if (panel != null && !string.IsNullOrEmpty(panel.ElementID))
                        {
                            panelById[panel.ElementID] = panel;
                        }
                    }
                }

                foreach (RibbonPanelSource panel in panelById.Values)
                {
                    if (panel?.Items == null) continue;
                    CollectRibbonItemsRecursive(panel.Items, sourceName, macroById, output);
                }
            }

            // B. 解析传统下拉菜单 (PopMenus)
            if (mg.PopMenus != null)
            {
                foreach (PopMenu pop in mg.PopMenus)
                {
                    if (pop?.PopMenuItems == null) continue;
                    CollectPopMenuItemsRecursive(pop.PopMenuItems, sourceName, macroById, output);
                }
            }

            // C. 解析传统工具栏 (Toolbars，天正/源泉/燕秀常用)
            if (mg.Toolbars != null)
            {
                foreach (Toolbar tb in mg.Toolbars)
                {
                    if (tb?.ToolbarItems == null) continue;
                    foreach (ToolbarItemBase tbItem in tb.ToolbarItems)
                    {
                        if (tbItem is ToolbarButton btn)
                        {
                            AddFromMacroId(btn.Name, btn.MacroID, sourceName, macroById, output);
                        }
                        else if (tbItem is ToolbarFlyout flyout && flyout.ToolbarReference != null)
                        {
                            // Flyout 引用其它 Toolbar，已在外层 Toolbars 循环中覆盖
                        }
                    }
                }
            }
        }

        private void CollectRibbonItemsRecursive(
            IEnumerable items,
            string sourceName,
            Dictionary<string, MenuMacro> macroById,
            List<PluginCommandItem> output)
        {
            if (items == null) return;
            foreach (object obj in items)
            {
                if (obj == null) continue;

                if (obj is RibbonCommandButton rBtn)
                {
                    AddFromMacroId(rBtn.Text, rBtn.MacroID, sourceName, macroById, output);
                }
                else if (obj is RibbonRow rRow)
                {
                    CollectRibbonItemsRecursive(rRow.Items, sourceName, macroById, output);
                }
                else if (obj is RibbonRowPanel rRowPanel)
                {
                    CollectRibbonItemsRecursive(rRowPanel.Items, sourceName, macroById, output);
                }
                else if (obj is RibbonSplitButton rSplit)
                {
                    CollectRibbonItemsRecursive(rSplit.Items, sourceName, macroById, output);
                }
                else if (obj is RibbonFoldPanel rFold)
                {
                    CollectRibbonItemsRecursive(rFold.Items, sourceName, macroById, output);
                }
                else
                {
                    PropertyInfo itemsProp = obj.GetType().GetProperty("Items");
                    if (itemsProp != null && itemsProp.GetValue(obj, null) is IEnumerable subItems)
                    {
                        CollectRibbonItemsRecursive(subItems, sourceName, macroById, output);
                    }
                }
            }
        }

        private void CollectPopMenuItemsRecursive(
            PopMenuItemCollection items,
            string sourceName,
            Dictionary<string, MenuMacro> macroById,
            List<PluginCommandItem> output)
        {
            if (items == null) return;
            foreach (PopMenuItem item in items)
            {
                if (item == null || item.IsSeparator) continue;

                if (!string.IsNullOrEmpty(item.MacroID))
                {
                    AddFromMacroId(item.Name, item.MacroID, sourceName, macroById, output);
                }
            }
        }

        private void AddFromMacroId(
            string uiTitle,
            string macroId,
            string sourceName,
            Dictionary<string, MenuMacro> macroById,
            List<PluginCommandItem> output)
        {
            if (string.IsNullOrEmpty(macroId) || !macroById.TryGetValue(macroId, out MenuMacro mm) || mm?.macro == null)
            {
                return;
            }

            string rawMacro = mm.macro.Command;
            string cleanedMacro = CleanMacro(rawMacro);
            if (string.IsNullOrEmpty(cleanedMacro)) return;

            string title = CleanDisplayName(uiTitle);
            if (string.IsNullOrEmpty(title))
            {
                title = CleanDisplayName(mm.macro.Name);
            }
            if (string.IsNullOrEmpty(title)) return;

            string cmdName = ExtractPrimaryCommandName(cleanedMacro);
            output.Add(new PluginCommandItem
            {
                Title = title,
                Macro = cleanedMacro,
                CommandName = cmdName,
                SourcePlugin = sourceName,
                PinyinInitials = PinyinHelper.GetInitials(title)
            });
        }

        private void CollectLoadedDotNetCommands(List<PluginCommandItem> output)
        {
            try
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                foreach (Assembly asm in assemblies)
                {
                    if (asm.IsDynamic) continue;
                    string asmName = asm.GetName().Name ?? string.Empty;
                    if (asmName.StartsWith("System", StringComparison.OrdinalIgnoreCase)
                        || asmName.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)
                        || asmName.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase)
                        || asmName.StartsWith("WindowsBase", StringComparison.OrdinalIgnoreCase)
                        || asmName.StartsWith("mscorlib", StringComparison.OrdinalIgnoreCase)
                        || asmName.StartsWith("ac", StringComparison.OrdinalIgnoreCase)
                        || asmName.StartsWith("AdWindows", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asmName, "CadDynamicIsland", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    Type[] types;
                    try
                    {
                        types = asm.GetTypes();
                    }
                    catch (ReflectionTypeLoadException rtle)
                    {
                        types = rtle.Types.Where(t => t != null).ToArray();
                    }
                    catch
                    {
                        continue;
                    }

                    foreach (Type t in types)
                    {
                        MethodInfo[] methods;
                        try
                        {
                            methods = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
                        }
                        catch
                        {
                            continue;
                        }

                        foreach (MethodInfo m in methods)
                        {
                            object[] attrs;
                            try
                            {
                                attrs = m.GetCustomAttributes(typeof(CommandMethodAttribute), false);
                            }
                            catch
                            {
                                continue;
                            }

                            if (attrs == null || attrs.Length == 0) continue;
                            foreach (CommandMethodAttribute cma in attrs.OfType<CommandMethodAttribute>())
                            {
                                string globalName = cma.GlobalName?.Trim();
                                if (string.IsNullOrEmpty(globalName)) continue;

                                output.Add(new PluginCommandItem
                                {
                                    Title = globalName,
                                    Macro = globalName,
                                    CommandName = globalName.ToUpperInvariant(),
                                    SourcePlugin = asmName,
                                    PinyinInitials = PinyinHelper.GetInitials(globalName)
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void CollectLoadedLispCommands(List<PluginCommandItem> output)
        {
            try
            {
                // 通过 (atoms-family 1) 获取当前文档已加载的 C: 开头 LISP 命令（源泉/海龙/工具箱快捷命令）
                ResultBuffer args = new ResultBuffer(
                    new TypedValue((int)LispDataType.Text, "atoms-family"),
                    new TypedValue((int)LispDataType.Int16, (short)1));

                ResultBuffer res = AcadApp.Invoke(args);
                if (res == null) return;

                foreach (TypedValue tv in res)
                {
                    if (tv.Value == null) continue;
                    string sym = tv.Value.ToString();
                    if (sym.StartsWith("C:", StringComparison.OrdinalIgnoreCase) && sym.Length > 2)
                    {
                        string cmd = sym.Substring(2).Trim();
                        if (string.IsNullOrEmpty(cmd) || cmd.StartsWith("_")) continue;

                        output.Add(new PluginCommandItem
                        {
                            Title = cmd,
                            Macro = cmd,
                            CommandName = cmd.ToUpperInvariant(),
                            SourcePlugin = "LISP",
                            PinyinInitials = PinyinHelper.GetInitials(cmd)
                        });
                    }
                }
            }
            catch
            {
                // 非命令空闲状态时忽略 LISP 符号读取
            }
        }

        private void CollectToolboxManifestCommands(List<PluginCommandItem> output)
        {
            try
            {
                string asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;
                string[] candidates = new[]
                {
                    Path.Combine(asmDir, "xy_toolbox_commands.txt"),
                    Path.Combine(asmDir, "DynamicIsland", "xy_toolbox_commands.txt")
                };

                foreach (string file in candidates)
                {
                    if (!File.Exists(file)) continue;
                    string[] lines = File.ReadAllLines(file, System.Text.Encoding.UTF8);
                    foreach (string rawLine in lines)
                    {
                        string line = rawLine?.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                        string[] parts = line.Split('|');
                        if (parts.Length < 2) continue;

                        string title = parts[0].Trim();
                        string cmd = parts[1].Trim();
                        string source = parts.Length >= 3 && !string.IsNullOrEmpty(parts[2].Trim()) ? parts[2].Trim() : "XY工具箱";
                        string displayAlias = parts.Length >= 4 ? parts[3].Trim() : string.Empty;
                        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(cmd)) continue;

                        output.Add(new PluginCommandItem
                        {
                            Title = title,
                            Macro = cmd,
                            CommandName = !string.IsNullOrEmpty(displayAlias) ? displayAlias : ExtractPrimaryCommandName(cmd),
                            SourcePlugin = source,
                            PinyinInitials = PinyinHelper.GetInitials(title)
                        });
                    }
                }
            }
            catch
            {
            }
        }

        private void CollectExternalPluginMenus(HashSet<string> alreadyParsedCuix, List<PluginCommandItem> output, string acadPaths, string acadVer)
        {
            var scanDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 从 AutoCAD 系统变量 ACAD 支持路径提取插件目录（自动覆盖天正、源泉、燕秀、海龙等）
            try
            {
                foreach (string rawDir in (acadPaths ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string dir = rawDir.Trim();
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        scanDirs.Add(dir);
                    }
                }
            }
            catch
            {
            }

            // 2. 常见第三方插件菜单目录兜底探测（海龙、天正等）
            string[] extraDirs = new[]
            {
                @"D:\《海龙软件》\Sys\系统",
                @"D:\《海龙软件》\Sys\系统\MenuRes",
                @"C:\《海龙软件》\Sys\系统",
                @"C:\《海龙软件》\Sys\系统\MenuRes"
            };
            foreach (string d in extraDirs)
            {
                if (Directory.Exists(d)) scanDirs.Add(d);
            }

            // 自动探测天正安装目录 (C:\Tangent\* / D:\Tangent\*) 下对应的 sys24x64 / sys* 与 SYS 目录
            foreach (string tangentRoot in new[] { @"C:\Tangent", @"D:\Tangent" })
            {
                if (!Directory.Exists(tangentRoot)) continue;
                try
                {
                    foreach (string appDir in Directory.EnumerateDirectories(tangentRoot))
                    {
                        string sysDir = Path.Combine(appDir, "SYS");
                        if (Directory.Exists(sysDir)) scanDirs.Add(sysDir);

                        // 优先匹配对应 AutoCAD 版本的 sys24x64，否则取版本号最高的一个 sys*x64
                        string major = (acadVer ?? string.Empty).Split('.').FirstOrDefault();
                        if (string.IsNullOrEmpty(major)) major = "24";
                        string preferredSys = Path.Combine(appDir, $"sys{major}x64");
                        if (Directory.Exists(preferredSys))
                        {
                            scanDirs.Add(preferredSys);
                        }
                        else
                        {
                            string latestSys = Directory.EnumerateDirectories(appDir, "sys*x64")
                                .OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase)
                                .FirstOrDefault();
                            if (!string.IsNullOrEmpty(latestSys)) scanDirs.Add(latestSys);
                        }
                    }
                }
                catch
                {
                }
            }

            var seenMenuFiles = new HashSet<string>(alreadyParsedCuix, StringComparer.OrdinalIgnoreCase);
            foreach (string dir in scanDirs)
            {
                try
                {
                    // 跳过 AutoCAD 安装自带的巨型目录重复扫描
                    if (dir.IndexOf(@"\Program Files\Autodesk\", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    foreach (string file in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        string ext = Path.GetExtension(file);
                        if (string.IsNullOrEmpty(ext)) continue;

                        if (ext.Equals(".cuix", StringComparison.OrdinalIgnoreCase))
                        {
                            if (seenMenuFiles.Add(file))
                            {
                                string src = DetectPluginDisplayName(file, Path.GetFileNameWithoutExtension(file));
                                try { ParseCuixFile(file, src, output); } catch { }
                            }
                        }
                        else if (ext.Equals(".mnu", StringComparison.OrdinalIgnoreCase)
                              || ext.Equals(".mns", StringComparison.OrdinalIgnoreCase)
                              || ext.Equals(".tmn", StringComparison.OrdinalIgnoreCase))
                        {
                            if (seenMenuFiles.Add(file))
                            {
                                string src = DetectPluginDisplayName(file, Path.GetFileNameWithoutExtension(file));
                                try { ParseTextMenuFile(file, src, output); } catch { }
                            }
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private static string DetectPluginDisplayName(string filePath, string fallback)
        {
            if (filePath.IndexOf("海龙", StringComparison.OrdinalIgnoreCase) >= 0
                || filePath.IndexOf("zhl", StringComparison.OrdinalIgnoreCase) >= 0
                || filePath.IndexOf("mMenu", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "海龙";
            }
            if (filePath.IndexOf("Tangent", StringComparison.OrdinalIgnoreCase) >= 0
                || filePath.IndexOf("tch", StringComparison.OrdinalIgnoreCase) >= 0
                || filePath.IndexOf("tarch", StringComparison.OrdinalIgnoreCase) >= 0
                || filePath.IndexOf("天正", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "天正";
            }
            if (filePath.IndexOf("yq", StringComparison.OrdinalIgnoreCase) >= 0 || filePath.IndexOf("源泉", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "源泉";
            }
            return fallback;
        }

        private void ParseTextMenuFile(string menuPath, string sourceName, List<PluginCommandItem> output)
        {
            // 自动兼容 GBK (936) 与 UTF-8 读取 .mnu / .mns / .tmn
            string[] lines;
            try
            {
                lines = File.ReadAllLines(menuPath, System.Text.Encoding.GetEncoding(936));
            }
            catch
            {
                lines = File.ReadAllLines(menuPath, System.Text.Encoding.UTF8);
            }

            bool inCommentBlock = false;
            foreach (string rawLine in lines)
            {
                string line = rawLine?.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("/*")) { inCommentBlock = true; continue; }
                if (inCommentBlock)
                {
                    if (line.Contains("*/")) inCommentBlock = false;
                    continue;
                }
                if (line.StartsWith("//") || line.StartsWith("***") || line.StartsWith("**")) continue;

                int openIdx = line.IndexOf('[');
                if (openIdx < 0) continue;
                int closeIdx = line.IndexOf(']', openIdx + 1);
                if (closeIdx <= openIdx + 1 || closeIdx >= line.Length - 1) continue;

                string bracketPart = line.Substring(openIdx + 1, closeIdx - openIdx - 1).Trim();
                string macroPart = line.Substring(closeIdx + 1).Trim();

                // 跳过分隔符 [--]、折叠目录 [->...] 和开关占位 [*SWITCH*]
                if (bracketPart.StartsWith("--") || bracketPart.StartsWith("->") || bracketPart.Contains("*SWITCH*")) continue;
                if (bracketPart.StartsWith("<-")) bracketPart = bracketPart.Substring(2).Trim();
                if (string.IsNullOrEmpty(macroPart) || macroPart == ";") continue;

                // 跳过天正局部 LISP 内部判断函数名（如 (_@ld"...") 只保留后面的实际命令）
                if (macroPart.StartsWith("(_@", StringComparison.OrdinalIgnoreCase))
                {
                    int semi = macroPart.IndexOf(';');
                    if (semi >= 0 && semi < macroPart.Length - 1)
                    {
                        macroPart = macroPart.Substring(semi + 1).Trim();
                    }
                }

                string rawTitle;
                // 处理天正 .mns 的 _Button("中文名", "icon1", "icon2") 写法
                Match btnMatch = Regex.Match(bracketPart, @"_Button\s*\(\s*""([^""]+)""", RegexOptions.IgnoreCase);
                if (btnMatch.Success)
                {
                    rawTitle = btnMatch.Groups[1].Value;
                }
                else
                {
                    // 跳过 _Toolbar(...) 定义行
                    if (bracketPart.StartsWith("_Toolbar", StringComparison.OrdinalIgnoreCase)) continue;
                    // 海龙等 .mnu 括号内格式为 "切换快捷键<kjj>,kjj.bmp,提示文字" -> 取第一个逗号前的文字
                    int commaIdx = bracketPart.IndexOf(',');
                    rawTitle = commaIdx > 0 ? bracketPart.Substring(0, commaIdx) : bracketPart;
                }

                // 清理天正 .tmn 中的条件标签 {!=...} 与禁用/标记前缀 ~ !
                rawTitle = Regex.Replace(rawTitle, @"\{[^}]*\}", string.Empty).Trim();
                rawTitle = rawTitle.TrimStart('~', '!');

                string title = CleanDisplayName(rawTitle);
                if (string.IsNullOrEmpty(title)) continue;

                string cleanedMacro = CleanMacro(macroPart);
                if (string.IsNullOrEmpty(cleanedMacro)) continue;

                string shortAlias = string.Empty;
                Match aliasMatch = Regex.Match(title, @"<([A-Za-z0-9_]+)>");
                if (aliasMatch.Success)
                {
                    shortAlias = aliasMatch.Groups[1].Value.ToUpperInvariant();
                    title = Regex.Replace(title, @"<[A-Za-z0-9_]+>", string.Empty).Trim();
                }
                if (string.IsNullOrEmpty(title)) continue;

                // 压缩天正菜单中的单字间全角/半角空格（如 "标 准 柱" -> "标准柱"）
                title = Regex.Replace(title, @"(?<=[\u4e00-\u9fa5])[\s\u3000]+(?=[\u4e00-\u9fa5])", string.Empty);

                string cmdName = !string.IsNullOrEmpty(shortAlias) ? shortAlias : ExtractPrimaryCommandName(cleanedMacro);
                output.Add(new PluginCommandItem
                {
                    Title = title,
                    Macro = cleanedMacro,
                    CommandName = cmdName,
                    SourcePlugin = sourceName,
                    PinyinInitials = PinyinHelper.GetInitials(title)
                });
            }
        }

        /// <summary>
        /// 剥离 ^C^C / ^P 等前缀，保留完整可执行的命令行宏（含按需加载表达式）
        /// </summary>
        public static string CleanMacro(string rawMacro)
        {
            if (string.IsNullOrWhiteSpace(rawMacro)) return string.Empty;

            string s = rawMacro.Trim();
            s = Regex.Replace(s, @"^(\^[CcPpZz])+", string.Empty).Trim();
            s = s.TrimStart(';').Trim();
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            s = s.TrimEnd(';').Trim();

            if (string.IsNullOrEmpty(s) || s.StartsWith("$M=", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            return s;
        }

        private static string CleanDisplayName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return string.Empty;
            string s = rawName.Replace("\r", " ").Replace("\n", " ").Trim();
            // 移除菜单助记符 (&X) 与 $(...) DIESEL 表达式前缀
            s = Regex.Replace(s, @"\(&[A-Za-z0-9]\)", string.Empty);
            s = s.Replace("&", string.Empty).Trim();
            if (s.StartsWith("$(", StringComparison.Ordinal)) return string.Empty;
            return s;
        }

        private static string ExtractPrimaryCommandName(string cleanedMacro)
        {
            if (string.IsNullOrEmpty(cleanedMacro)) return string.Empty;

            // 若包含 LISP 表达式，优先抓取末尾或括号后的主命令名
            string candidate = cleanedMacro.Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? cleanedMacro;
            if (cleanedMacro.StartsWith("("))
            {
                Match m = Regex.Match(cleanedMacro, @"([A-Za-z0-9_\-]+)\s*$");
                if (m.Success) candidate = m.Groups[1].Value;
            }
            else
            {
                candidate = cleanedMacro.Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? cleanedMacro;
            }

            candidate = candidate.TrimStart('_', '.');
            return candidate.Length > 24 ? candidate.Substring(0, 24) : candidate.ToUpperInvariant();
        }

        private static List<PluginCommandItem> DeduplicateCommands(List<PluginCommandItem> raw)
        {
            var map = new Dictionary<string, PluginCommandItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in raw)
            {
                string key = $"{item.Title}|{item.Macro}";
                if (!map.ContainsKey(key))
                {
                    map[key] = item;
                }
            }

            // 二次按 CommandName 与 Macro 去重：如果已有中文按钮，则过滤掉同命令或同宏的纯英文反射/LISP命令
            var chineseCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in map.Values)
            {
                if (!HasChinese(item.Title)) continue;
                if (!string.IsNullOrEmpty(item.CommandName))
                {
                    chineseCommands.Add(item.CommandName);
                }
                if (!string.IsNullOrEmpty(item.Macro))
                {
                    chineseCommands.Add(item.Macro);
                    string primary = ExtractPrimaryCommandName(item.Macro);
                    if (!string.IsNullOrEmpty(primary))
                    {
                        chineseCommands.Add(primary);
                    }
                }
            }

            var result = new List<PluginCommandItem>();
            foreach (var item in map.Values)
            {
                if (!HasChinese(item.Title))
                {
                    if ((!string.IsNullOrEmpty(item.CommandName) && chineseCommands.Contains(item.CommandName))
                        || (!string.IsNullOrEmpty(item.Macro) && chineseCommands.Contains(item.Macro)))
                    {
                        continue;
                    }
                }
                result.Add(item);
            }

            return result;
        }

        private static bool HasChinese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
            {
                if (c >= 0x4e00 && c <= 0x9fa5) return true;
            }
            return false;
        }

        /// <summary>
        /// 综合中文、命令名、拼音首字母快速模糊检索，返回最多 maxCount 条
        /// </summary>
        public List<PluginCommandItem> Search(string query, int maxCount = 8)
        {
            List<PluginCommandItem> snapshot;
            Dictionary<string, int> usageSnapshot;
            lock (_syncLock)
            {
                snapshot = _items;
                usageSnapshot = new Dictionary<string, int>(_usageCounts, StringComparer.OrdinalIgnoreCase);
            }

            if (snapshot.Count == 0) return new List<PluginCommandItem>();

            string q = (query ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(q))
            {
                return snapshot
                    .Where(x => HasChinese(x.Title))
                    .OrderByDescending(x => usageSnapshot.TryGetValue(x.Macro, out int u) ? u : 0)
                    .Take(maxCount)
                    .ToList();
            }

            string qLower = q.ToLowerInvariant().Replace(" ", string.Empty);
            var scored = new List<Tuple<int, PluginCommandItem>>();

            foreach (var item in snapshot)
            {
                int score = ScoreItem(item, q, qLower);
                if (score > 0)
                {
                    if (usageSnapshot.TryGetValue(item.Macro, out int used))
                    {
                        score += Math.Min(used * 5, 50);
                    }
                    scored.Add(Tuple.Create(score, item));
                }
            }

            return scored
                .OrderByDescending(x => x.Item1)
                .ThenBy(x => x.Item2.Title.Length)
                .Take(maxCount)
                .Select(x => x.Item2)
                .ToList();
        }

        /// <summary>
        /// 规范化插件分类名称（合并 CAD 原生零散菜单组，自动保留所有已安装第三方插件独立分类）
        /// </summary>
        private static string NormalizeCategoryName(string sourcePlugin)
        {
            string src = (sourcePlugin ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(src)
                || src.Equals("ACAD", StringComparison.OrdinalIgnoreCase)
                || src.Equals("ACETMAIN", StringComparison.OrdinalIgnoreCase)
                || src.Equals("EXPRESS", StringComparison.OrdinalIgnoreCase)
                || src.Equals("CUSTOM", StringComparison.OrdinalIgnoreCase)
                || src.Equals("MODELDOC", StringComparison.OrdinalIgnoreCase)
                || src.Equals("CONTENTEXPLORER", StringComparison.OrdinalIgnoreCase)
                || src.Equals("LISP", StringComparison.OrdinalIgnoreCase))
            {
                return "CAD原生";
            }

            if (src.IndexOf("天正", StringComparison.OrdinalIgnoreCase) >= 0
                || src.IndexOf("tangent", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "天正";
            }
            if (src.IndexOf("海龙", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "海龙";
            }
            if (src.IndexOf("源泉", StringComparison.OrdinalIgnoreCase) >= 0
                || src.IndexOf("yqarch", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "源泉";
            }
            if (src.IndexOf("燕秀", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "燕秀";
            }
            if (src.IndexOf("XY工具箱", StringComparison.OrdinalIgnoreCase) >= 0
                || src.IndexOf("XY_Toolbox", StringComparison.OrdinalIgnoreCase) >= 0
                || src.IndexOf("XY_ProjectSync", StringComparison.OrdinalIgnoreCase) >= 0
                || src.IndexOf("XY_LinetypeMaker", StringComparison.OrdinalIgnoreCase) >= 0
                || src.IndexOf("ReviewTool", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "XY工具箱";
            }
            return src;
        }

        private static int GetCategoryDisplayOrder(string category)
        {
            return category switch
            {
                "XY工具箱" => 1,
                "天正" => 2,
                "海龙" => 3,
                "源泉" => 4,
                "燕秀" => 5,
                "CAD原生" => 99,
                _ => 50
            };
        }

        /// <summary>
        /// 动态按本机实际已安装且有结果的插件分组返回分列列表（最多 maxColumns 列）
        /// </summary>
        public List<PluginColumnResult> SearchDynamicColumns(string query, int maxPerColumn = 8, int maxColumns = 4)
        {
            List<PluginCommandItem> snapshot;
            Dictionary<string, int> usageSnapshot;
            lock (_syncLock)
            {
                snapshot = _items;
                usageSnapshot = new Dictionary<string, int>(_usageCounts, StringComparer.OrdinalIgnoreCase);
            }
            if (snapshot.Count == 0) return new List<PluginColumnResult>();

            string q = (query ?? string.Empty).Trim();
            string qLower = q.ToLowerInvariant().Replace(" ", string.Empty);
            bool isEmptyQuery = string.IsNullOrEmpty(q);

            var buckets = new Dictionary<string, List<Tuple<int, PluginCommandItem>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in snapshot)
            {
                usageSnapshot.TryGetValue(item.Macro, out int used);

                int score;
                if (isEmptyQuery)
                {
                    // 默认界面仅显示已使用过的常用中文按钮，未使用过或纯英文/快捷键条目不常驻
                    if (used <= 0 || !HasChinese(item.Title)) continue;
                    score = used * 100 + 10;
                }
                else
                {
                    score = ScoreItem(item, q, qLower);
                    if (score <= 0) continue;
                    if (used > 0) score += Math.Min(used * 5, 50);
                }

                string cat = NormalizeCategoryName(item.SourcePlugin);
                if (!buckets.TryGetValue(cat, out var list))
                {
                    list = new List<Tuple<int, PluginCommandItem>>();
                    buckets[cat] = list;
                }
                list.Add(Tuple.Create(score, item));
            }

            // 按分类优先级排序，只保留当前确实存在匹配结果的已安装插件分类
            var orderedCats = buckets.Keys
                .OrderBy(c => GetCategoryDisplayOrder(c))
                .ThenByDescending(c => buckets[c].Count)
                .ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
                .Take(maxColumns)
                .ToList();

            var columns = new List<PluginColumnResult>(orderedCats.Count);
            foreach (string cat in orderedCats)
            {
                var items = buckets[cat]
                    .OrderByDescending(x => x.Item1)
                    .ThenBy(x => x.Item2.Title.Length)
                    .Take(maxPerColumn)
                    .Select(x => x.Item2)
                    .ToList();

                columns.Add(new PluginColumnResult
                {
                    CategoryName = cat,
                    Items = items
                });
            }

            return columns;
        }

        private static int ScoreItem(PluginCommandItem item, string rawQuery, string qLower)
        {
            string title = item.Title ?? string.Empty;
            string cmd = item.CommandName ?? string.Empty;
            string macro = item.Macro ?? string.Empty;
            string py = item.PinyinInitials ?? string.Empty;
            string src = item.SourcePlugin ?? string.Empty;

            if (string.Equals(title, rawQuery, StringComparison.OrdinalIgnoreCase)) return 1000;
            if (string.Equals(cmd, rawQuery, StringComparison.OrdinalIgnoreCase)) return 950;
            if (string.Equals(macro, rawQuery, StringComparison.OrdinalIgnoreCase)) return 900;
            if (title.StartsWith(rawQuery, StringComparison.OrdinalIgnoreCase)) return 850;
            if (cmd.StartsWith(rawQuery, StringComparison.OrdinalIgnoreCase)) return 800;
            if (macro.StartsWith(rawQuery, StringComparison.OrdinalIgnoreCase)) return 750;
            if (title.IndexOf(rawQuery, StringComparison.OrdinalIgnoreCase) >= 0) return 700;
            if (py.StartsWith(qLower, StringComparison.Ordinal)) return 650;
            if (py.IndexOf(qLower, StringComparison.Ordinal) >= 0) return 550;
            if (IsSubsequenceMatch(qLower, py)) return 450;
            if (cmd.IndexOf(rawQuery, StringComparison.OrdinalIgnoreCase) >= 0) return 400;
            if (macro.IndexOf(rawQuery, StringComparison.OrdinalIgnoreCase) >= 0) return 350;
            if (src.IndexOf(rawQuery, StringComparison.OrdinalIgnoreCase) >= 0) return 200;

            return 0;
        }

        private static bool IsSubsequenceMatch(string needle, string haystack)
        {
            if (string.IsNullOrEmpty(needle) || string.IsNullOrEmpty(haystack) || needle.Length > haystack.Length)
            {
                return false;
            }
            int idx = 0;
            foreach (char c in haystack)
            {
                if (c == needle[idx])
                {
                    idx++;
                    if (idx == needle.Length) return true;
                }
            }
            return false;
        }
    }
}
