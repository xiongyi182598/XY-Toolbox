using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(CadDynamicIsland.PluginEntry))]
[assembly: CommandClass(typeof(CadDynamicIsland.IslandCommands))]

namespace CadDynamicIsland
{
    public class PluginEntry : IExtensionApplication
    {
        internal static readonly CommandIndexer Indexer = new CommandIndexer();
        internal static DynamicIslandWindow IslandWindow;
        private static bool _idleHooked;
        private static bool _initializedOnce;

        public void Initialize()
        {
            if (!_idleHooked)
            {
                _idleHooked = true;
                AcadApp.Idle += OnFirstIdle;
            }
        }

        private static void OnFirstIdle(object sender, EventArgs e)
        {
            if (_initializedOnce)
            {
                AcadApp.Idle -= OnFirstIdle;
                return;
            }
            _initializedOnce = true;
            AcadApp.Idle -= OnFirstIdle;

            // 先创建并显示极简悬浮胶囊，再异步调度主线程建立命令索引，保证启动零卡顿
            EnsureIslandCreated();

            Task.Delay(800).ContinueWith(_ =>
            {
                try
                {
                    IslandWindow?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        try
                        {
                            // 1. 仅在 UI 主线程毫秒级收集路径与内存符号句柄
                            CommandIndexer.IndexerSnapshot snapshot = Indexer.CaptureMainThreadSnapshot();

                            // 2. 将耗时的 .cuix 解压、目录扫描与拼音索引完全放进后台线程，彻底消除 CAD 启动卡顿
                            Task.Run(() =>
                            {
                                try
                                {
                                    int count = Indexer.BuildIndexFromSnapshot(snapshot);
                                    IslandWindow?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                                    {
                                        try
                                        {
                                            IslandWindow?.RefreshIndexCountLabel();
                                            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                                            doc?.Editor?.WriteMessage($"\n[CAD 灵动岛] 已聚合索引 {count} 个插件功能命令 (输入 ISLAND_SHOW 或 XLD 唤醒)。");
                                        }
                                        catch { }
                                    }));
                                }
                                catch { }
                            });
                        }
                        catch { }
                    }));
                }
                catch { }
            });
        }

        internal static void EnsureIslandCreated()
        {
            if (IslandWindow == null || !IslandWindow.IsLoaded)
            {
                IslandWindow = new DynamicIslandWindow(Indexer);
                IslandWindow.Show();
            }
        }

        public void Terminate()
        {
            try
            {
                IslandWindow?.Shutdown();
                IslandWindow = null;
            }
            catch
            {
            }
        }
    }

    public class IslandCommands
    {
        [CommandMethod("ISLAND_SHOW")]
        [CommandMethod("XLD")]
        public void CmdShowIsland()
        {
            PluginEntry.EnsureIslandCreated();
            if (PluginEntry.Indexer.TotalCount == 0)
            {
                PluginEntry.Indexer.RebuildIndex();
            }
            PluginEntry.IslandWindow?.Expand();
        }

        [CommandMethod("ISLAND_REFRESH")]
        public void CmdRefreshIsland()
        {
            PluginEntry.EnsureIslandCreated();
            int count = PluginEntry.Indexer.RebuildIndex();
            PluginEntry.IslandWindow?.RefreshIndexCountLabel();

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            doc?.Editor?.WriteMessage($"\n[CAD 灵动岛] 已重新扫描并聚合 {count} 个插件命令。");
        }
    }
}
