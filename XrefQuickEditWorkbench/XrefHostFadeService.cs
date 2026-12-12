using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;

namespace XY_Toolbox.XrefQuickEditWorkbench
{
    /// <summary>
    /// 解开底图期间的外部（宿主主图）图形无损淡显服务：
    /// 基于 DrawableOverrule 在渲染层叠加透明度，零数据库修改、不进 Undo 栈、崩溃无残留。
    /// </summary>
    public static class XrefHostFadeService
    {
        private static readonly int[] BrightnessSteps = new int[] { 100, 70, 50, 30, 15 };
        private const int DefaultBrightnessPercent = 50;

        private static int _brightnessPercent = -1;
        private static HostEntityFadeOverrule _overrule = null;
        private static bool _overruleAdded = false;
        private static bool _eventsHooked = false;
        private static int? _savedTransparencyDisplay = null;

        // 缓存当前处于解开代理会话的数据库指针及其基准 Handle 上限（用于 O(1) 渲染过滤）
        private static readonly object _syncLock = new object();
        private static readonly Dictionary<IntPtr, long> _activeDbMaxHandles = new Dictionary<IntPtr, long>();
        private static Transparency _cachedTransparency = new Transparency(128);

        private sealed class HostEntityFadeOverrule : DrawableOverrule
        {
            public HostEntityFadeOverrule()
            {
                SetCustomFilter();
            }

            public override bool IsApplicable(RXObject overruledSubject)
            {
                if (_brightnessPercent >= 100) return false;

                Entity ent = overruledSubject as Entity;
                if (ent == null || ent.IsDisposed || ent.IsErased) return false;
                if (ent is Autodesk.AutoCAD.DatabaseServices.Viewport) return false;

                Database db = ent.Database;
                if (db == null) return false;

                long maxPreUnpackHandle = 0;
                lock (_syncLock)
                {
                    if (!_activeDbMaxHandles.TryGetValue(db.UnmanagedObject, out maxPreUnpackHandle))
                    {
                        return false;
                    }
                }

                // 1. 本次解开出来的底图代理图元保持 100% 亮
                if (XrefProxyEditEngine.HasProxyXDataFast(ent))
                {
                    return false;
                }

                // 2. 解开底图之后新绘制的图元保持 100% 亮
                if (maxPreUnpackHandle > 0)
                {
                    try
                    {
                        if (ent.Handle.Value > maxPreUnpackHandle)
                        {
                            return false;
                        }
                    }
                    catch { }
                }

                return true;
            }

            public override int SetAttributes(Drawable drawable, DrawableTraits traits)
            {
                int flags = base.SetAttributes(drawable, traits);
                if (traits != null && _brightnessPercent < 100)
                {
                    traits.Transparency = _cachedTransparency;
                }
                return flags;
            }
        }

        /// <summary>
        /// 获取当前设定的外部图形亮度百分比（15~100，默认 50%）
        /// </summary>
        public static int GetHostBrightnessPercent()
        {
            if (_brightnessPercent < 0)
            {
                _brightnessPercent = LoadSavedBrightness();
                UpdateCachedTransparency();
            }
            return _brightnessPercent;
        }

        /// <summary>
        /// 判断当前文档是否正处于“外部图形淡显生效中”状态
        /// </summary>
        public static bool IsFadeActiveForDocument(Document doc)
        {
            if (doc == null || doc.Database == null) return false;
            if (GetHostBrightnessPercent() >= 100) return false;

            lock (_syncLock)
            {
                return _activeDbMaxHandles.ContainsKey(doc.Database.UnmanagedObject);
            }
        }

