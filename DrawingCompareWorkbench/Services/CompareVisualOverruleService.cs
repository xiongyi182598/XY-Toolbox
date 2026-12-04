using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using DrawingCompareWorkbench.Models;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using Viewport = Autodesk.AutoCAD.DatabaseServices.Viewport;

namespace DrawingCompareWorkbench.Services
{
    /// <summary>
    /// 对比视觉管线总控：
    /// 1. 将对比图以锁定 OverlayXref（「XY_对比参照」）挂载到模型空间，保持真实 OSNAP 捕捉与参照拷贝；
    /// 2. 1:1 同步对比图各层开关及各布局视口 VPFreeze，绝不篡改当前图原有图层/视口冻结状态；
    /// 3. DrawableOverrule 按 Handle 精确将当前图与 Xref 染色为 暗灰/红/绿/黄，并辅以轻量瞬态处理局部块内差异。
    /// </summary>
    public class CompareVisualOverruleService
    {
        public const string XREF_BLOCK_NAME = "XY_对比参照";
        public const string LAYER_REF_HOLDER = "XY_对比_参照底图";

        private const int CH_OLD = 101;
        private const int CH_NEW = 102;
        private const int CH_CROSS = 103;

        private class CompareDisplayOverrule : DrawableOverrule
        {
            private readonly CompareVisualOverruleService _svc;

            public CompareDisplayOverrule(CompareVisualOverruleService svc)
            {
                _svc = svc;
                SetCustomFilter();
            }

