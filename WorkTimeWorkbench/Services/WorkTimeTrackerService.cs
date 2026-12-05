using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Windows;
using WorkTimeWorkbench.Models;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace WorkTimeWorkbench.Services
{
    /// <summary>
    /// CAD 施工图实时有效工时后台跟踪器：
    /// 1. 仅在 CAD 进程处于前台激活且存在真实画图/看图操作时计时，空闲超阈值自动扣尾暂停；
    /// 2. 保存瞬间自动更新图内加密 NOD 字典，绝不在图面放任何可见文字防误改或刻意篡改；
    /// 3. 打开图纸自动检测“已定稿封存”及“另存复制新图”场景，并常驻 CAD 右下角状态栏实时显示。
    /// </summary>
    public static class WorkTimeTrackerService
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private class ActivityMessageFilter : IMessageFilter
        {
            private const int WM_MOUSEMOVE = 0x0200;
            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_RBUTTONDOWN = 0x0204;
            private const int WM_MBUTTONDOWN = 0x0207;
            private const int WM_MOUSEWHEEL = 0x020A;
            private const int WM_KEYDOWN = 0x0100;

            private bool _hasLastMouse = false;
            private System.Drawing.Point _lastMousePt = System.Drawing.Point.Empty;

            public bool PreFilterMessage(ref Message m)
            {
                try
                {
                    if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_RBUTTONDOWN ||
                        m.Msg == WM_MBUTTONDOWN || m.Msg == WM_MOUSEWHEEL || m.Msg == WM_KEYDOWN)
                    {
                        MarkActiveDocumentActivity();
                    }
                    else if (m.Msg == WM_MOUSEMOVE)
                    {
                        System.Drawing.Point cur = Control.MousePosition;
                        if (!_hasLastMouse)
                        {
                            _hasLastMouse = true;
                            _lastMousePt = cur;
                            MarkActiveDocumentActivity();
                        }
                        else
                        {
                            long dx = Math.Abs((long)cur.X - (long)_lastMousePt.X);
                            long dy = Math.Abs((long)cur.Y - (long)_lastMousePt.Y);
                            if (dx + dy >= 4)
                            {
                                _lastMousePt = cur;
                                MarkActiveDocumentActivity();
                            }
                        }
                    }
                }
                catch { }
                return false;
            }
        }

        private static bool _initialized;
        private static uint _currentPid;
        private static WorkTimeGlobalConfig _config;
        private static readonly Dictionary<Database, WorkTimeSessionState> _sessions = new Dictionary<Database, WorkTimeSessionState>();
        private static Timer _tickTimer;
        private static ActivityMessageFilter _msgFilter;
        private static Pane _statusPane;
        private static string _lastStatusText = "";
        private static long _pendingIdleRunSeconds;
        private static int _heartbeatCounter;

        public static WorkTimeGlobalConfig Config
        {
            get
            {
                if (_config == null) _config = WorkTimeStorageService.LoadConfig();
                return _config;
            }
        }

        public static event Action OnDashboardRequested;

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            _currentPid = (uint)Process.GetCurrentProcess().Id;
            _config = WorkTimeStorageService.LoadConfig();

            try
            {
                _msgFilter = new ActivityMessageFilter();
                System.Windows.Forms.Application.AddMessageFilter(_msgFilter);
            }
            catch { }

            try
            {
                AcadApp.DocumentManager.DocumentCreated += OnDocumentCreated;
                AcadApp.DocumentManager.DocumentActivated += OnDocumentActivated;
                AcadApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;

                foreach (Document doc in AcadApp.DocumentManager)
                {
                    AttachDocument(doc);
                }
            }
            catch { }

            EnsureStatusBarPane();

            _tickTimer = new Timer();
            _tickTimer.Interval = 1000;
            _tickTimer.Tick += OnTimerTick;
            _tickTimer.Start();

            UpdateStatusBarText();
        }

        public static void ShutdownAndFlushCrashCache()
        {
            try
            {
                if (_tickTimer != null) _tickTimer.Stop();
                if (_msgFilter != null) System.Windows.Forms.Application.RemoveMessageFilter(_msgFilter);
                foreach (KeyValuePair<Database, WorkTimeSessionState> kv in _sessions)
                {
                    WorkTimeSessionState st = kv.Value;
                    if (st != null && st.Doc != null && !st.PersistedRecord.IsFinalized &&
                        st.UnsavedActiveSeconds >= 5 && !string.IsNullOrEmpty(st.Doc.Name))
                    {
                        WorkTimeStorageService.SaveCrashHeartbeat(st.Doc.Name, st.UnsavedActiveSeconds);
                    }
                }
            }
            catch { }
        }

        public static WorkTimeSessionState GetSession(Document doc)
        {
            if (doc == null) return null;
            Database db = doc.Database;
            if (db == null) return null;
            WorkTimeSessionState st;
            if (!_sessions.TryGetValue(db, out st))
            {
                AttachDocument(doc);
                _sessions.TryGetValue(db, out st);
            }
            return st;
        }

        public static void MarkActiveDocumentActivity()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                WorkTimeSessionState st;
                if (_sessions.TryGetValue(doc.Database, out st))
                {
                    st.LastActivityUtc = DateTime.UtcNow;
                    st.SessionTotalActivityPings++;
                    _pendingIdleRunSeconds = 0;
                }
            }
            catch { }
        }

        public static void ApplyUpdatedConfig(int idleTimeoutSec, bool showStatusBar)
        {
            Config.IdleTimeoutSeconds = Math.Max(20, Math.Min(1800, idleTimeoutSec));
            Config.ShowStatusBarPane = showStatusBar;
            WorkTimeStorageService.SaveConfig(Config);
            if (_statusPane != null)
            {
                try
                {
                    _statusPane.Visible = showStatusBar;
                    AcadApp.StatusBar.Update();
                }
                catch { }
            }
            UpdateStatusBarText();
        }

        public static void FinalizeCurrentDrawing(Document doc)
        {
            WorkTimeSessionState st = GetSession(doc);
            if (st == null || doc == null) return;

            MergeUnsavedIntoRecord(st, doc);
            st.PersistedRecord.IsFinalized = true;
            st.PersistedRecord.FinalizedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            st.PersistedRecord.FinalizedBy = Environment.UserName;
            st.IsActivelyCounting = false;

            PersistRecordImmediately(doc, st.PersistedRecord);
            if (!string.IsNullOrEmpty(doc.Name)) WorkTimeStorageService.ClearCrashHeartbeat(doc.Name);
            UpdateStatusBarText();
        }

        public static void UnlockCurrentDrawing(Document doc)
        {
            WorkTimeSessionState st = GetSession(doc);
            if (st == null || doc == null) return;

            st.PersistedRecord.IsFinalized = false;
            st.PersistedRecord.FinalizedAt = "";
            st.LastActivityUtc = DateTime.UtcNow;

            PersistRecordImmediately(doc, st.PersistedRecord);
            UpdateStatusBarText();
        }

        public static void ResetCurrentDrawing(Document doc)
        {
            WorkTimeSessionState st = GetSession(doc);
            if (st == null || doc == null) return;

            st.PersistedRecord = new WorkTimeRecordData();
            st.PersistedRecord.OriginFileName = Path.GetFileName(doc.Name ?? "");
            st.UnsavedActiveSeconds = 0;
            st.UnsavedDailySeconds.Clear();
            st.LastActivityUtc = DateTime.UtcNow;

            PersistRecordImmediately(doc, st.PersistedRecord);
            if (!string.IsNullOrEmpty(doc.Name)) WorkTimeStorageService.ClearCrashHeartbeat(doc.Name);
            UpdateStatusBarText();
        }

        private static void PersistRecordImmediately(Document doc, WorkTimeRecordData rec)
        {
            if (doc == null || rec == null) return;
            try
            {
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    WorkTimeStorageService.WriteToDatabaseInTransaction(doc.Database, tr, rec);
                    tr.Commit();
                }
            }
            catch { }
        }

        // =====================================================================
        // 文档事件绑定与加载检测
        // =====================================================================
        private static void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            if (e != null && e.Document != null)
            {
                AttachDocument(e.Document);
                UpdateStatusBarText();
            }
        }

        private static void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            _pendingIdleRunSeconds = 0;
            if (e != null && e.Document != null)
            {
                WorkTimeSessionState st = GetSession(e.Document);
                if (st != null)
                {
                    st.LastActivityUtc = DateTime.UtcNow;
                }
            }
            UpdateStatusBarText();
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            if (e == null || e.Document == null || e.Document.Database == null) return;
            WorkTimeSessionState st;
            if (_sessions.TryGetValue(e.Document.Database, out st))
            {
                if (!st.PersistedRecord.IsFinalized && st.UnsavedActiveSeconds >= 5 && !string.IsNullOrEmpty(e.Document.Name))
                {
                    // 若未保存直接关闭，记录到崩溃/未保存恢复缓存以防万一
                    WorkTimeStorageService.SaveCrashHeartbeat(e.Document.Name, st.UnsavedActiveSeconds);
                }
                UnhookDocumentEvents(e.Document, st.Db);
                _sessions.Remove(e.Document.Database);
            }
            UpdateStatusBarText();
        }

        private static void AttachDocument(Document doc)
        {
            if (doc == null || doc.IsDisposed || doc.Database == null) return;
            Database db = doc.Database;
            if (_sessions.ContainsKey(db)) return;

            WorkTimeRecordData rec = WorkTimeStorageService.ReadFromDatabase(db);
            WorkTimeSessionState st = new WorkTimeSessionState
            {
                Doc = doc,
                Db = db,
                PersistedRecord = rec,
                LastActivityUtc = DateTime.UtcNow,
                SessionStartUtc = DateTime.UtcNow
            };
            _sessions[db] = st;

            doc.CommandWillStart += OnDocActivityCommand;
            doc.CommandEnded += OnDocActivityCommand;
            doc.CommandCancelled += OnDocActivityCommand;
            db.ObjectAppended += OnDbActivityObject;
            db.ObjectModified += OnDbActivityObject;
            db.ObjectErased += OnDbActivityObjectErased;
            db.BeginSave += OnDatabaseBeginSave;

            // 检测已定稿 / 另存模板 / 崩溃找回（仅对实际存在的磁盘文件生效）
            CheckOpenedDrawingStatusAsync(doc, st);
        }

        private static void UnhookDocumentEvents(Document doc, Database db)
        {
            try
            {
                if (doc != null)
                {
                    doc.CommandWillStart -= OnDocActivityCommand;
                    doc.CommandEnded -= OnDocActivityCommand;
                    doc.CommandCancelled -= OnDocActivityCommand;
                }
                if (db != null && !db.IsDisposed)
                {
                    db.ObjectAppended -= OnDbActivityObject;
                    db.ObjectModified -= OnDbActivityObject;
                    db.ObjectErased -= OnDbActivityObjectErased;
                    db.BeginSave -= OnDatabaseBeginSave;
                }
            }
            catch { }
        }

        private static void CheckOpenedDrawingStatusAsync(Document doc, WorkTimeSessionState st)
        {
            if (doc == null || st == null) return;
            Timer once = new Timer();
            once.Interval = 450;
            once.Tick += delegate
            {
                once.Stop();
                once.Dispose();
                try
                {
                    if (doc.IsDisposed) return;
                    WorkTimeRecordData rec = st.PersistedRecord;

                    if (rec.IntegrityTamperDetected)
                    {
                        doc.Editor.WriteMessage("\n⚠ [XY工时] 警告：本图工时字典签名校验未通过（疑似外部刻意修改），已暂停累加统计。\n");
                        UpdateStatusBarText();
                        return;
                    }

                    // 检测“另存为/复制旧图做新图”场景：若文件名改变且原图带历史工时或已定稿，提示是否重置
                    string curFile = Path.GetFileName(doc.Name ?? "");
                    bool hasRealFile = !string.IsNullOrEmpty(doc.Name) && File.Exists(doc.Name);
                    if (hasRealFile && !st.PromptedSaveAsCheck && rec.HasExistingRecord &&
                        !string.IsNullOrEmpty(rec.OriginFileName) &&
                        !string.Equals(curFile, rec.OriginFileName, StringComparison.OrdinalIgnoreCase) &&
                        (rec.IsFinalized || rec.TotalActiveSeconds >= 120))
                    {
                        st.PromptedSaveAsCheck = true;
                        string sealNote = rec.IsFinalized ? " · 已定稿封存" : "";
                        DialogResult dr = MessageBox.Show(
                            string.Format("检测到当前图纸 [{0}] 可能是由 [{1}] 复制或另存而来的新图（原图已记录工时 {2}{3}）。\n\n是否归零并重新开启本图的工时记录？\n[是] = 归零重记（推荐用于套图做新图纸）\n[否] = 保持原工时与封存状态",
                                curFile, rec.OriginFileName, WorkTimeStorageService.FormatDurationHms(rec.TotalActiveSeconds), sealNote),
                            "XY 施工图工时统计",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question);
                        if (dr == DialogResult.Yes)
                        {
                            ResetCurrentDrawing(doc);
                            return;
                        }
                    }

                    if (rec.IsFinalized)
                    {
                        doc.Editor.WriteMessage(string.Format(
                            "\n🔒 [XY工时] 本图已于 [{0}] 定稿封存（总有效工时: {1}），本次打开将不再计时。\n",
                            rec.FinalizedAt, WorkTimeStorageService.FormatDurationHms(rec.TotalActiveSeconds)));
                        UpdateStatusBarText();
                        return;
                    }

                    // 检查本地是否存在上次未保存闪退留下的工时心跳缓存
                    if (hasRealFile && !st.CrashRecoveryChecked)
                    {
                        st.CrashRecoveryChecked = true;
                        long crashedSec = WorkTimeStorageService.ConsumeCrashRecoverySeconds(doc.Name);
                        if (crashedSec >= 30)
                        {
                            st.UnsavedActiveSeconds += crashedSec;
                            string today = DateTime.Now.ToString("yyyy-MM-dd");
                            long prev;
                            st.UnsavedDailySeconds.TryGetValue(today, out prev);
                            st.UnsavedDailySeconds[today] = prev + crashedSec;

                            doc.Editor.WriteMessage(string.Format(
                                "\n★ [XY工时] 已自动找回上次未保存退出/异常中断的 {0} 工时并继续累计（下次保存将一并写入）。\n",
                                WorkTimeStorageService.FormatDurationHms(crashedSec)));
                        }
                    }
                    UpdateStatusBarText();
                }
                catch { }
            };
            once.Start();
        }

        private static void OnDocActivityCommand(object sender, CommandEventArgs e)
        {
            if (XY_Deepening_Toolbox.WorkflowEngine.Engine.WorkflowRuntimeState.IsReplaying) return;
            Document doc = sender as Document;
            if (doc != null)
            {
                WorkTimeSessionState st;
                if (_sessions.TryGetValue(doc.Database, out st))
                {
                    st.LastActivityUtc = DateTime.UtcNow;
                    _pendingIdleRunSeconds = 0;
                }
            }
        }

        private static void OnDbActivityObject(object sender, ObjectEventArgs e)
        {
            TouchDatabaseActivity(sender as Database);
        }

        private static void OnDbActivityObjectErased(object sender, ObjectErasedEventArgs e)
        {
            TouchDatabaseActivity(sender as Database);
        }

        private static void TouchDatabaseActivity(Database db)
        {
            if (XY_Deepening_Toolbox.WorkflowEngine.Engine.WorkflowRuntimeState.IsReplaying) return;
            if (db != null)
            {
                WorkTimeSessionState st;
                if (_sessions.TryGetValue(db, out st))
                {
                    st.LastActivityUtc = DateTime.UtcNow;
                    _pendingIdleRunSeconds = 0;
                }
            }
        }

        private static void OnDatabaseBeginSave(object sender, DatabaseIOEventArgs e)
        {
            Database db = sender as Database;
            if (db == null) return;
            WorkTimeSessionState st;
            if (!_sessions.TryGetValue(db, out st) || st == null) return;

            // 若已定稿封存或校验异常，保存时保持原加密记录原封不动
            if (st.PersistedRecord.IsFinalized || st.PersistedRecord.IntegrityTamperDetected) return;

            MergeUnsavedIntoRecord(st, st.Doc);
            if (!string.IsNullOrEmpty(e.FileName))
            {
                st.PersistedRecord.OriginFileName = Path.GetFileName(e.FileName);
            }

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    WorkTimeStorageService.WriteToDatabaseInTransaction(db, tr, st.PersistedRecord);
                    tr.Commit();
                }
                if (st.Doc != null && !string.IsNullOrEmpty(st.Doc.Name))
                {
                    WorkTimeStorageService.ClearCrashHeartbeat(st.Doc.Name);
                }
                if (!string.IsNullOrEmpty(e.FileName))
                {
                    WorkTimeStorageService.ClearCrashHeartbeat(e.FileName);
                }
                UpdateStatusBarText();
            }
            catch { }
        }

        private static void MergeUnsavedIntoRecord(WorkTimeSessionState st, Document doc)
        {
            if (st == null || st.PersistedRecord == null) return;
            WorkTimeRecordData rec = st.PersistedRecord;

            if (st.UnsavedActiveSeconds > 0)
            {
                rec.TotalActiveSeconds += st.UnsavedActiveSeconds;
                rec.SessionCount += 1;
                st.UnsavedActiveSeconds = 0;
            }
            else if (!rec.HasExistingRecord)
            {
                rec.SessionCount = 1;
            }

            foreach (KeyValuePair<string, long> kv in st.UnsavedDailySeconds)
            {
                if (kv.Value <= 0) continue;
                DailyWorkLog existing = null;
                foreach (DailyWorkLog d in rec.DailyLogs)
                {
                    if (string.Equals(d.Date, kv.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = d;
                        break;
                    }
                }
                if (existing != null) existing.ActiveSeconds += kv.Value;
                else rec.DailyLogs.Add(new DailyWorkLog { Date = kv.Key, ActiveSeconds = kv.Value });
            }
            st.UnsavedDailySeconds.Clear();

            rec.LastSavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            rec.LastEditor = Environment.UserName;
            if (doc != null && !string.IsNullOrEmpty(doc.Name))
            {
                rec.OriginFileName = Path.GetFileName(doc.Name);
            }
        }

        // =====================================================================
        // 1秒心跳主循环 + 状态栏实时刷新
        // =====================================================================
        private static void OnTimerTick(object sender, EventArgs e)
        {
            try
            {
                Document activeDoc = AcadApp.DocumentManager.MdiActiveDocument;
                if (activeDoc == null || activeDoc.IsDisposed) return;

                WorkTimeSessionState st = GetSession(activeDoc);
                if (st == null) return;

                if (st.PersistedRecord.IsFinalized || st.PersistedRecord.IntegrityTamperDetected)
                {
                    st.IsActivelyCounting = false;
                    st.IsPausedIdle = false;
                    st.IsPausedFocusLost = false;
                    UpdateStatusBarText();
                    return;
                }

                bool cadInFocus = IsCadProcessInForeground();
                if (!cadInFocus)
                {
                    st.IsActivelyCounting = false;
                    st.IsPausedFocusLost = true;
                    UpdateStatusBarText();
                    return;
                }

                st.IsPausedFocusLost = false;
                double idleSec = (DateTime.UtcNow - st.LastActivityUtc).TotalSeconds;
                int idleLimit = Config.IdleTimeoutSeconds;

                if (idleSec <= idleLimit)
                {
                    if (st.IsPausedIdle)
                    {
                        _pendingIdleRunSeconds = 0;
                    }
                    st.IsPausedIdle = false;
                    st.IsActivelyCounting = true;
                    st.UnsavedActiveSeconds += 1;
                    _pendingIdleRunSeconds += 1;

                    string today = DateTime.Now.ToString("yyyy-MM-dd");
                    long prevDay;
                    st.UnsavedDailySeconds.TryGetValue(today, out prevDay);
                    st.UnsavedDailySeconds[today] = prevDay + 1;

                    _heartbeatCounter++;
                    if (_heartbeatCounter >= 30)
                    {
                        _heartbeatCounter = 0;
                        if (!string.IsNullOrEmpty(activeDoc.Name))
                        {
                            WorkTimeStorageService.SaveCrashHeartbeat(activeDoc.Name, st.UnsavedActiveSeconds);
                        }
                    }
                }
                else
                {
                    if (!st.IsPausedIdle)
                    {
                        // 扣除发呆等待期间虚增的末尾空转秒数，只保留短收尾宽限
                        long excess = Math.Max(0, idleLimit - Config.GraceTailSeconds);
                        long deduct = Math.Min(excess, Math.Min(st.UnsavedActiveSeconds, _pendingIdleRunSeconds));
                        if (deduct > 0)
                        {
                            st.UnsavedActiveSeconds -= deduct;
                            string today = DateTime.Now.ToString("yyyy-MM-dd");
                            long curDay;
                            if (st.UnsavedDailySeconds.TryGetValue(today, out curDay))
                            {
                                st.UnsavedDailySeconds[today] = Math.Max(0, curDay - deduct);
                            }
                        }
                        _pendingIdleRunSeconds = 0;
                        st.IsPausedIdle = true;
                        st.IsActivelyCounting = false;
                    }
                }

                UpdateStatusBarText();
            }
            catch { }
        }

        private static bool IsCadProcessInForeground()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                return pid == _currentPid;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureStatusBarPane()
        {
            if (_statusPane != null) return;
            try
            {
                _statusPane = new Pane();
                _statusPane.Style = PaneStyles.Normal;
                _statusPane.MinimumWidth = 138;
                _statusPane.MaximumWidth = 260;
                _statusPane.Text = "⏱ 工时就绪";
                _statusPane.ToolTipText = "XY 施工图有效工时统计（点击打开明细与定稿封存面板 XYGS）";
                _statusPane.Visible = Config.ShowStatusBarPane;
                _statusPane.Enabled = true;
                _statusPane.MouseDown += delegate
                {
                    if (OnDashboardRequested != null) OnDashboardRequested();
                };

                AcadApp.StatusBar.Panes.Add(_statusPane);
                AcadApp.StatusBar.Update();
            }
            catch
            {
                _statusPane = null;
            }
        }

        private static void UpdateStatusBarText()
        {
            if (_statusPane == null || !Config.ShowStatusBarPane) return;
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                WorkTimeSessionState st;
                if (!_sessions.TryGetValue(doc.Database, out st) || st == null) return;

                string hm = WorkTimeStorageService.FormatCompactHm(st.LiveTotalSeconds);
                string newText;
                if (st.PersistedRecord.IntegrityTamperDetected)
                {
                    newText = "⚠ 工时校验异常";
                }
                else if (st.PersistedRecord.IsFinalized)
                {
                    newText = string.Format("🔒 已定稿 {0}", hm);
                }
                else if (st.IsActivelyCounting)
                {
                    newText = string.Format("⏱ {0} · 计时中", hm);
                }
                else if (st.IsPausedFocusLost)
                {
                    newText = string.Format("⏸ {0} · 切离暂停", hm);
                }
                else
                {
                    newText = string.Format("⏸ {0} · 空闲暂停", hm);
                }

                if (!string.Equals(newText, _lastStatusText, StringComparison.Ordinal))
                {
                    _lastStatusText = newText;
                    _statusPane.Text = newText;
                    AcadApp.StatusBar.Update();
                }
            }
            catch { }
        }
    }
}