        /// <summary>
        /// 设置外部图形亮度百分比（15~100），持久化记忆并立即刷新当前文档显示
        /// </summary>
        public static bool SetHostBrightnessPercent(Document doc, int percent, out string message)
        {
            int clamped = NormalizeBrightness(percent);
            _brightnessPercent = clamped;
            UpdateCachedTransparency();
            SaveBrightness(clamped);

            SyncWithDocument(doc, true);

            bool hasActive = (doc != null && doc.Database != null && XrefProxyEditEngine.HasActiveProxySession(doc.Database));
            if (clamped >= 100)
            {
                message = "外图亮度已设为 100%（原色显示，关闭淡显）。";
            }
            else if (hasActive)
            {
                message = string.Format("外图亮度已调整为 {0}%（参照以外主图已淡显）。", clamped);
            }
            else
            {
                message = string.Format("外图亮度已预设为 {0}%（下次点「解开底图」后自动生效）。", clamped);
            }
            return true;
        }

        /// <summary>
        /// 在常用外部图形亮度档位间循环切换：100% -> 70% -> 50% -> 30% -> 15%
        /// </summary>
        public static bool CycleHostBrightness(Document doc, out string message)
        {
            int cur = GetHostBrightnessPercent();
            int next;
            if (cur >= 95) next = 70;
            else if (cur >= 65) next = 50;
            else if (cur >= 45) next = 30;
            else if (cur >= 25) next = 15;
            else next = 100;

            return SetHostBrightnessPercent(doc, next, out message);
        }

        /// <summary>
        /// 同步当前文档的代理会话状态与 Overrule 挂载状态
        /// </summary>
        public static void SyncWithDocument(Document doc, bool forceRegen)
        {
            EnsureEventsHooked();
            int percent = GetHostBrightnessPercent();

            bool changed = false;
            if (doc != null && doc.Database != null && !doc.Database.IsDisposed)
            {
                Database db = doc.Database;
                IntPtr dbKey = db.UnmanagedObject;
                List<XrefProxySession> sessions = XrefProxyEditEngine.GetActiveSessionsSnapshot(db);

                lock (_syncLock)
                {
                    if (sessions != null && sessions.Count > 0)
                    {
                        long minMaxHandle = 0;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            long h = sessions[i].PostUnpackMaxHandle;
                            if (h > 0 && (minMaxHandle == 0 || h < minMaxHandle))
                            {
                                minMaxHandle = h;
                            }
                        }

                        long existing;
                        if (!_activeDbMaxHandles.TryGetValue(dbKey, out existing) || existing != minMaxHandle)
                        {
                            _activeDbMaxHandles[dbKey] = minMaxHandle;
                            changed = true;
                        }
                    }
                    else
                    {
                        if (_activeDbMaxHandles.Remove(dbKey))
                        {
                            changed = true;
                        }
                    }
                }
            }

            bool shouldEnableOverrule;
            lock (_syncLock)
            {
                shouldEnableOverrule = (_activeDbMaxHandles.Count > 0 && percent < 100);
            }

            bool stateToggled = UpdateOverruleRegistration(shouldEnableOverrule);

            if ((forceRegen || changed || stateToggled) && doc != null)
            {
                RefreshDocumentGraphics(doc);
            }
        }

        /// <summary>
        /// 供面板定时轮询调用的轻量同步（仅在状态变化时刷新）
        /// </summary>
        public static void SyncStateQuiet(Document doc)
        {
            SyncWithDocument(doc, false);
        }

        private static bool UpdateOverruleRegistration(bool enable)
        {
            try
            {
                if (enable)
                {
                    EnsureTransparencyDisplayEnabled();
                    if (!_overruleAdded)
                    {
                        if (_overrule == null)
                        {
                            _overrule = new HostEntityFadeOverrule();
                        }
                        Overrule.AddOverrule(RXObject.GetClass(typeof(Entity)), _overrule, false);
                        Overrule.Overruling = true;
                        _overruleAdded = true;
                        return true;
                    }
                }
                else
                {
                    bool removed = false;
                    if (_overruleAdded && _overrule != null)
                    {
                        try
                        {
                            Overrule.RemoveOverrule(RXObject.GetClass(typeof(Entity)), _overrule);
                        }
                        catch { }
                        _overruleAdded = false;
                        removed = true;
                    }
                    RestoreTransparencyDisplayIfNeeded();
                    return removed;
                }
            }
            catch { }
            return false;
        }