            public override bool IsApplicable(RXObject overruledSubject)
            {
                if (_svc == null || !_svc.IsOverruleActive) return false;
                Entity ent = overruledSubject as Entity;
                if (ent == null || ent.IsDisposed || ent.IsErased) return false;
                Database db = ent.Database;
                if (db == null) return false;
                if (ent is Viewport) return false;

                if (db == _svc.TargetDb)
                {
                    if (ent.ObjectId == _svc._mountedXrefRefId) return false;
                    string lyr = ent.Layer ?? "";
                    if (lyr.StartsWith("XY_对比_", StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                }

                if (_svc.RefXrefDb != null && db == _svc.RefXrefDb) return true;
                return _svc.ExtraXrefDbs.Contains(db);
            }

            public override int SetAttributes(Drawable drawable, DrawableTraits traits)
            {
                int flags = base.SetAttributes(drawable, traits);
                if (traits == null || _svc == null || !_svc.IsOverruleActive) return flags;

                Entity ent = drawable as Entity;
                if (ent == null) return flags;

                short oldAci, newAci, crossAci;
                GetSchemeColors(_svc.CurrentScheme, out oldAci, out newAci, out crossAci);

                long h = 0;
                try { h = ent.Handle.Value; } catch { }

                if (ent.Database == _svc.TargetDb)
                {
                    bool curDiff = _svc._curDiffHandles.Contains(h);
                    bool curCross = _svc._curCrossHandles.Contains(h);
                    if (curDiff)
                    {
                        short col = _svc._targetIsOldSide ? newAci : oldAci;
                        traits.Color = col;
                        traits.TrueColor = AciToHighlightRgb(col);
                        return flags;
                    }
                    if (curCross && _svc.ShowCrossLayer)
                    {
                        traits.Color = crossAci;
                        traits.TrueColor = AciToHighlightRgb(crossAci);
                        return flags;
                    }
                }
                else if (_svc.RefXrefDb != null && ent.Database == _svc.RefXrefDb)
                {
                    bool refDiff = _svc._refDiffHandles.Contains(h);
                    bool refCross = _svc._refCrossHandles.Contains(h);
                    if (refDiff)
                    {
                        short col = _svc._targetIsOldSide ? oldAci : newAci;
                        traits.Color = col;
                        traits.TrueColor = AciToHighlightRgb(col);
                        return flags;
                    }
                    if (refCross && _svc.ShowCrossLayer)
                    {
                        traits.Color = crossAci;
                        traits.TrueColor = AciToHighlightRgb(crossAci);
                        return flags;
                    }
                }

                // 未发生变更的底图（含当前图所有普通块、Xref、天正实体，以及对照Xref的重合部分）
                BackgroundDimMode mode = _svc.CurrentBgMode;
                if (mode == BackgroundDimMode.DimGray)
                {
                    traits.Color = 251;
                    traits.TrueColor = new EntityColor(95, 95, 95);
                }
                else if (mode == BackgroundDimMode.DeepGray)
                {
                    traits.Color = 250;
                    traits.TrueColor = new EntityColor(56, 56, 56);
                }
                return flags;
            }

            public override bool WorldDraw(Drawable drawable, WorldDraw wd)
            {
                if (_svc != null && _svc.IsOverruleActive)
                {
                    Entity ent = drawable as Entity;
                    if (ent != null)
                    {
                        long h = 0;
                        try { h = ent.Handle.Value; } catch { }

                        if (ent.Database == _svc.TargetDb)
                        {
                            bool isCurDiff = _svc._curDiffHandles.Contains(h);
                            if (isCurDiff)
                            {
                                bool vis = _svc._targetIsOldSide ? _svc.ShowNew : _svc.ShowOld;
                                if (!vis) return true;
                                return base.WorldDraw(drawable, wd);
                            }
                            if (_svc.CurrentBgMode == BackgroundDimMode.HiddenBg) return true;
                        }
                        else if (_svc.RefXrefDb != null && ent.Database == _svc.RefXrefDb)
                        {
                            if (!_svc.ShowReferenceUnderlay) return true;
                            bool isRefDiff = _svc._refDiffHandles.Contains(h);
                            if (isRefDiff)
                            {
                                bool vis = _svc._targetIsOldSide ? _svc.ShowOld : _svc.ShowNew;
                                if (!vis) return true;
                                return base.WorldDraw(drawable, wd);
                            }
                            if (_svc.CurrentBgMode == BackgroundDimMode.HiddenBg) return true;
                        }
                        else if (_svc.ExtraXrefDbs.Contains(ent.Database))
                        {
                            if (_svc.CurrentBgMode == BackgroundDimMode.HiddenBg) return true;
                        }
                    }
                }
                return base.WorldDraw(drawable, wd);
            }
        }

        private class TransientEntry
        {
            public Entity Ent;
            public IntegerCollection VpNums;
            public int Channel;
            public bool IsAdded;
        }

        private static CompareVisualOverruleService _instance;
        public static CompareVisualOverruleService Instance
        {
            get
            {
                if (_instance == null) _instance = new CompareVisualOverruleService();
                return _instance;
            }
        }

        private CompareDisplayOverrule _overrule;
        private bool _overruleRegistered;
        private bool _priorOverrulingFlag;

        private ObjectId _mountedXrefDefId = ObjectId.Null;
        private ObjectId _mountedXrefRefId = ObjectId.Null;
        private string _tempFileToDelete = "";

        private bool _targetIsOldSide = true;
        private HashSet<long> _curDiffHandles = new HashSet<long>();
        private HashSet<long> _curCrossHandles = new HashSet<long>();
        private HashSet<long> _refDiffHandles = new HashSet<long>();
        private HashSet<long> _refCrossHandles = new HashSet<long>();
        private readonly List<TransientEntry> _entries = new List<TransientEntry>();

        public bool IsOverruleActive { get; private set; }
        public Database TargetDb { get; private set; }
        public Database RefXrefDb { get; private set; }
        public HashSet<Database> ExtraXrefDbs { get; private set; }
        public BackgroundDimMode CurrentBgMode { get; private set; }
        public CompareColorScheme CurrentScheme { get; private set; }
        public bool ShowOld { get; private set; }
        public bool ShowNew { get; private set; }
        public bool ShowCrossLayer { get; private set; }
        public bool ShowReferenceUnderlay { get; private set; }

        private CompareVisualOverruleService()
        {
            ExtraXrefDbs = new HashSet<Database>();
            CurrentBgMode = BackgroundDimMode.DimGray;
            CurrentScheme = CompareColorScheme.RedOldGreenNew;
            ShowOld = true;
            ShowNew = true;
            ShowCrossLayer = true;
            ShowReferenceUnderlay = true;
        }

        public static void GetSchemeColors(
            CompareColorScheme scheme, out short oldAci, out short newAci, out short crossAci)
        {
            switch (scheme)
            {
                case CompareColorScheme.YellowOldBlueNew:
                    oldAci = 2;    // 黄
                    newAci = 140;  // 亮蓝
                    crossAci = 6;  // 品红
                    break;
                case CompareColorScheme.RedOldCyanNew:
                    oldAci = 1;    // 红
                    newAci = 4;    // 青
                    crossAci = 2;  // 黄
                    break;
                default:
                    oldAci = 1;    // 红
                    newAci = 3;    // 绿
                    crossAci = 2;  // 黄
                    break;
            }
        }

        private static EntityColor AciToHighlightRgb(short aci)
        {
            switch (aci)
            {
                case 1: return new EntityColor(255, 68, 68);
                case 2: return new EntityColor(255, 224, 48);
                case 3: return new EntityColor(56, 238, 112);
                case 4: return new EntityColor(42, 232, 250);
                case 6: return new EntityColor(244, 114, 240);
                case 140: return new EntityColor(96, 178, 255);
                default: return new EntityColor(255, 68, 68);
            }
        }

        public void ActivateSession(VisualOverlaySession session)
        {
            if (session == null || session.TargetDoc == null || session.SourceResult == null) return;
            DeactivateSession(false);

            Document doc = session.TargetDoc;
            Database db = doc.Database;
            CompareResult res = session.SourceResult;

            TargetDb = db;
            CurrentBgMode = session.BgDimMode;
            CurrentScheme = session.ColorScheme;
            ShowOld = session.ShowOld;
            ShowNew = session.ShowNew;
            ShowCrossLayer = session.ShowCrossLayer;
            ShowReferenceUnderlay = session.ShowReferenceUnderlay;

            _targetIsOldSide = res.TargetIsOldSide;
            _curDiffHandles = new HashSet<long>(res.CurDiffFullHandles);
            _curCrossHandles = new HashSet<long>(res.CurCrossLayerHandles);
            _refDiffHandles = new HashSet<long>(res.RefDiffFullHandles);
            _refCrossHandles = new HashSet<long>(res.RefCrossLayerHandles);

            // 1. 挂载对比图作为锁定、可捕捉、独立视口显隐的 OverlayXref 外部参照
            if (!string.IsNullOrEmpty(res.RefUnderlayPath) && File.Exists(res.RefUnderlayPath))
            {
                MountReferenceXrefAndSyncViewports(doc, res);
                session.MountedXrefDefId = _mountedXrefDefId;
                session.MountedXrefRefId = _mountedXrefRefId;
                session.TempRefFileToDelete = res.RefUnderlayIsTempFile ? res.RefUnderlayPath : "";
                _tempFileToDelete = session.TempRefFileToDelete;
            }

            // 2. 收集本图其余 Xref 数据库（使当前图自己的外部参照底图也能一并灰显）
            RefreshExtraXrefDatabases(db);

            // 3. 启动无损 Overrule 渲染 + 局部块差异瞬态辅助
            EnsureOverruleRegistered();
            IsOverruleActive = true;
            RebuildPartialTransients(session);

            try
            {
                doc.Editor.Regen();
                doc.Editor.UpdateScreen();
            }
            catch { }
        }

        private void MountReferenceXrefAndSyncViewports(Document doc, CompareResult res)
        {
            Database curDb = doc.Database;
            DetachExistingReferenceXref(doc);

            try
            {
                using (doc.LockDocument())
                {
                    ObjectId xrefDefId = curDb.OverlayXref(res.RefUnderlayPath, XREF_BLOCK_NAME);
                    _mountedXrefDefId = xrefDefId;

                    using (Transaction tr = curDb.TransactionManager.StartTransaction())
                    {
                        EnsureLockedLayer(curDb, tr, LAYER_REF_HOLDER, 251);
                        BlockTable bt = (BlockTable)tr.GetObject(curDb.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                        BlockReference xrefRef = new BlockReference(Point3d.Origin, xrefDefId);
                        xrefRef.Layer = LAYER_REF_HOLDER;
                        if (!res.RefInsertTransform.IsEqualTo(Matrix3d.Identity))
                        {
                            xrefRef.TransformBy(res.RefInsertTransform);
                        }
                        _mountedXrefRefId = ms.AppendEntity(xrefRef);
                        tr.AddNewlyCreatedDBObject(xrefRef, true);
                        tr.Commit();
                    }

                    curDb.ResolveXrefs(false, false);

                    using (Transaction tr2 = curDb.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord xrefBtr = tr2.GetObject(xrefDefId, OpenMode.ForRead) as BlockTableRecord;
                        if (xrefBtr != null)
                        {
                            RefXrefDb = xrefBtr.GetXrefDatabase(false);
                        }

                        // 同步对比图全局图层开关并全部锁定，保证可 OSNAP 捕捉同时防止误删误改
                        Dictionary<string, ObjectId> xrefLayerMap = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                        string prefix = XREF_BLOCK_NAME + "|";
                        LayerTable lt = (LayerTable)tr2.GetObject(curDb.LayerTableId, OpenMode.ForRead);
                        foreach (ObjectId lid in lt)
                        {
                            LayerTableRecord ltr = tr2.GetObject(lid, OpenMode.ForWrite) as LayerTableRecord;
                            if (ltr == null) continue;
                            string ln = ltr.Name ?? "";
                            if (!ln.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                            string origLayer = ln.Substring(prefix.Length);
                            xrefLayerMap[origLayer] = lid;
                            ltr.IsLocked = true;
                            if (res.RefHiddenLayers.Contains(origLayer))
                            {
                                ltr.IsOff = true;
                                if (!string.Equals(origLayer, "0", StringComparison.OrdinalIgnoreCase))
                                {
                                    ltr.IsFrozen = true;
                                }
                            }
                        }

                        // 保持两张图各自原有布局视口的显示隐藏：把对比图在各布局视口的 VPFreeze 同步到对应 Xref 视口层上
                        if (res.RefLayoutViewports != null && res.RefLayoutViewports.Count > 0 && xrefLayerMap.Count > 0)
                        {
                            DBDictionary layoutDict = tr2.GetObject(curDb.LayoutDictionaryId, OpenMode.ForRead) as DBDictionary;
                            if (layoutDict != null)
                            {
                                foreach (DBDictionaryEntry entry in layoutDict)
                                {
                                    Layout ly = tr2.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                                    if (ly == null || string.Equals(ly.LayoutName, "Model", StringComparison.OrdinalIgnoreCase)) continue;

                                    List<ViewportInfoSnapshot> refVpsInLy = FindRefViewportsForLayout(res.RefLayoutViewports, ly.LayoutName);
                                    if (refVpsInLy.Count == 0) continue;

                                    BlockTableRecord psBtr = tr2.GetObject(ly.BlockTableRecordId, OpenMode.ForRead) as BlockTableRecord;
                                    if (psBtr == null) continue;

                                    int vpIdx = 0;
                                    foreach (ObjectId eid in psBtr)
                                    {
                                        Viewport curVp = tr2.GetObject(eid, OpenMode.ForWrite) as Viewport;
                                        if (curVp == null || curVp.IsErased || curVp.Number <= 1) continue;

                                        ViewportInfoSnapshot matchedRefVp = MatchRefViewport(refVpsInLy, curVp, vpIdx++);
                                        if (matchedRefVp != null && matchedRefVp.FrozenLayers.Count > 0)
                                        {
                                            ObjectIdCollection freezeIds = new ObjectIdCollection();
                                            foreach (string fl in matchedRefVp.FrozenLayers)
                                            {
                                                ObjectId xLid;
                                                if (xrefLayerMap.TryGetValue(fl, out xLid)) freezeIds.Add(xLid);
                                            }
                                            if (freezeIds.Count > 0)
                                            {
                                                curVp.FreezeLayersInViewport(freezeIds.GetEnumerator());
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        tr2.Commit();
                    }
                }
            }
            catch
            {
                _mountedXrefDefId = ObjectId.Null;
                _mountedXrefRefId = ObjectId.Null;
                RefXrefDb = null;
            }
        }

        private static List<ViewportInfoSnapshot> FindRefViewportsForLayout(List<ViewportInfoSnapshot> all, string layoutName)
        {
            List<ViewportInfoSnapshot> res = new List<ViewportInfoSnapshot>();
            foreach (ViewportInfoSnapshot vp in all)
            {
                if (string.Equals(vp.LayoutName, layoutName, StringComparison.OrdinalIgnoreCase)) res.Add(vp);
            }
            return res;
        }

        private static ViewportInfoSnapshot MatchRefViewport(List<ViewportInfoSnapshot> cands, Viewport curVp, int fallbackIdx)
        {
            ViewportInfoSnapshot best = null;
            double bestDist = double.MaxValue;
            foreach (ViewportInfoSnapshot rv in cands)
            {
                double d = rv.PaperCenter.DistanceTo(curVp.CenterPoint);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = rv;
                }
            }
            if (best != null && bestDist < Math.Max(curVp.Width, curVp.Height) * 0.8) return best;
            return fallbackIdx < cands.Count ? cands[fallbackIdx] : null;
        }

        private void DetachExistingReferenceXref(Document doc)
        {
            if (doc == null) return;
            Database curDb = doc.Database;
            try
            {
                using (doc.LockDocument())
                {
                    ObjectId existingXref = ObjectId.Null;
                    using (Transaction tr = curDb.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tr.GetObject(curDb.BlockTableId, OpenMode.ForRead);
                        if (bt.Has(XREF_BLOCK_NAME))
                        {
                            BlockTableRecord btr = tr.GetObject(bt[XREF_BLOCK_NAME], OpenMode.ForRead) as BlockTableRecord;
                            if (btr != null && btr.IsFromExternalReference)
                            {
                                existingXref = btr.ObjectId;
                            }
                        }
                        tr.Commit();
                    }
                    if (!existingXref.IsNull)
                    {
                        curDb.DetachXref(existingXref);
                    }

                    using (Transaction tr2 = curDb.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)tr2.GetObject(curDb.LayerTableId, OpenMode.ForRead);
                        if (lt.Has(LAYER_REF_HOLDER))
                        {
                            ObjectId lid = lt[LAYER_REF_HOLDER];
                            if (curDb.Clayer != lid)
                            {
                                LayerTableRecord ltr = tr2.GetObject(lid, OpenMode.ForWrite) as LayerTableRecord;
                                if (ltr != null && !ltr.IsErased) ltr.Erase();
                            }
                        }
                        tr2.Commit();
                    }
                }
            }
            catch { }
            finally
            {
                _mountedXrefDefId = ObjectId.Null;
                _mountedXrefRefId = ObjectId.Null;
                RefXrefDb = null;
            }
        }

        public void UpdateDisplayStates(Document doc, VisualOverlaySession session)
        {
            if (session == null || !IsOverruleActive) return;
            CurrentBgMode = session.BgDimMode;
            CurrentScheme = session.ColorScheme;
            ShowOld = session.ShowOld;
            ShowNew = session.ShowNew;
            ShowCrossLayer = session.ShowCrossLayer;
            ShowReferenceUnderlay = session.ShowReferenceUnderlay;

            UpdateTransientColorsAndVisibility(session);
            try
            {
                if (doc != null)
                {
                    doc.Editor.Regen();
                    doc.Editor.UpdateScreen();
                }
            }
            catch { }
        }

        public void ApplyBlinkPreview(Document doc, bool showOnlyOld)
        {
            if (!IsOverruleActive || doc == null) return;
            ShowOld = showOnlyOld;
            ShowNew = !showOnlyOld;

            TransientManager tm = TransientManager.CurrentTransientManager;
            foreach (TransientEntry item in _entries)
            {
                bool vis = showOnlyOld ? (item.Channel == CH_OLD) : (item.Channel == CH_NEW);
                if (vis && !item.IsAdded)
                {
                    try { tm.AddTransient(item.Ent, TransientDrawingMode.DirectTopmost, item.Channel, item.VpNums); item.IsAdded = true; } catch { }
                }
                else if (!vis && item.IsAdded)
                {
                    try { tm.EraseTransient(item.Ent, item.VpNums); item.IsAdded = false; } catch { }
                }
            }

            try
            {
                doc.Editor.Regen();
                doc.Editor.UpdateScreen();
            }
            catch { }
        }

        public void DeactivateSession(bool regenScreen)
        {
            Document prevDoc = null;
            if (TargetDb != null)
            {
                try
                {
                    foreach (Document d in Application.DocumentManager)
                    {
                        if (d.Database == TargetDb) { prevDoc = d; break; }
                    }
                }
                catch { }
            }

            IsOverruleActive = false;
            EraseAllTransients();
            RemoveOverruleIfRegistered();

            if (prevDoc != null)
            {
                DetachExistingReferenceXref(prevDoc);
            }

            if (!string.IsNullOrEmpty(_tempFileToDelete) && File.Exists(_tempFileToDelete))
            {
                try { File.Delete(_tempFileToDelete); } catch { }
                _tempFileToDelete = "";
            }

            ExtraXrefDbs.Clear();
            _curDiffHandles.Clear();
            _curCrossHandles.Clear();
            _refDiffHandles.Clear();
            _refCrossHandles.Clear();
            TargetDb = null;

            if (regenScreen && prevDoc != null)
            {
                try
                {
                    prevDoc.Editor.Regen();
                    prevDoc.Editor.UpdateScreen();
                }
                catch { }
            }
        }

        private void EnsureOverruleRegistered()
        {
            if (_overruleRegistered) return;
            try
            {
                _priorOverrulingFlag = Overrule.Overruling;
                if (_overrule == null) _overrule = new CompareDisplayOverrule(this);
                Overrule.AddOverrule(RXObject.GetClass(typeof(Entity)), _overrule, true);
                Overrule.Overruling = true;
                _overruleRegistered = true;
            }
            catch { }
        }

        private void RemoveOverruleIfRegistered()
        {
            if (!_overruleRegistered || _overrule == null) return;
            try
            {
                Overrule.RemoveOverrule(RXObject.GetClass(typeof(Entity)), _overrule);
                Overrule.Overruling = _priorOverrulingFlag;
            }
            catch { }
            finally
            {
                _overruleRegistered = false;
            }
        }

        private void RefreshExtraXrefDatabases(Database db)
        {
            ExtraXrefDbs.Clear();
            if (db == null) return;
            try
            {
                XrefGraph xg = db.GetHostDwgXrefGraph(false);
                if (xg != null)
                {
                    for (int i = 0; i < xg.NumNodes; i++)
                    {
                        XrefGraphNode node = xg.GetXrefNode(i);
                        if (node != null && node.Database != null && node.Database != db && node.Database != RefXrefDb)
                        {
                            ExtraXrefDbs.Add(node.Database);
                        }
                    }
                }
            }
            catch { }
        }

        private static void EnsureLockedLayer(Database db, Transaction tr, string layerName, short colorIdx)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(layerName))
            {
                lt.UpgradeOpen();
                LayerTableRecord ltr = new LayerTableRecord();
                ltr.Name = layerName;
                ltr.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx);
                ltr.IsLocked = true;
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
            else
            {
                LayerTableRecord ltr = tr.GetObject(lt[layerName], OpenMode.ForWrite) as LayerTableRecord;
                if (ltr != null) ltr.IsLocked = true;
            }
        }

        private void EraseAllTransients()
        {
            TransientManager tm = TransientManager.CurrentTransientManager;
            foreach (TransientEntry item in _entries)
            {
                if (item.IsAdded)
                {
                    try { tm.EraseTransient(item.Ent, item.VpNums); } catch { }
                    item.IsAdded = false;
                }
                if (item.Ent != null)
                {
                    try { item.Ent.Dispose(); } catch { }
                }
            }
            _entries.Clear();
        }

        private void RebuildPartialTransients(VisualOverlaySession session)
        {
            EraseAllTransients();
            CompareResult res = session.SourceResult;
            Document doc = session.TargetDoc;
            if (res == null || doc == null) return;

            short oldAci, newAci, crossAci;
            GetSchemeColors(session.ColorScheme, out oldAci, out newAci, out crossAci);
            ObjectId textStyleId = doc.Database.Textstyle;

            BuildChannelGroup(res.OldTransientGeoms, res.OldTransientTexts, CH_OLD, oldAci, textStyleId);
            BuildChannelGroup(res.NewTransientGeoms, res.NewTransientTexts, CH_NEW, newAci, textStyleId);
            BuildChannelGroup(res.CrossTransientGeoms, null, CH_CROSS, crossAci, textStyleId);

            UpdateTransientColorsAndVisibility(session);
        }

        private void UpdateTransientColorsAndVisibility(VisualOverlaySession session)
        {
            short oldAci, newAci, crossAci;
            GetSchemeColors(session.ColorScheme, out oldAci, out newAci, out crossAci);
            TransientManager tm = TransientManager.CurrentTransientManager;

            foreach (TransientEntry item in _entries)
            {
                short col = oldAci;
                bool show = session.ShowOld;
                if (item.Channel == CH_NEW) { col = newAci; show = session.ShowNew; }
                else if (item.Channel == CH_CROSS) { col = crossAci; show = session.ShowCrossLayer; }

                try { item.Ent.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, col); } catch { }

                if (show && !item.IsAdded)
                {
                    try
                    {
                        tm.AddTransient(item.Ent, TransientDrawingMode.DirectTopmost, item.Channel, item.VpNums);
                        item.IsAdded = true;
                    }
                    catch { }
                }
                else if (!show && item.IsAdded)
                {
                    try
                    {
                        tm.EraseTransient(item.Ent, item.VpNums);
                        item.IsAdded = false;
                    }
                    catch { }
                }
                else if (show && item.IsAdded)
                {
                    try { tm.UpdateTransient(item.Ent, item.VpNums); } catch { }
                }
            }
        }

        private void BuildChannelGroup(
            List<VisualGeomPrim> geoms, List<VisualTextPrim> texts, int channel, short aciColor, ObjectId textStyleId)
        {
            AcadColor col = AcadColor.FromColorIndex(ColorMethod.ByAci, aciColor);

            if (geoms != null && geoms.Count > 0)
            {
                Dictionary<int, List<VisualGeomPrim>> byVp = new Dictionary<int, List<VisualGeomPrim>>();
                foreach (VisualGeomPrim g in geoms)
                {
                    List<VisualGeomPrim> bucket;
                    if (!byVp.TryGetValue(g.ViewportNumber, out bucket))
                    {
                        bucket = new List<VisualGeomPrim>();
                        byVp[g.ViewportNumber] = bucket;
                    }
                    bucket.Add(g);
                }

                foreach (KeyValuePair<int, List<VisualGeomPrim>> kv in byVp)
                {
                    IntegerCollection vpNums = kv.Key <= 0 ? new IntegerCollection() : new IntegerCollection(new int[] { kv.Key });
                    List<Entity> ents = BatchPrimitivesToEntities(kv.Value, col);
                    foreach (Entity e in ents)
                    {
                        _entries.Add(new TransientEntry { Ent = e, VpNums = vpNums, Channel = channel, IsAdded = false });
                    }
                }
            }

            if (texts != null && texts.Count > 0)
            {
                foreach (VisualTextPrim vt in texts)
                {
                    if (string.IsNullOrEmpty(vt.Content)) continue;
                    Entity te = CreateTransientTextEntity(vt, col, textStyleId);
                    if (te != null)
                    {
                        IntegerCollection vpNums = vt.ViewportNumber <= 0 ? new IntegerCollection() : new IntegerCollection(new int[] { vt.ViewportNumber });
                        _entries.Add(new TransientEntry { Ent = te, VpNums = vpNums, Channel = channel, IsAdded = false });
                    }
                }
            }
        }

        private static List<Entity> BatchPrimitivesToEntities(List<VisualGeomPrim> list, AcadColor col)
        {
            List<Entity> result = new List<Entity>();
            if (list == null || list.Count == 0) return result;

            Polyline curPl = null;
            Point2d curEnd = Point2d.Origin;
            int curVerts = 0;

            for (int i = 0; i < list.Count; i++)
            {
                VisualGeomPrim g = list[i];
                if (g.TypeTag == 2)
                {
                    FlushPolyline(curPl, col, result);
                    curPl = null;
                    curVerts = 0;
                    if (g.Radius > 1e-4)
                    {
                        Circle cir = new Circle(new Point3d(g.P0.X, g.P0.Y, 0), Vector3d.ZAxis, g.Radius);
                        cir.Color = col;
                        cir.LineWeight = LineWeight.LineWeight030;
                        result.Add(cir);
                    }
                    continue;
                }

                if (g.P0.GetDistanceTo(g.P1) <= 1e-5) continue;
                double bulge = g.TypeTag == 1 ? ComputeArcBulge(g.P0, g.Mid, g.P1) : 0.0;

                if (curPl != null && curVerts < 240 && curEnd.GetDistanceTo(g.P0) <= 1e-2)
                {
                    curPl.SetBulgeAt(curVerts - 1, bulge);
                    curPl.AddVertexAt(curVerts, g.P1, 0.0, 0.0, 0.0);
                    curEnd = g.P1;
                    curVerts++;
                }
                else
                {
                    FlushPolyline(curPl, col, result);
                    curPl = new Polyline(8);
                    curPl.AddVertexAt(0, g.P0, bulge, 0.0, 0.0);
                    curPl.AddVertexAt(1, g.P1, 0.0, 0.0, 0.0);
                    curEnd = g.P1;
                    curVerts = 2;
                }
            }

            FlushPolyline(curPl, col, result);
            return result;
        }

        private static void FlushPolyline(Polyline pl, AcadColor col, List<Entity> outList)
        {
            if (pl == null) return;
            pl.Color = col;
            pl.LineWeight = LineWeight.LineWeight030;
            outList.Add(pl);
        }

        private static double ComputeArcBulge(Point2d p0, Point2d mid, Point2d p1)
        {
            try
            {
                Point3d a = new Point3d(p0.X, p0.Y, 0);
                Point3d m = new Point3d(mid.X, mid.Y, 0);
                Point3d b = new Point3d(p1.X, p1.Y, 0);
                CircularArc3d arc = new CircularArc3d(a, m, b);
                Point3d c = arc.Center;

                double a0 = Math.Atan2(a.Y - c.Y, a.X - c.X);
                double am = Math.Atan2(m.Y - c.Y, m.X - c.X);
                double a1 = Math.Atan2(b.Y - c.Y, b.X - c.X);

                double dm = Wrap0To2Pi(am - a0);
                double d1 = Wrap0To2Pi(a1 - a0);
                return dm < d1 ? Math.Tan(d1 * 0.25) : -Math.Tan((Math.PI * 2.0 - d1) * 0.25);
            }
            catch { return 0.0; }
        }

        private static double Wrap0To2Pi(double ang)
        {
            double twoPi = Math.PI * 2.0;
            double r = ang % twoPi;
            if (r < 0) r += twoPi;
            return r;
        }

        private static Entity CreateTransientTextEntity(VisualTextPrim vt, AcadColor col, ObjectId textStyleId)
        {
            try
            {
                if (vt.IsMText)
                {
                    MText mt = new MText();
                    mt.Location = vt.Position;
                    mt.TextHeight = vt.Height > 0.1 ? vt.Height : 250.0;
                    mt.Rotation = vt.Rotation;
                    if (vt.BoxWidth > 1.0) mt.Width = vt.BoxWidth;
                    mt.TextStyleId = textStyleId;
                    mt.Contents = vt.Content;
                    mt.Color = col;
                    return mt;
                }
                else
                {
                    DBText dt = new DBText();
                    dt.Position = vt.Position;
                    dt.Height = vt.Height > 0.1 ? vt.Height : 250.0;
                    dt.Rotation = vt.Rotation;
                    dt.WidthFactor = vt.WidthFactor > 0.05 ? vt.WidthFactor : 1.0;
                    dt.TextStyleId = textStyleId;
                    dt.TextString = vt.Content;
                    dt.Color = col;
                    return dt;
                }
            }
            catch { return null; }
        }
    }
}