        private static void EnsureTransparencyDisplayEnabled()
        {
            try
            {
                object val = Application.GetSystemVariable("TRANSPARENCYDISPLAY");
                int cur = Convert.ToInt32(val);
                if (cur == 0)
                {
                    if (!_savedTransparencyDisplay.HasValue)
                    {
                        _savedTransparencyDisplay = 0;
                    }
                    Application.SetSystemVariable("TRANSPARENCYDISPLAY", (short)1);
                }
            }
            catch { }
        }

        private static void RestoreTransparencyDisplayIfNeeded()
        {
            try
            {
                if (_savedTransparencyDisplay.HasValue)
                {
                    Application.SetSystemVariable("TRANSPARENCYDISPLAY", (short)_savedTransparencyDisplay.Value);
                    _savedTransparencyDisplay = null;
                }
            }
            catch { }
        }

        private static void RefreshDocumentGraphics(Document doc)
        {
            if (doc == null) return;
            try
            {
                using (DocumentLock dl = doc.LockDocument())
                {
                    doc.Editor.Regen();
                }
            }
            catch
            {
                try { doc.Editor.UpdateScreen(); } catch { }
            }
            try { Application.UpdateScreen(); } catch { }
        }

        private static void EnsureEventsHooked()
        {
            if (_eventsHooked) return;
            try
            {
                Application.DocumentManager.DocumentActivated += delegate(object sender, DocumentCollectionEventArgs e)
                {
                    if (e != null && e.Document != null)
                    {
                        SyncStateQuiet(e.Document);
                    }
                };
                Application.DocumentManager.DocumentToBeDestroyed += delegate(object sender, DocumentCollectionEventArgs e)
                {
                    if (e != null && e.Document != null && e.Document.Database != null)
                    {
                        lock (_syncLock)
                        {
                            _activeDbMaxHandles.Remove(e.Document.Database.UnmanagedObject);
                        }
                        bool anyLeft;
                        lock (_syncLock)
                        {
                            anyLeft = (_activeDbMaxHandles.Count > 0 && GetHostBrightnessPercent() < 100);
                        }
                        UpdateOverruleRegistration(anyLeft);
                    }
                };
                _eventsHooked = true;
            }
            catch { }
        }

        private static void UpdateCachedTransparency()
        {
            int p = _brightnessPercent < 0 ? DefaultBrightnessPercent : _brightnessPercent;
            if (p >= 100)
            {
                _cachedTransparency = new Transparency(255);
                return;
            }
            int alpha = (int)Math.Round(255.0 * p / 100.0);
            if (alpha < 25) alpha = 25;
            if (alpha > 250) alpha = 250;
            _cachedTransparency = new Transparency((byte)alpha);
        }

        private static int NormalizeBrightness(int percent)
        {
            if (percent >= 95) return 100;
            if (percent >= 65) return 70;
            if (percent >= 45) return 50;
            if (percent >= 25) return 30;
            return 15;
        }

        private static string GetConfigFilePath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XY_Toolbox");
            return Path.Combine(dir, "xref_host_brightness.txt");
        }

        private static int LoadSavedBrightness()
        {
            try
            {
                string path = GetConfigFilePath();
                if (File.Exists(path))
                {
                    string txt = File.ReadAllText(path).Trim();
                    int val;
                    if (int.TryParse(txt, out val))
                    {
                        return NormalizeBrightness(val);
                    }
                }
            }
            catch { }
            return DefaultBrightnessPercent;
        }

        private static void SaveBrightness(int percent)
        {
            try
            {
                string path = GetConfigFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(path, percent.ToString());
            }
            catch { }
        }
    }
}
