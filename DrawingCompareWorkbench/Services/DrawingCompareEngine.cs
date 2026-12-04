using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using DrawingCompareWorkbench.Models;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using CompareOptions = DrawingCompareWorkbench.Models.CompareOptions;

namespace DrawingCompareWorkbench.Services
{
    public static class DrawingCompareEngine
    {
        public const string LAYER_CLOUD = "XY_对比_云线";
        public const string LAYER_ARCHIVE = "XY_对比_旧图归档";
        public const string LAYER_TABLE = "XY_对比_变更清单";

        public static VisualOverlaySession ActiveSession { get; set; }

        private class GeomPrimitive
        {
            public int TypeTag; // 0=Line, 1=Arc, 2=Circle
            public Point2d P0;
            public Point2d Mid;
            public Point2d P1;
            public double Radius;
            public string Layer;
            public int ColorIndex;
            public ObjectId RootId;
            public long RootHandle;
            public bool RootIsBlock;
            public string EntityTypeLabel;
            public Extents3d Bounds;
            public int ViewportNumber;
            public bool Matched;
            public byte DiffChannelTag; // 0=无, 1=同物异层
        }

        private class TextSnapshot
        {
            public string Content;
            public string RawContent;
            public Point3d Position;
            public Point3d RenderPos;
            public double Height;
            public double Rotation;
            public double WidthFactor;
            public bool IsMText;
            public double BoxWidth;
            public string Layer;
            public int ColorIndex;
            public ObjectId RootId;
            public long RootHandle;
            public bool RootIsBlock;
            public string EntityTypeLabel;
            public Extents3d Bounds;
            public int ViewportNumber;
            public bool Matched;
            public bool VisualDiff;
            public byte DiffChannelTag;
        }

        private class BlockAttrSnapshot
        {
            public string BlockName;
            public Point3d Position;
            public string Layer;
            public ObjectId RootId;
            public long RootHandle;
            public Extents3d Bounds;
            public Dictionary<string, string> Attrs;
            public bool Matched;
        }

        private class DrawingSnapshot
        {
            public List<GeomPrimitive> Geoms = new List<GeomPrimitive>();
            public List<TextSnapshot> Texts = new List<TextSnapshot>();
            public List<BlockAttrSnapshot> BlockAttrs = new List<BlockAttrSnapshot>();
            public List<ViewportInfoSnapshot> Viewports = new List<ViewportInfoSnapshot>();
            public List<ViewportInfoSnapshot> AllLayoutViewports = new List<ViewportInfoSnapshot>();
            public HashSet<string> GlobalHiddenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> BlockCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, double> LayerLengthsMm = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            public string ResolvedLayoutName = "Model";
        }

        // =====================================================================
        // 0. 布局枚举辅助
        // =====================================================================
        public static string GetActiveLayoutName(Database db)
        {
            if (db == null) return "Model";
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord curBtr = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                    if (curBtr != null && curBtr.IsLayout && !curBtr.LayoutId.IsNull)
                    {
                        Layout ly = tr.GetObject(curBtr.LayoutId, OpenMode.ForRead) as Layout;
                        if (ly != null) return ly.LayoutName ?? "Model";
                    }
                    tr.Commit();
                }
            }
            catch { }
            return "Model";
        }

        public static List<string> ListLayoutNames(Database db)
        {
            List<KeyValuePair<int, string>> ordered = new List<KeyValuePair<int, string>>();
            if (db == null) return new List<string>();
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary layoutDict = tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead) as DBDictionary;
                    if (layoutDict != null)
                    {
                        foreach (DBDictionaryEntry entry in layoutDict)
                        {
                            Layout ly = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                            if (ly == null) continue;
                            string name = ly.LayoutName ?? entry.Key;
                            if (string.Equals(name, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                            ordered.Add(new KeyValuePair<int, string>(ly.TabOrder, name));
                        }
                    }
                    tr.Commit();
                }
                ordered.Sort(delegate(KeyValuePair<int, string> a, KeyValuePair<int, string> b)
                {
                    return a.Key.CompareTo(b.Key);
                });
            }
            catch { }

            List<string> res = new List<string>();
            foreach (KeyValuePair<int, string> kv in ordered) res.Add(kv.Value);
            return res;
        }

        public static bool HasLayoutNamed(Database db, string layoutName)
        {
            if (db == null || string.IsNullOrEmpty(layoutName)) return false;
            List<string> list = ListLayoutNames(db);
            foreach (string s in list)
            {
                if (string.Equals(s, layoutName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // =====================================================================
        // 1. 主对比入口：严格遵循各自层开关与视口冻结，并准备 Xref 参照路径
        // =====================================================================
        public static CompareResult ExecuteCompare(Document doc, CompareOptions opts)
        {
            Stopwatch sw = Stopwatch.StartNew();
            CompareResult result = new CompareResult();
            if (doc == null || opts == null)
            {
                result.ErrorMessage = "无效的文档或对比配置。";
                return result;
            }

            result.ExecutedScope = opts.ScopeMode;
            result.TargetIsOldSide = opts.ExternalOrFirstIsOld;

            try
            {
                DrawingSnapshot oldSnap;
                DrawingSnapshot newSnap;
                DrawingSnapshot curSnapRef = null;
                DrawingSnapshot targetSnapRef = null;

                if (opts.ScopeMode == CompareScopeMode.SameDrawingRegion || opts.SourceMode == CompareSourceMode.SameDrawingRegion)
                {
                    if (!opts.RegionBoundsA.HasValue || !opts.RegionBoundsB.HasValue)
                    {
                        result.ErrorMessage = "请先在当前图中框选「旧版区域」和「新版区域」。";
                        return result;
                    }

                    Database curDb = doc.Database;
                    Matrix3d alignMat = opts.HasCustomAlignment
                        ? opts.AlignOldToNew
                        : ComputeRegionShiftMatrix(opts.RegionBoundsA.Value, opts.RegionBoundsB.Value, opts.ExternalOrFirstIsOld);

                    using (Transaction tr = curDb.TransactionManager.StartTransaction())
                    {
                        ObjectId targetSpaceId = curDb.CurrentSpaceId;
                        if (opts.ExternalOrFirstIsOld)
                        {
                            oldSnap = ExtractFromSpace(curDb, tr, targetSpaceId, opts, opts.RegionBoundsA, alignMat, 0, null, null);
                            newSnap = ExtractFromSpace(curDb, tr, targetSpaceId, opts, opts.RegionBoundsB, Matrix3d.Identity, 0, null, null);
                            targetSnapRef = oldSnap;
                            curSnapRef = newSnap;
                        }
                        else
                        {
                            oldSnap = ExtractFromSpace(curDb, tr, targetSpaceId, opts, opts.RegionBoundsB, alignMat, 0, null, null);
                            newSnap = ExtractFromSpace(curDb, tr, targetSpaceId, opts, opts.RegionBoundsA, Matrix3d.Identity, 0, null, null);
                            curSnapRef = oldSnap;
                            targetSnapRef = newSnap;
                        }
                        tr.Commit();
                    }
                    result.SourceSummaryText = "同图局部区域对比";
                }
                else
                {
                    bool hasOpenTarget = opts.OpenTargetDoc != null && !opts.OpenTargetDoc.IsDisposed && opts.OpenTargetDoc != doc;
                    if (!hasOpenTarget && (string.IsNullOrWhiteSpace(opts.ExternalDwgPath) || !File.Exists(opts.ExternalDwgPath)))
                    {
                        result.ErrorMessage = "请先选择要对比的已打开图纸或磁盘 DWG 文件。";
                        return result;
                    }

                    // 准备对比图文件供 OverlayXref 挂载（实现 OSNAP 捕捉与 1:1 视口冻结保留）
                    string refPath;
                    bool isTempRef;
                    PrepareReferenceDwgPath(opts, hasOpenTarget, out refPath, out isTempRef);
                    result.RefUnderlayPath = refPath;
                    result.RefUnderlayIsTempFile = isTempRef;

                    Database curDb = doc.Database;
                    string activeLayout = GetActiveLayoutName(curDb);
                    string desiredLayout = string.IsNullOrEmpty(opts.TargetLayoutName) ? activeLayout : opts.TargetLayoutName;
                    result.ExecutedLayoutName = desiredLayout;

                    curSnapRef = ExtractFromDatabaseByScope(curDb, desiredLayout, opts, true, Matrix3d.Identity);
                    Matrix3d targetXform = opts.HasCustomAlignment ? opts.AlignOldToNew : Matrix3d.Identity;
                    result.RefInsertTransform = targetXform;

                    if (hasOpenTarget && !isTempRef)
                    {
                        using (opts.OpenTargetDoc.LockDocument())
                        {
                            targetSnapRef = ExtractFromDatabaseByScope(opts.OpenTargetDoc.Database, desiredLayout, opts, false, targetXform);
                        }
                    }
                    else if (!string.IsNullOrEmpty(refPath) && File.Exists(refPath))
                    {
                        targetSnapRef = ReadExternalDwgSnapshot(refPath, desiredLayout, opts, targetXform);
                    }
                    else
                    {
                        targetSnapRef = new DrawingSnapshot();
                    }

                    result.RefHiddenLayers = new HashSet<string>(targetSnapRef.GlobalHiddenLayers, StringComparer.OrdinalIgnoreCase);
                    result.RefLayoutViewports = targetSnapRef.AllLayoutViewports;

                    if (opts.ExternalOrFirstIsOld)
                    {
                        oldSnap = targetSnapRef;
                        newSnap = curSnapRef;
                    }
                    else
                    {
                        oldSnap = curSnapRef;
                        newSnap = targetSnapRef;
                    }

                    string curFileLabel = Path.GetFileName(doc.Name ?? "当前图");
                    string tgtFileLabel = hasOpenTarget
                        ? Path.GetFileName(opts.OpenTargetDoc.Name ?? "已开图纸")
                        : Path.GetFileName(opts.ExternalDwgPath);
                    result.SourceSummaryText = string.Format("{0}[{1}] ⇄ {2}[{3}]",
                        curFileLabel, curSnapRef.ResolvedLayoutName, tgtFileLabel, targetSnapRef.ResolvedLayoutName);
                }

                int matchedTotal = 0;
                List<CompareDiffItem> rawItems = new List<CompareDiffItem>();
                RunAllMatchers(oldSnap, newSnap, opts, rawItems, out matchedTotal);

                // 若初始匹配率极低，自动基于文字锚点对齐对比图位置，并把偏移量同步至 Xref 插入变换
                int rawOldCnt = oldSnap.Geoms.Count + oldSnap.Texts.Count + oldSnap.BlockAttrs.Count;
                int rawNewCnt = newSnap.Geoms.Count + newSnap.Texts.Count + newSnap.BlockAttrs.Count;
                int minRaw = Math.Max(1, Math.Min(rawOldCnt, rawNewCnt));
                double rawMinRate = Math.Min(1.0, (double)matchedTotal / (double)minRaw);

                if (opts.AutoAlignIfLowMatch &&
                    !opts.HasCustomAlignment &&
                    opts.ScopeMode != CompareScopeMode.SameDrawingRegion &&
                    opts.ScopeMode != CompareScopeMode.LayoutPaperSpace &&
                    rawMinRate < 0.15 &&
                    oldSnap.Texts.Count >= 4 &&
                    newSnap.Texts.Count >= 4)
                {
                    Vector3d autoDelta;
                    if (TryComputeAutoOffsetShift(targetSnapRef, curSnapRef, opts, rawMinRate, out autoDelta))
                    {
                        ShiftSnapshotInPlace(targetSnapRef, autoDelta);
                        result.RefInsertTransform = Matrix3d.Displacement(autoDelta) * result.RefInsertTransform;

                        ResetSnapshotMatchFlags(oldSnap);
                        ResetSnapshotMatchFlags(newSnap);
                        rawItems.Clear();
                        matchedTotal = 0;
                        RunAllMatchers(oldSnap, newSnap, opts, rawItems, out matchedTotal);

                        result.AutoAlignedApplied = true;
                        result.AutoAlignDelta = autoDelta;
                        result.AlignmentNote = string.Format("自动对齐 Δ({0:0.#}, {1:0.#})", autoDelta.X, autoDelta.Y);
                    }
                }

                // 若一方为单楼层图而另一方为多楼层总图，自动收敛到两者重叠的有效楼层范围内比较
                if (opts.ClipLargerToOverlap && !opts.UseLocalRegion && opts.ScopeMode != CompareScopeMode.SameDrawingRegion)
                {
                    int cOld = oldSnap.Geoms.Count + oldSnap.Texts.Count;
                    int cNew = newSnap.Geoms.Count + newSnap.Texts.Count;
                    if (cOld > 150 && cNew > 150 && (cNew > cOld * 2.2 || cOld > cNew * 2.2))
                    {
                        bool clipped = cNew > cOld
                            ? TryClipLargerSnapshotToOverlap(oldSnap, newSnap, 3500.0)
                            : TryClipLargerSnapshotToOverlap(newSnap, oldSnap, 3500.0);
                        if (clipped)
                        {
                            ResetSnapshotMatchFlags(oldSnap);
                            ResetSnapshotMatchFlags(newSnap);
                            rawItems.Clear();
                            matchedTotal = 0;
                            RunAllMatchers(oldSnap, newSnap, opts, rawItems, out matchedTotal);
                            result.ClippedToOverlapApplied = true;
                        }
                    }
                }

                result.OldPrimitiveCount = oldSnap.Geoms.Count + oldSnap.Texts.Count + oldSnap.BlockAttrs.Count;
                result.NewPrimitiveCount = newSnap.Geoms.Count + newSnap.Texts.Count + newSnap.BlockAttrs.Count;

                if (opts.ScopeMode == CompareScopeMode.LayoutPaperSpace || opts.ScopeMode == CompareScopeMode.LayoutMergedWithViewports)
                {
                    MatchLayoutViewportsMeta(oldSnap.Viewports, newSnap.Viewports, rawItems);
                }

                for (int i = 0; i < rawItems.Count; i++)
                {
                    rawItems[i].Index = i + 1;
                }

                result.Items = rawItems;
                result.MatchedCount = matchedTotal;
                int maxBase = Math.Max(result.OldPrimitiveCount, result.NewPrimitiveCount);
                result.MatchRate = maxBase > 0 ? Math.Min(1.0, (double)matchedTotal / (double)maxBase) : 1.0;
                result.Clusters = BuildSpatialClusters(rawItems, opts.ClusterDistance);
                result.QuantitySummaries = BuildEngineeringQuantitySummary(oldSnap, newSnap);

                // 按“实体句柄直接 Overrule 染色” + “仅图块局部变更用瞬态”分拣可视化指令
                ClassifyVisualHandlesAndPartials(curSnapRef, targetSnapRef, opts, result);

                int oldEntCnt = 0, newEntCnt = 0, crossEntCnt = 0;
                foreach (CompareDiffItem it in rawItems)
                {
                    if (it.Kind == DiffKind.Removed) oldEntCnt++;
                    else if (it.Kind == DiffKind.Added) newEntCnt++;
                    else if (it.Kind == DiffKind.TextChanged) { oldEntCnt++; newEntCnt++; }
                    else if (it.Kind == DiffKind.CrossLayerSameGeom || it.Kind == DiffKind.StyleOrLayerChanged) crossEntCnt++;
                }
                result.OldDiffDisplayCount = oldEntCnt;
                result.NewDiffDisplayCount = newEntCnt;
                result.CrossDiffDisplayCount = crossEntCnt;

                if (rawItems.Count > 0)
                {
                    Extents3d allEx = rawItems[0].Bounds;
                    for (int i = 1; i < rawItems.Count; i++) allEx = UnionBounds(allEx, rawItems[i].Bounds);
                    result.OverallBounds = allEx;
                }
            }
            catch (Exception ex)
            {
                result.ErrorMessage = "图纸对比异常: " + ex.Message;
            }
            finally
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
            }
            return result;
        }

        private static void PrepareReferenceDwgPath(CompareOptions opts, bool hasOpenTarget, out string refPath, out bool isTempFile)
        {
            refPath = "";
            isTempFile = false;

            if (hasOpenTarget)
            {
                Document openDoc = opts.OpenTargetDoc;
                if (!string.IsNullOrEmpty(openDoc.Name) && File.Exists(openDoc.Name))
                {
                    refPath = openDoc.Name;
                    isTempFile = false;
                    return;
                }

                // 未保存过的新建窗口：Wblock 到临时 DWG，既保留内存改动又不影响原窗口状态
                try
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "xy_cmp_ref_" + Guid.NewGuid().ToString("N") + ".dwg");
                    using (openDoc.LockDocument())
                    using (Database wb = openDoc.Database.Wblock())
                    {
                        wb.SaveAs(tmp, DwgVersion.Current);
                    }
                    refPath = tmp;
                    isTempFile = true;
                }
                catch { }
            }
            else if (!string.IsNullOrEmpty(opts.ExternalDwgPath) && File.Exists(opts.ExternalDwgPath))
            {
                refPath = opts.ExternalDwgPath;
                isTempFile = false;
            }
        }

        private static void ClassifyVisualHandlesAndPartials(
            DrawingSnapshot curSnap, DrawingSnapshot targetSnap, CompareOptions opts, CompareResult result)
        {
            bool isSameRegion = opts.ScopeMode == CompareScopeMode.SameDrawingRegion || opts.SourceMode == CompareSourceMode.SameDrawingRegion;
            bool curIsOld = !opts.ExternalOrFirstIsOld;

            // 1. 当前图纸侧
            ClassifySingleSideHandles(
                curSnap,
                result.CurDiffFullHandles,
                result.CurCrossLayerHandles,
                curIsOld ? result.OldTransientGeoms : result.NewTransientGeoms,
                result.CrossTransientGeoms,
                curIsOld ? result.OldTransientTexts : result.NewTransientTexts,
                false);

            // 2. 对比图纸（Xref 参照）侧：如果是同图框选模式无 Xref，全走瞬态渲染；跨图模式走 Xref 句柄直接染色
            if (targetSnap != null)
            {
                bool refIsOld = opts.ExternalOrFirstIsOld;
                ClassifySingleSideHandles(
                    targetSnap,
                    isSameRegion ? null : result.RefDiffFullHandles,
                    isSameRegion ? null : result.RefCrossLayerHandles,
                    refIsOld ? result.OldTransientGeoms : result.NewTransientGeoms,
                    result.CrossTransientGeoms,
                    refIsOld ? result.OldTransientTexts : result.NewTransientTexts,
                    isSameRegion);
            }
        }

        private class HandleBucket
        {
            public bool IsBlock;
            public int MatchedNormalCount;
            public int CrossCount;
            public int UnmatchedCount;
            public List<GeomPrimitive> UnmatchedGeoms = new List<GeomPrimitive>();
            public List<GeomPrimitive> CrossGeoms = new List<GeomPrimitive>();
        }

        private static void ClassifySingleSideHandles(
            DrawingSnapshot snap,
            HashSet<long> fullDiffHandles,
            HashSet<long> fullCrossHandles,
            List<VisualGeomPrim> outTransientGeoms,
            List<VisualGeomPrim> outCrossGeoms,
            List<VisualTextPrim> outTransientTexts,
            bool forceAllToTransient)
        {
            Dictionary<long, HandleBucket> byHandle = new Dictionary<long, HandleBucket>();
            foreach (GeomPrimitive g in snap.Geoms)
            {
                HandleBucket hb;
                if (!byHandle.TryGetValue(g.RootHandle, out hb))
                {
                    hb = new HandleBucket { IsBlock = g.RootIsBlock };
                    byHandle[g.RootHandle] = hb;
                }
                if (!g.Matched)
                {
                    hb.UnmatchedCount++;
                    hb.UnmatchedGeoms.Add(g);
                }
                else if (g.DiffChannelTag == 1)
                {
                    hb.CrossCount++;
                    hb.CrossGeoms.Add(g);
                }
                else
                {
                    hb.MatchedNormalCount++;
                }
            }

            foreach (KeyValuePair<long, HandleBucket> kv in byHandle)
            {
                long h = kv.Key;
                HandleBucket hb = kv.Value;

                // 非图块的完整独立实体（直线/多段线/圆/弧）全部未匹配时，直接用 Overrule 染色原实体（0 瞬态，100% 精准）
                if (!forceAllToTransient && fullDiffHandles != null && h > 0 && !hb.IsBlock &&
                    hb.UnmatchedCount > 0 && hb.MatchedNormalCount == 0 && hb.CrossCount == 0)
                {
                    fullDiffHandles.Add(h);
                }
                else
                {
                    foreach (GeomPrimitive ug in hb.UnmatchedGeoms)
                    {
                        outTransientGeoms.Add(new VisualGeomPrim
                        {
                            TypeTag = ug.TypeTag,
                            P0 = ug.P0,
                            Mid = ug.Mid,
                            P1 = ug.P1,
                            Radius = ug.Radius,
                            ViewportNumber = ug.ViewportNumber
                        });
                    }
                }

                if (!forceAllToTransient && fullCrossHandles != null && h > 0 && !hb.IsBlock &&
                    hb.CrossCount > 0 && hb.MatchedNormalCount == 0 && hb.UnmatchedCount == 0)
                {
                    fullCrossHandles.Add(h);
                }
                else
                {
                    foreach (GeomPrimitive cg in hb.CrossGeoms)
                    {
                        outCrossGeoms.Add(new VisualGeomPrim
                        {
                            TypeTag = cg.TypeTag,
                            P0 = cg.P0,
                            Mid = cg.Mid,
                            P1 = cg.P1,
                            Radius = cg.Radius,
                            ViewportNumber = cg.ViewportNumber
                        });
                    }
                }
            }

            foreach (TextSnapshot ts in snap.Texts)
            {
                if (!ts.Matched || ts.VisualDiff)
                {
                    if (!forceAllToTransient && fullDiffHandles != null && ts.RootHandle > 0 && !ts.RootIsBlock)
                    {
                        fullDiffHandles.Add(ts.RootHandle);
                    }
                    else
                    {
                        outTransientTexts.Add(ToVisualText(ts));
                    }
                }
                else if (ts.DiffChannelTag == 1)
                {
                    if (!forceAllToTransient && fullCrossHandles != null && ts.RootHandle > 0 && !ts.RootIsBlock)
                    {
                        fullCrossHandles.Add(ts.RootHandle);
                    }
                }
            }
        }

        private static void RunAllMatchers(
            DrawingSnapshot oldSnap, DrawingSnapshot newSnap, CompareOptions opts, List<CompareDiffItem> outItems, out int matchedTotal)
        {
            matchedTotal = 0;
            matchedTotal += MatchGeometries(oldSnap.Geoms, newSnap.Geoms, opts, outItems);
            matchedTotal += MatchTexts(oldSnap.Texts, newSnap.Texts, opts, outItems);
            matchedTotal += MatchBlockAttrs(oldSnap.BlockAttrs, newSnap.BlockAttrs, opts, outItems);
        }

        // =====================================================================
        // 2. 空间与可见性抽取（严格遵守各自 Off / Frozen / VPFreeze 状态）
        // =====================================================================
        private static DrawingSnapshot ReadExternalDwgSnapshot(string dwgPath, string desiredLayout, CompareOptions opts, Matrix3d xform)
        {
            string tempCopy = null;
            Database extDb = new Database(false, true);
            try
            {
                try
                {
                    extDb.ReadDwgFile(dwgPath, FileOpenMode.OpenForReadAndAllShare, true, "");
                }
                catch
                {
                    tempCopy = Path.Combine(Path.GetTempPath(), "xy_cmp_r_" + Guid.NewGuid().ToString("N") + ".dwg");
                    File.Copy(dwgPath, tempCopy, true);
                    extDb.ReadDwgFile(tempCopy, FileOpenMode.OpenForReadAndAllShare, true, "");
                }
                return ExtractFromDatabaseByScope(extDb, desiredLayout, opts, false, xform);
            }
            finally
            {
                extDb.Dispose();
                if (!string.IsNullOrEmpty(tempCopy) && File.Exists(tempCopy))
                {
                    try { File.Delete(tempCopy); } catch { }
                }
            }
        }

        private static DrawingSnapshot ExtractFromDatabaseByScope(
            Database db, string desiredLayout, CompareOptions opts, bool isCurrentDb, Matrix3d xform)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                ObjectId msId = bt[BlockTableRecord.ModelSpace];

                // 提前收集全图所有非Model布局的视口列表与冻结层（挂载 Xref 时 1:1 保持所有布局视口原有显隐）
                List<ViewportInfoSnapshot> allLayoutVps = CollectAllLayoutViewports(db, tr);

                if (opts.ScopeMode == CompareScopeMode.LayoutPaperSpace ||
                    opts.ScopeMode == CompareScopeMode.LayoutMergedWithViewports)
                {
                    string resolvedName;
                    bool exactMatch;
                    ObjectId psId = ResolveLayoutPaperSpaceId(db, tr, desiredLayout, out resolvedName, out exactMatch);
                    if (psId.IsNull)
                    {
                        DrawingSnapshot fallbackMs = ExtractFromSpace(db, tr, msId, opts, null, xform, 0, null, null);
                        fallbackMs.AllLayoutViewports = allLayoutVps;
                        fallbackMs.ResolvedLayoutName = "模型(无布局)";
                        tr.Commit();
                        return fallbackMs;
                    }

                    DrawingSnapshot snap = ExtractFromSpace(db, tr, psId, opts, null, xform, 0, null, null);
                    snap.AllLayoutViewports = allLayoutVps;
                    snap.ResolvedLayoutName = exactMatch ? resolvedName : (resolvedName + "⚠");
                    CollectLayoutViewports(db, tr, psId, resolvedName, snap.Viewports);

                    if (!isCurrentDb && !exactMatch && snap.Viewports.Count == 0 && opts.ScopeMode == CompareScopeMode.LayoutMergedWithViewports)
                    {
                        DrawingSnapshot msDirect = ExtractFromSpace(db, tr, msId, opts, null, xform, 0, null, null);
                        msDirect.AllLayoutViewports = allLayoutVps;
                        msDirect.ResolvedLayoutName = "模型(无同名[" + desiredLayout + "])";
                        tr.Commit();
                        return msDirect;
                    }

                    if (opts.ScopeMode == CompareScopeMode.LayoutMergedWithViewports && snap.Viewports.Count > 0)
                    {
                        HashSet<long> seenModelHandles = new HashSet<long>();
                        foreach (ViewportInfoSnapshot vp in snap.Viewports)
                        {
                            if (!vp.IsOn) continue;
                            Extents3d? vpModelExt = vp.ModelApproxBounds;
                            DrawingSnapshot msSub = ExtractFromSpace(db, tr, msId, opts, vpModelExt, xform, vp.ViewportNumber, seenModelHandles, vp.FrozenLayers);
                            MergeSubSnapshot(snap, msSub);
                        }
                    }

                    tr.Commit();
                    return snap;
                }
                else
                {
                    Extents3d? regionFilter = null;
                    if (opts.UseLocalRegion && opts.RegionBoundsA.HasValue)
                    {
                        if (!isCurrentDb && !xform.IsEqualTo(Matrix3d.Identity))
                        {
                            regionFilter = TransformBoundsCorners(opts.RegionBoundsA.Value, xform.Inverse());
                        }
                        else
                        {
                            regionFilter = opts.RegionBoundsA;
                        }
                    }

                    DrawingSnapshot snap = ExtractFromSpace(db, tr, msId, opts, regionFilter, xform, 0, null, null);
                    snap.AllLayoutViewports = allLayoutVps;
                    snap.ResolvedLayoutName = opts.UseLocalRegion ? "模型·局部" : "模型";
                    tr.Commit();
                    return snap;
                }
            }
        }

        private static List<ViewportInfoSnapshot> CollectAllLayoutViewports(Database db, Transaction tr)
        {
            List<ViewportInfoSnapshot> all = new List<ViewportInfoSnapshot>();
            try
            {
                DBDictionary layoutDict = tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead) as DBDictionary;
                if (layoutDict == null) return all;
                foreach (DBDictionaryEntry entry in layoutDict)
                {
                    Layout ly = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                    if (ly == null || string.Equals(ly.LayoutName, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                    CollectLayoutViewports(db, tr, ly.BlockTableRecordId, ly.LayoutName, all);
                }
            }
            catch { }
            return all;
        }

        private static ObjectId ResolveLayoutPaperSpaceId(
            Database db, Transaction tr, string layoutName, out string resolvedName, out bool exactMatch)
        {
            resolvedName = "Model";
            exactMatch = false;
            try
            {
                DBDictionary layoutDict = tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead) as DBDictionary;
                if (layoutDict == null) return ObjectId.Null;

                ObjectId firstNonModel = ObjectId.Null;
                string firstName = "";
                foreach (DBDictionaryEntry entry in layoutDict)
                {
                    Layout ly = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                    if (ly == null) continue;
                    string ln = ly.LayoutName ?? entry.Key;
                    if (string.Equals(ln, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                    if (firstNonModel.IsNull)
                    {
                        firstNonModel = ly.BlockTableRecordId;
                        firstName = ln;
                    }
                    if (!string.IsNullOrEmpty(layoutName) &&
                        string.Equals(ln, layoutName, StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedName = ln;
                        exactMatch = true;
                        return ly.BlockTableRecordId;
                    }
                }
                if (!firstNonModel.IsNull) resolvedName = firstName;
                return firstNonModel;
            }
            catch { return ObjectId.Null; }
        }

        private static void CollectLayoutViewports(
            Database db, Transaction tr, ObjectId paperSpaceId, string layoutName, List<ViewportInfoSnapshot> targetList)
        {
            BlockTableRecord psBtr = tr.GetObject(paperSpaceId, OpenMode.ForRead) as BlockTableRecord;
            if (psBtr == null) return;

            foreach (ObjectId eid in psBtr)
            {
                Viewport vp = tr.GetObject(eid, OpenMode.ForRead) as Viewport;
                if (vp == null || vp.IsErased || vp.Number <= 1) continue;

                ViewportInfoSnapshot info = new ViewportInfoSnapshot();
                info.LayoutName = layoutName ?? "";
                info.ViewportNumber = vp.Number;
                info.PaperCenter = vp.CenterPoint;
                info.PaperWidth = vp.Width;
                info.PaperHeight = vp.Height;
                info.ModelViewCenter = vp.ViewCenter;
                info.ViewTarget = vp.ViewTarget;
                info.ViewDirection = vp.ViewDirection;
                info.CustomScale = vp.CustomScale > 1e-6 ? vp.CustomScale : 1.0;
                info.TwistAngle = vp.TwistAngle;
                info.IsOn = vp.On;

                try
                {
                    ObjectIdCollection frozenIds = vp.GetFrozenLayers();
                    if (frozenIds != null)
                    {
                        foreach (ObjectId lid in frozenIds)
                        {
                            LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                            if (ltr != null && !string.IsNullOrEmpty(ltr.Name))
                            {
                                info.FrozenLayers.Add(NormalizeXrefLayerName(ltr.Name));
                            }
                        }
                    }
                }
                catch { }

                try
                {
                    double modelHalfH = vp.ViewHeight > 1e-4
                        ? vp.ViewHeight * 0.52
                        : (vp.Height / Math.Max(vp.CustomScale, 1e-6)) * 0.52;
                    double aspect = vp.Height > 1e-4 ? (vp.Width / vp.Height) : 1.33;
                    double modelHalfW = modelHalfH * aspect;

                    double cosT = Math.Cos(-vp.TwistAngle);
                    double sinT = Math.Sin(-vp.TwistAngle);
                    double vx = vp.ViewCenter.X * cosT - vp.ViewCenter.Y * sinT;
                    double vy = vp.ViewCenter.X * sinT + vp.ViewCenter.Y * cosT;
                    double cx = vp.ViewTarget.X + vx;
                    double cy = vp.ViewTarget.Y + vy;

                    double halfDiagW = Math.Abs(modelHalfW * cosT) + Math.Abs(modelHalfH * sinT);
                    double halfDiagH = Math.Abs(modelHalfW * sinT) + Math.Abs(modelHalfH * cosT);
                    info.ModelApproxBounds = new Extents3d(
                        new Point3d(cx - halfDiagW, cy - halfDiagH, 0),
                        new Point3d(cx + halfDiagW, cy + halfDiagH, 0));
                }
                catch { }

                targetList.Add(info);
            }
        }

        private static void MergeSubSnapshot(DrawingSnapshot dst, DrawingSnapshot src)
        {
            dst.Geoms.AddRange(src.Geoms);
            dst.Texts.AddRange(src.Texts);
            dst.BlockAttrs.AddRange(src.BlockAttrs);
            foreach (string h in src.GlobalHiddenLayers) dst.GlobalHiddenLayers.Add(h);
            foreach (KeyValuePair<string, int> kv in src.BlockCounts)
            {
                int prev;
                dst.BlockCounts.TryGetValue(kv.Key, out prev);
                dst.BlockCounts[kv.Key] = prev + kv.Value;
            }
            foreach (KeyValuePair<string, double> kv in src.LayerLengthsMm)
            {
                double prev;
                dst.LayerLengthsMm.TryGetValue(kv.Key, out prev);
                dst.LayerLengthsMm[kv.Key] = prev + kv.Value;
            }
        }

        private static DrawingSnapshot ExtractFromSpace(
            Database db, Transaction tr, ObjectId spaceId, CompareOptions opts, Extents3d? regionFilter,
            Matrix3d xform, int vpNumber, HashSet<long> seenHandles, HashSet<string> vpFrozenLayers)
        {
            DrawingSnapshot snap = new DrawingSnapshot();
            BlockTableRecord btr = tr.GetObject(spaceId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null) return snap;

            Dictionary<string, int> layerColors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                {
                    LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                    if (ltr != null && !string.IsNullOrEmpty(ltr.Name))
                    {
                        string normName = NormalizeXrefLayerName(ltr.Name);
                        layerColors[ltr.Name] = ltr.Color.ColorIndex;
                        if (ltr.IsOff || ltr.IsFrozen)
                        {
                            snap.GlobalHiddenLayers.Add(normName);
                        }
                    }
                }
            }
            catch { }

            foreach (ObjectId entId in btr)
            {
                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (ent is Viewport) continue;
                if (seenHandles != null && seenHandles.Contains(ent.Handle.Value)) continue;

                string rawLyr = ent.Layer ?? "0";
                if (rawLyr.StartsWith("XY_对比_", StringComparison.OrdinalIgnoreCase)) continue;
                string normLyr = NormalizeXrefLayerName(rawLyr);

                // 严格保持两张图各自原有的关闭/冻结/视口冻结隐藏状态不变：不可见图层不参与对比！
                if (opts.OnlyCompareVisibleLayers)
                {
                    if (snap.GlobalHiddenLayers.Contains(normLyr)) continue;
                    if (vpFrozenLayers != null && vpFrozenLayers.Contains(normLyr)) continue;
                }

                if (opts.LayerFilter != null && opts.LayerFilter.Count > 0 && !opts.LayerFilter.Contains(normLyr)) continue;
                if (opts.IgnoreHatch && (ent is Hatch || ent is Solid)) continue;

                if (regionFilter.HasValue)
                {
                    try
                    {
                        Extents3d ex = ent.GeometricExtents;
                        if (!BoundsIntersectsXY(ex, regionFilter.Value, 1.0)) continue;
                    }
                    catch { }
                }

                if (seenHandles != null) seenHandles.Add(ent.Handle.Value);

                bool isBlkRoot = ent is BlockReference;
                CollectEntityRecursive(
                    ent, tr, ent.ObjectId, ent.Handle.Value, isBlkRoot,
                    normLyr, ResolveColorIndex(ent, rawLyr, layerColors),
                    xform, opts, snap, vpNumber, vpFrozenLayers, 0);
            }

            return snap;
        }

        private static int ResolveColorIndex(Entity ent, string effLayer, Dictionary<string, int> layerColors)
        {
            int ci = ent.ColorIndex;
            if (ci == 256 && !string.IsNullOrEmpty(effLayer) && layerColors.ContainsKey(effLayer))
            {
                return layerColors[effLayer];
            }
            return ci;
        }

        private static string NormalizeXrefLayerName(string layerName)
        {
            if (string.IsNullOrEmpty(layerName)) return "0";
            int pipe = layerName.LastIndexOf('|');
            if (pipe >= 0 && pipe + 1 < layerName.Length)
            {
                return layerName.Substring(pipe + 1);
            }
            return layerName;
        }

        private static void CollectEntityRecursive(
            Entity ent, Transaction tr, ObjectId rootId, long rootHandle, bool rootIsBlock, string inheritLayer, int inheritColor,
            Matrix3d xform, CompareOptions opts, DrawingSnapshot snap, int vpNumber, HashSet<string> vpFrozenLayers, int depth)
        {
            if (ent == null || depth > 6) return;

            string rawLayer = ent.Layer ?? "0";
            string normLayer = NormalizeXrefLayerName(rawLayer);
            string lyr = string.Equals(normLayer, "0", StringComparison.OrdinalIgnoreCase) ? inheritLayer : normLayer;
            int col = ent.ColorIndex == 0 ? inheritColor : (ent.ColorIndex == 256 ? inheritColor : ent.ColorIndex);

            // 块内或Xref子实体的图层若处于隐藏/冻结/视口冻结状态，同样不参与可见对比
            if (opts.OnlyCompareVisibleLayers && depth > 0 && !string.Equals(normLayer, "0", StringComparison.OrdinalIgnoreCase))
            {
                if (snap.GlobalHiddenLayers.Contains(normLayer)) return;
                if (vpFrozenLayers != null && vpFrozenLayers.Contains(normLayer)) return;
            }

            if (opts.IgnoreHatch && (ent is Hatch || ent is Solid)) return;

            // 1. 文字类
            DBText dbText = ent as DBText;
            if (dbText != null)
            {
                Point3d pos = (dbText.Justify == AttachmentPoint.BaseLeft ? dbText.Position : dbText.AlignmentPoint).TransformBy(xform);
                string txt = (dbText.TextString ?? "").Trim();
                if (!string.IsNullOrEmpty(txt))
                {
                    Extents3d b = SafeTransformedBounds(dbText, xform, pos);
                    double scaleX = Math.Max(0.01, xform.CoordinateSystem3d.Xaxis.Length);
                    Vector3d tDir = Vector3d.XAxis.RotateBy(dbText.Rotation, Vector3d.ZAxis).TransformBy(xform);
                    snap.Texts.Add(new TextSnapshot
                    {
                        Content = txt,
                        RawContent = txt,
                        Position = pos,
                        RenderPos = dbText.Position.TransformBy(xform),
                        Height = Math.Max(1.0, dbText.Height * scaleX),
                        Rotation = Math.Atan2(tDir.Y, tDir.X),
                        WidthFactor = dbText.WidthFactor > 0.05 ? dbText.WidthFactor : 1.0,
                        IsMText = false,
                        Layer = lyr,
                        ColorIndex = col,
                        RootId = rootId,
                        RootHandle = rootHandle,
                        RootIsBlock = rootIsBlock,
                        EntityTypeLabel = "单行文字",
                        Bounds = b,
                        ViewportNumber = vpNumber
                    });
                }
                return;
            }

            MText mText = ent as MText;
            if (mText != null)
            {
                Point3d pos = mText.Location.TransformBy(xform);
                string raw = (mText.Contents ?? "").Trim();
                string clean = opts.IgnoreTextStyleOnlyContent ? CleanMTextFormatting(raw) : raw;
                if (!string.IsNullOrEmpty(clean))
                {
                    Extents3d b = SafeTransformedBounds(mText, xform, pos);
                    double scaleX = Math.Max(0.01, xform.CoordinateSystem3d.Xaxis.Length);
                    Vector3d mDir = Vector3d.XAxis.RotateBy(mText.Rotation, Vector3d.ZAxis).TransformBy(xform);
                    snap.Texts.Add(new TextSnapshot
                    {
                        Content = clean,
                        RawContent = raw,
                        Position = pos,
                        RenderPos = pos,
                        Height = Math.Max(1.0, mText.TextHeight * scaleX),
                        Rotation = Math.Atan2(mDir.Y, mDir.X),
                        WidthFactor = 1.0,
                        IsMText = true,
                        BoxWidth = mText.Width * scaleX,
                        Layer = lyr,
                        ColorIndex = col,
                        RootId = rootId,
                        RootHandle = rootHandle,
                        RootIsBlock = rootIsBlock,
                        EntityTypeLabel = "多行文字",
                        Bounds = b,
                        ViewportNumber = vpNumber
                    });
                }
                return;
            }

            // 2. 块参照 / Xref 穿透
            BlockReference blk = ent as BlockReference;
            if (blk != null)
            {
                BlockTableRecord blkDef = null;
                bool isXref = false;
                try
                {
                    blkDef = tr.GetObject(blk.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (blkDef != null) isXref = blkDef.IsFromExternalReference || blkDef.IsFromOverlayReference;
                }
                catch { }

                if (isXref && !opts.IncludeXrefs) return;

                string bName = blkDef != null && !string.IsNullOrEmpty(blkDef.Name) ? blkDef.Name : (blk.Name ?? "BLOCK");
                if (string.Equals(bName, CompareVisualOverruleService.XREF_BLOCK_NAME, StringComparison.OrdinalIgnoreCase)) return;

                if (depth == 0 && !isXref && !bName.StartsWith("*"))
                {
                    int cnt;
                    snap.BlockCounts.TryGetValue(bName, out cnt);
                    snap.BlockCounts[bName] = cnt + 1;
                }

                if (blk.AttributeCollection != null && blk.AttributeCollection.Count > 0 && depth == 0)
                {
                    Dictionary<string, string> attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (ObjectId attId in blk.AttributeCollection)
                    {
                        AttributeReference ar = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                        if (ar != null && !ar.IsErased)
                        {
                            attrs[ar.Tag ?? ""] = (ar.TextString ?? "").Trim();
                        }
                    }
                    if (attrs.Count > 0)
                    {
                        Point3d bPos = blk.Position.TransformBy(xform);
                        Extents3d bEx = SafeTransformedBounds(blk, xform, bPos);
                        snap.BlockAttrs.Add(new BlockAttrSnapshot
                        {
                            BlockName = bName,
                            Position = bPos,
                            Layer = lyr,
                            RootId = rootId,
                            RootHandle = rootHandle,
                            Bounds = bEx,
                            Attrs = attrs
                        });
                    }
                }

                if (isXref && blkDef != null)
                {
                    try
                    {
                        Database xDb = blkDef.GetXrefDatabase(false);
                        if (xDb != null)
                        {
                            Matrix3d comb = xform * blk.BlockTransform;
                            using (Transaction xTr = xDb.TransactionManager.StartTransaction())
                            {
                                HashSet<string> xHidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                LayerTable xLt = (LayerTable)xTr.GetObject(xDb.LayerTableId, OpenMode.ForRead);
                                foreach (ObjectId xlid in xLt)
                                {
                                    LayerTableRecord xltr = xTr.GetObject(xlid, OpenMode.ForRead) as LayerTableRecord;
                                    if (xltr != null && (xltr.IsOff || xltr.IsFrozen)) xHidden.Add(NormalizeXrefLayerName(xltr.Name));
                                }

                                BlockTable xBt = (BlockTable)xTr.GetObject(xDb.BlockTableId, OpenMode.ForRead);
                                BlockTableRecord xMs = xTr.GetObject(xBt[BlockTableRecord.ModelSpace], OpenMode.ForRead) as BlockTableRecord;
                                if (xMs != null)
                                {
                                    foreach (ObjectId xEid in xMs)
                                    {
                                        Entity xEnt = xTr.GetObject(xEid, OpenMode.ForRead) as Entity;
                                        if (xEnt == null || xEnt.IsErased) continue;
                                        string xLyr = NormalizeXrefLayerName(xEnt.Layer);
                                        if (opts.OnlyCompareVisibleLayers &&
                                            (xHidden.Contains(xLyr) || snap.GlobalHiddenLayers.Contains(xLyr) || (vpFrozenLayers != null && vpFrozenLayers.Contains(xLyr))))
                                        {
                                            continue;
                                        }
                                        CollectEntityRecursive(xEnt, xTr, rootId, rootHandle, true, xLyr, col, comb, opts, snap, vpNumber, vpFrozenLayers, depth + 1);
                                    }
                                }
                                xTr.Commit();
                            }
                            return;
                        }
                    }
                    catch { }
                }

                if (opts.ExplodeBlocksAndTArch)
                {
                    using (DBObjectCollection exploded = new DBObjectCollection())
                    {
                        try
                        {
                            blk.Explode(exploded);
                            foreach (DBObject obj in exploded)
                            {
                                Entity sub = obj as Entity;
                                if (sub != null && !(sub is AttributeDefinition))
                                {
                                    CollectEntityRecursive(sub, tr, rootId, rootHandle, true, lyr, col, xform, opts, snap, vpNumber, vpFrozenLayers, depth + 1);
                                }
                                obj.Dispose();
                            }
                        }
                        catch { }
                    }
                }
                else
                {
                    Extents3d bEx = SafeTransformedBounds(blk, xform, blk.Position.TransformBy(xform));
                    AddBoxFallbackGeoms(bEx, lyr, col, rootId, rootHandle, true, "图块", vpNumber, snap);
                }
                return;
            }

            // 3. 基础曲线类
            Line line = ent as Line;
            if (line != null)
            {
                Point3d p0 = line.StartPoint.TransformBy(xform);
                Point3d p1 = line.EndPoint.TransformBy(xform);
                double len = p0.DistanceTo(p1);
                if (len > 1e-5)
                {
                    snap.Geoms.Add(MakeLinePrimitive(p0, p1, lyr, col, rootId, rootHandle, rootIsBlock, "直线", vpNumber));
                    AccumulateLayerLength(snap, lyr, len);
                }
                return;
            }

            Arc arc = ent as Arc;
            if (arc != null)
            {
                double midParam = (arc.StartParam + arc.EndParam) * 0.5;
                Point3d p0 = arc.StartPoint.TransformBy(xform);
                Point3d pm = arc.GetPointAtParameter(midParam).TransformBy(xform);
                Point3d p1 = arc.EndPoint.TransformBy(xform);
                snap.Geoms.Add(MakeArcPrimitive(p0, pm, p1, lyr, col, rootId, rootHandle, rootIsBlock, "圆弧", vpNumber));
                try { AccumulateLayerLength(snap, lyr, arc.Length * Math.Max(0.01, xform.CoordinateSystem3d.Xaxis.Length)); } catch { }
                return;
            }

            Circle circle = ent as Circle;
            if (circle != null)
            {
                Point3d c = circle.Center.TransformBy(xform);
                Point3d edge = (circle.Center + circle.Ecs.CoordinateSystem3d.Xaxis * circle.Radius).TransformBy(xform);
                double r = c.DistanceTo(edge);
                Extents3d ex = new Extents3d(new Point3d(c.X - r, c.Y - r, c.Z), new Point3d(c.X + r, c.Y + r, c.Z));
                snap.Geoms.Add(new GeomPrimitive
                {
                    TypeTag = 2,
                    P0 = new Point2d(c.X, c.Y),
                    Mid = new Point2d(c.X, c.Y),
                    P1 = new Point2d(c.X, c.Y),
                    Radius = r,
                    Layer = lyr,
                    ColorIndex = col,
                    RootId = rootId,
                    RootHandle = rootHandle,
                    RootIsBlock = rootIsBlock,
                    EntityTypeLabel = "圆",
                    Bounds = ex,
                    ViewportNumber = vpNumber
                });
                AccumulateLayerLength(snap, lyr, 2.0 * Math.PI * r);
                return;
            }

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                for (int i = 0; i < segCount; i++)
                {
                    SegmentType st = pl.GetSegmentType(i);
                    if (st == SegmentType.Line)
                    {
                        LineSegment3d ls = pl.GetLineSegmentAt(i);
                        Point3d p0 = ls.StartPoint.TransformBy(xform);
                        Point3d p1 = ls.EndPoint.TransformBy(xform);
                        double len = p0.DistanceTo(p1);
                        if (len > 1e-5)
                        {
                            snap.Geoms.Add(MakeLinePrimitive(p0, p1, lyr, col, rootId, rootHandle, rootIsBlock, "多段线", vpNumber));
                            AccumulateLayerLength(snap, lyr, len);
                        }
                    }
                    else if (st == SegmentType.Arc)
                    {
                        CircularArc3d ca = pl.GetArcSegmentAt(i);
                        Point3d p0 = ca.StartPoint.TransformBy(xform);
                        Point3d pm = pl.GetPointAtParameter(i + 0.5).TransformBy(xform);
                        Point3d p1 = ca.EndPoint.TransformBy(xform);
                        snap.Geoms.Add(MakeArcPrimitive(p0, pm, p1, lyr, col, rootId, rootHandle, rootIsBlock, "多段线弧", vpNumber));
                    }
                }
                return;
            }

            // 4. 标注类
            Dimension dim = ent as Dimension;
            if (dim != null)
            {
                string dimText = CleanMTextFormatting(dim.DimensionText ?? "");
                if (string.IsNullOrEmpty(dimText) || dimText == "<>")
                {
                    dimText = dim.Measurement.ToString("0.##", CultureInfo.InvariantCulture);
                }
                Point3d dp = dim.TextPosition.TransformBy(xform);
                snap.Texts.Add(new TextSnapshot
                {
                    Content = dimText,
                    RawContent = dim.DimensionText ?? dimText,
                    Position = dp,
                    RenderPos = dp,
                    Height = Math.Max(1.0, dim.Dimtxt * Math.Max(0.01, xform.CoordinateSystem3d.Xaxis.Length)),
                    WidthFactor = 1.0,
                    Layer = lyr,
                    ColorIndex = col,
                    RootId = rootId,
                    RootHandle = rootHandle,
                    RootIsBlock = rootIsBlock,
                    EntityTypeLabel = "尺寸标注",
                    Bounds = SafeTransformedBounds(dim, xform, dp),
                    ViewportNumber = vpNumber
                });
            }

            // 5. 其他曲线或天正代理实体穿透
            if (opts.ExplodeBlocksAndTArch && !(ent is Curve))
            {
                using (DBObjectCollection exploded = new DBObjectCollection())
                {
                    try
                    {
                        ent.Explode(exploded);
                        if (exploded.Count > 0)
                        {
                            foreach (DBObject obj in exploded)
                            {
                                Entity sub = obj as Entity;
                                if (sub != null)
                                {
                                    CollectEntityRecursive(sub, tr, rootId, rootHandle, true, lyr, col, xform, opts, snap, vpNumber, vpFrozenLayers, depth + 1);
                                }
                                obj.Dispose();
                            }
                            return;
                        }
                    }
                    catch { }
                }
            }

            Curve curve = ent as Curve;
            if (curve != null)
            {
                try
                {
                    double t0 = curve.StartParam;
                    double t1 = curve.EndParam;
                    int steps = 16;
                    Point3d prev = curve.GetPointAtParameter(t0).TransformBy(xform);
                    for (int i = 1; i <= steps; i++)
                    {
                        double t = t0 + (t1 - t0) * i / (double)steps;
                        Point3d cur = curve.GetPointAtParameter(t).TransformBy(xform);
                        double len = prev.DistanceTo(cur);
                        if (len > 1e-5)
                        {
                            snap.Geoms.Add(MakeLinePrimitive(prev, cur, lyr, col, rootId, rootHandle, rootIsBlock, ent is Spline ? "样条曲线" : "曲线", vpNumber));
                            AccumulateLayerLength(snap, lyr, len);
                        }
                        prev = cur;
                    }
                }
                catch { }
            }
        }

        private static void AccumulateLayerLength(DrawingSnapshot snap, string layer, double lenMm)
        {
            if (string.IsNullOrEmpty(layer) || lenMm <= 0) return;
            double cur;
            snap.LayerLengthsMm.TryGetValue(layer, out cur);
            snap.LayerLengthsMm[layer] = cur + lenMm;
        }

        private static void AddBoxFallbackGeoms(
            Extents3d ex, string lyr, int col, ObjectId rootId, long rootHandle, bool rootIsBlock, string label, int vpNumber, DrawingSnapshot snap)
        {
            Point3d p0 = new Point3d(ex.MinPoint.X, ex.MinPoint.Y, 0);
            Point3d p1 = new Point3d(ex.MaxPoint.X, ex.MinPoint.Y, 0);
            Point3d p2 = new Point3d(ex.MaxPoint.X, ex.MaxPoint.Y, 0);
            Point3d p3 = new Point3d(ex.MinPoint.X, ex.MaxPoint.Y, 0);
            snap.Geoms.Add(MakeLinePrimitive(p0, p1, lyr, col, rootId, rootHandle, rootIsBlock, label, vpNumber));
            snap.Geoms.Add(MakeLinePrimitive(p1, p2, lyr, col, rootId, rootHandle, rootIsBlock, label, vpNumber));
            snap.Geoms.Add(MakeLinePrimitive(p2, p3, lyr, col, rootId, rootHandle, rootIsBlock, label, vpNumber));
            snap.Geoms.Add(MakeLinePrimitive(p3, p0, lyr, col, rootId, rootHandle, rootIsBlock, label, vpNumber));
        }

        private static GeomPrimitive MakeLinePrimitive(
            Point3d p0, Point3d p1, string lyr, int col, ObjectId rootId, long rootHandle, bool rootIsBlock, string label, int vpNumber)
        {
            Point2d a = new Point2d(p0.X, p0.Y);
            Point2d b = new Point2d(p1.X, p1.Y);
            Point2d mid = new Point2d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
            Extents3d ex = new Extents3d(
                new Point3d(Math.Min(p0.X, p1.X), Math.Min(p0.Y, p1.Y), Math.Min(p0.Z, p1.Z)),
                new Point3d(Math.Max(p0.X, p1.X), Math.Max(p0.Y, p1.Y), Math.Max(p0.Z, p1.Z)));
            return new GeomPrimitive
            {
                TypeTag = 0,
                P0 = a,
                Mid = mid,
                P1 = b,
                Layer = lyr,
                ColorIndex = col,
                RootId = rootId,
                RootHandle = rootHandle,
                RootIsBlock = rootIsBlock,
                EntityTypeLabel = label,
                Bounds = ex,
                ViewportNumber = vpNumber
            };
        }

        private static GeomPrimitive MakeArcPrimitive(
            Point3d p0, Point3d pm, Point3d p1, string lyr, int col, ObjectId rootId, long rootHandle, bool rootIsBlock, string label, int vpNumber)
        {
            double minX = Math.Min(p0.X, Math.Min(pm.X, p1.X));
            double maxX = Math.Max(p0.X, Math.Max(pm.X, p1.X));
            double minY = Math.Min(p0.Y, Math.Min(pm.Y, p1.Y));
            double maxY = Math.Max(p0.Y, Math.Max(pm.Y, p1.Y));
            Extents3d ex = new Extents3d(new Point3d(minX, minY, 0), new Point3d(maxX, maxY, 0));
            return new GeomPrimitive
            {
                TypeTag = 1,
                P0 = new Point2d(p0.X, p0.Y),
                Mid = new Point2d(pm.X, pm.Y),
                P1 = new Point2d(p1.X, p1.Y),
                Layer = lyr,
                ColorIndex = col,
                RootId = rootId,
                RootHandle = rootHandle,
                RootIsBlock = rootIsBlock,
                EntityTypeLabel = label,
                Bounds = ex,
                ViewportNumber = vpNumber
            };
        }

        // =====================================================================
        // 3. 智能对齐 & 单层收敛裁剪
        // =====================================================================
        private static bool TryComputeAutoOffsetShift(
            DrawingSnapshot srcSnap, DrawingSnapshot dstSnap, CompareOptions opts, double baseRate, out Vector3d bestDelta)
        {
            bestDelta = new Vector3d(0, 0, 0);
            if (srcSnap == null || dstSnap == null) return false;

            Dictionary<string, List<Point3d>> newByText = new Dictionary<string, List<Point3d>>(StringComparer.Ordinal);
            foreach (TextSnapshot nt in dstSnap.Texts)
            {
                if (string.IsNullOrEmpty(nt.Content) || nt.Content.Length < 2) continue;
                List<Point3d> pts;
                if (!newByText.TryGetValue(nt.Content, out pts))
                {
                    pts = new List<Point3d>();
                    newByText[nt.Content] = pts;
                }
                pts.Add(nt.Position);
            }

            Dictionary<long, List<Vector2d>> votes = new Dictionary<long, List<Vector2d>>();
            const double binSize = 20.0;
            int rareCandidates = 0;

            foreach (TextSnapshot ot in srcSnap.Texts)
            {
                if (string.IsNullOrEmpty(ot.Content) || ot.Content.Length < 2) continue;
                List<Point3d> cands;
                if (!newByText.TryGetValue(ot.Content, out cands) || cands.Count > 6) continue;
                rareCandidates++;
                for (int k = 0; k < cands.Count; k++)
                {
                    double dx = cands[k].X - ot.Position.X;
                    double dy = cands[k].Y - ot.Position.Y;
                    long key = PackGridKey((long)Math.Round(dx / binSize), (long)Math.Round(dy / binSize));
                    List<Vector2d> bucket;
                    if (!votes.TryGetValue(key, out bucket))
                    {
                        bucket = new List<Vector2d>();
                        votes[key] = bucket;
                    }
                    bucket.Add(new Vector2d(dx, dy));
                }
            }

            if (votes.Count == 0) return false;
            List<Vector2d> topBucket = null;
            foreach (KeyValuePair<long, List<Vector2d>> kv in votes)
            {
                if (topBucket == null || kv.Value.Count > topBucket.Count) topBucket = kv.Value;
            }
            if (topBucket == null || topBucket.Count < Math.Max(4, rareCandidates / 12)) return false;

            double sumX = 0, sumY = 0;
            foreach (Vector2d v in topBucket) { sumX += v.X; sumY += v.Y; }
            double avgX = sumX / topBucket.Count;
            double avgY = sumY / topBucket.Count;
            if (Math.Abs(avgX) < 1e-2 && Math.Abs(avgY) < 1e-2) return false;

            if (srcSnap.Geoms.Count > 0 && dstSnap.Geoms.Count > 0)
            {
                double tol = Math.Max(opts.Tolerance, 0.5);
                double cell = Math.Max(tol * 6.0, 20.0);
                Dictionary<long, List<int>> newGrid = BuildGeomSpatialGrid(dstSnap.Geoms, cell);

                int step = Math.Max(1, srcSnap.Geoms.Count / 300);
                int checkedCnt = 0;
                int hitCnt = 0;
                for (int i = 0; i < srcSnap.Geoms.Count && checkedCnt < 300; i += step)
                {
                    GeomPrimitive og = srcSnap.Geoms[i];
                    checkedCnt++;
                    Point2d shiftedMid = new Point2d((og.P0.X + og.P1.X) * 0.5 + avgX, (og.P0.Y + og.P1.Y) * 0.5 + avgY);
                    long gx = (long)Math.Floor(shiftedMid.X / cell);
                    long gy = (long)Math.Floor(shiftedMid.Y / cell);
                    bool hit = false;
                    for (long ox = -1; ox <= 1 && !hit; ox++)
                    {
                        for (long oy = -1; oy <= 1 && !hit; oy++)
                        {
                            List<int> bucket;
                            if (!newGrid.TryGetValue(PackGridKey(gx + ox, gy + oy), out bucket)) continue;
                            for (int k = 0; k < bucket.Count; k++)
                            {
                                GeomPrimitive ng = dstSnap.Geoms[bucket[k]];
                                if (ng.TypeTag != og.TypeTag) continue;
                                Point2d sp0 = new Point2d(og.P0.X + avgX, og.P0.Y + avgY);
                                Point2d sp1 = new Point2d(og.P1.X + avgX, og.P1.Y + avgY);
                                double df = Math.Max(sp0.GetDistanceTo(ng.P0), sp1.GetDistanceTo(ng.P1));
                                double dr = Math.Max(sp0.GetDistanceTo(ng.P1), sp1.GetDistanceTo(ng.P0));
                                if (Math.Min(df, dr) <= Math.Max(tol, 2.0))
                                {
                                    hit = true;
                                    break;
                                }
                            }
                        }
                    }
                    if (hit) hitCnt++;
                }

                double sampleRate = checkedCnt > 0 ? (double)hitCnt / checkedCnt : 0.0;
                if (sampleRate < Math.Max(0.22, baseRate + 0.15)) return false;
            }

            bestDelta = new Vector3d(avgX, avgY, 0.0);
            return true;
        }

        private static bool TryClipLargerSnapshotToOverlap(DrawingSnapshot smaller, DrawingSnapshot larger, double margin)
        {
            if (smaller == null || larger == null || smaller.Geoms.Count == 0) return false;

            List<double> xs = new List<double>(smaller.Geoms.Count);
            List<double> ys = new List<double>(smaller.Geoms.Count);
            int step = Math.Max(1, smaller.Geoms.Count / 4000);
            for (int i = 0; i < smaller.Geoms.Count; i += step)
            {
                xs.Add((smaller.Geoms[i].P0.X + smaller.Geoms[i].P1.X) * 0.5);
                ys.Add((smaller.Geoms[i].P0.Y + smaller.Geoms[i].P1.Y) * 0.5);
            }
            if (xs.Count < 10) return false;
            xs.Sort();
            ys.Sort();
            int iLo = (int)(xs.Count * 0.01);
            int iHi = Math.Min(xs.Count - 1, (int)(xs.Count * 0.99));

            Extents3d coreBox = new Extents3d(
                new Point3d(xs[iLo] - margin, ys[iLo] - margin, 0),
                new Point3d(xs[iHi] + margin, ys[iHi] + margin, 0));

            List<GeomPrimitive> keptGeoms = new List<GeomPrimitive>();
            foreach (GeomPrimitive g in larger.Geoms)
            {
                if (BoundsIntersectsXY(g.Bounds, coreBox, 0.0)) keptGeoms.Add(g);
            }
            if (keptGeoms.Count < Math.Min(smaller.Geoms.Count * 0.15, 200)) return false;
            if (keptGeoms.Count >= larger.Geoms.Count * 0.85) return false;

            larger.Geoms.Clear();
            larger.Geoms.AddRange(keptGeoms);

            List<TextSnapshot> keptTexts = new List<TextSnapshot>();
            foreach (TextSnapshot t in larger.Texts)
            {
                if (BoundsIntersectsXY(t.Bounds, coreBox, 0.0)) keptTexts.Add(t);
            }
            larger.Texts.Clear();
            larger.Texts.AddRange(keptTexts);

            List<BlockAttrSnapshot> keptAttrs = new List<BlockAttrSnapshot>();
            foreach (BlockAttrSnapshot b in larger.BlockAttrs)
            {
                if (BoundsIntersectsXY(b.Bounds, coreBox, 0.0)) keptAttrs.Add(b);
            }
            larger.BlockAttrs.Clear();
            larger.BlockAttrs.AddRange(keptAttrs);

            larger.LayerLengthsMm.Clear();
            foreach (GeomPrimitive g in larger.Geoms)
            {
                double len = g.TypeTag == 2 ? (2.0 * Math.PI * g.Radius) : g.P0.GetDistanceTo(g.P1);
                AccumulateLayerLength(larger, g.Layer, len);
            }
            return true;
        }

        private static void ShiftSnapshotInPlace(DrawingSnapshot snap, Vector3d delta)
        {
            Vector2d d2 = new Vector2d(delta.X, delta.Y);
            foreach (GeomPrimitive g in snap.Geoms)
            {
                g.P0 = g.P0 + d2;
                g.Mid = g.Mid + d2;
                g.P1 = g.P1 + d2;
                g.Bounds = new Extents3d(g.Bounds.MinPoint + delta, g.Bounds.MaxPoint + delta);
            }
            foreach (TextSnapshot t in snap.Texts)
            {
                t.Position = t.Position + delta;
                t.RenderPos = t.RenderPos + delta;
                t.Bounds = new Extents3d(t.Bounds.MinPoint + delta, t.Bounds.MaxPoint + delta);
            }
            foreach (BlockAttrSnapshot b in snap.BlockAttrs)
            {
                b.Position = b.Position + delta;
                b.Bounds = new Extents3d(b.Bounds.MinPoint + delta, b.Bounds.MaxPoint + delta);
            }
        }

        private static void ResetSnapshotMatchFlags(DrawingSnapshot snap)
        {
            foreach (GeomPrimitive g in snap.Geoms) { g.Matched = false; g.DiffChannelTag = 0; }
            foreach (TextSnapshot t in snap.Texts) { t.Matched = false; t.VisualDiff = false; t.DiffChannelTag = 0; }
            foreach (BlockAttrSnapshot b in snap.BlockAttrs) b.Matched = false;
        }

        private static Dictionary<long, List<int>> BuildGeomSpatialGrid(List<GeomPrimitive> list, double cell)
        {
            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < list.Count; i++)
            {
                GeomPrimitive ng = list[i];
                double cx = (ng.P0.X + ng.P1.X) * 0.5;
                double cy = (ng.P0.Y + ng.P1.Y) * 0.5;
                long key = PackGridKey((long)Math.Floor(cx / cell), (long)Math.Floor(cy / cell));
                List<int> bucket;
                if (!grid.TryGetValue(key, out bucket))
                {
                    bucket = new List<int>();
                    grid[key] = bucket;
                }
                bucket.Add(i);
            }
            return grid;
        }

        // =====================================================================
        // 4. 几何、文字、同物异层与块属性比对
        // =====================================================================
        private static int MatchGeometries(List<GeomPrimitive> oldList, List<GeomPrimitive> newList, CompareOptions opts, List<CompareDiffItem> outItems)
        {
            double tol = Math.Max(opts.Tolerance, 0.01);
            double cell = Math.Max(tol * 6.0, 10.0);
            Dictionary<long, List<int>> grid = BuildGeomSpatialGrid(newList, cell);

            int matched = 0;
            for (int i = 0; i < oldList.Count; i++)
            {
                GeomPrimitive og = oldList[i];
                double cx = (og.P0.X + og.P1.X) * 0.5;
                double cy = (og.P0.Y + og.P1.Y) * 0.5;
                long gx = (long)Math.Floor(cx / cell);
                long gy = (long)Math.Floor(cy / cell);

                int bestIdx = -1;
                double bestScore = double.MaxValue;

                for (long dx = -1; dx <= 1; dx++)
                {
                    for (long dy = -1; dy <= 1; dy++)
                    {
                        List<int> bucket;
                        if (!grid.TryGetValue(PackGridKey(gx + dx, gy + dy), out bucket)) continue;
                        for (int k = 0; k < bucket.Count; k++)
                        {
                            int candIdx = bucket[k];
                            GeomPrimitive ng = newList[candIdx];
                            if (ng.Matched || ng.TypeTag != og.TypeTag) continue;

                            double score;
                            if (IsGeomMatch(og, ng, tol, out score) && score < bestScore)
                            {
                                bestScore = score;
                                bestIdx = candIdx;
                            }
                        }
                    }
                }

                if (bestIdx >= 0)
                {
                    GeomPrimitive matchNg = newList[bestIdx];
                    og.Matched = true;
                    matchNg.Matched = true;
                    matched++;

                    bool diffLayer = !string.Equals(og.Layer, matchNg.Layer, StringComparison.OrdinalIgnoreCase);
                    if (opts.DetectCrossLayerDiff && diffLayer)
                    {
                        og.DiffChannelTag = 1;
                        matchNg.DiffChannelTag = 1;
                        outItems.Add(new CompareDiffItem
                        {
                            Kind = DiffKind.CrossLayerSameGeom,
                            EntityType = matchNg.EntityTypeLabel,
                            Layer = matchNg.Layer,
                            OldLayer = og.Layer,
                            NewLayer = matchNg.Layer,
                            OldContent = og.Layer,
                            NewContent = matchNg.Layer,
                            Summary = string.Format("同物异层: [{0}] → [{1}]", og.Layer, matchNg.Layer),
                            OldEntityId = og.RootId,
                            NewEntityId = matchNg.RootId,
                            OldEntityHandle = og.RootHandle,
                            NewEntityHandle = matchNg.RootHandle,
                            Bounds = matchNg.Bounds,
                            CenterPoint = BoundsCenter(matchNg.Bounds)
                        });
                    }
                    else if (!opts.IgnoreLayerAndColor && (diffLayer || og.ColorIndex != matchNg.ColorIndex))
                    {
                        outItems.Add(new CompareDiffItem
                        {
                            Kind = DiffKind.StyleOrLayerChanged,
                            EntityType = matchNg.EntityTypeLabel,
                            Layer = matchNg.Layer,
                            OldLayer = og.Layer,
                            NewLayer = matchNg.Layer,
                            OldContent = string.Format("层:{0} 色:{1}", og.Layer, og.ColorIndex),
                            NewContent = string.Format("层:{0} 色:{1}", matchNg.Layer, matchNg.ColorIndex),
                            Summary = string.Format("图层/颜色变更: [{0}] → [{1}]", og.Layer, matchNg.Layer),
                            OldEntityId = og.RootId,
                            NewEntityId = matchNg.RootId,
                            OldEntityHandle = og.RootHandle,
                            NewEntityHandle = matchNg.RootHandle,
                            Bounds = matchNg.Bounds,
                            CenterPoint = BoundsCenter(matchNg.Bounds)
                        });
                    }
                }
            }

            AppendGroupedGeomDiffs(oldList, false, DiffKind.Removed, "删除", outItems);
            AppendGroupedGeomDiffs(newList, false, DiffKind.Added, "新增", outItems);
            return matched;
        }

        private static void AppendGroupedGeomDiffs(
            List<GeomPrimitive> list, bool matchedVal, DiffKind kind, string verb, List<CompareDiffItem> outItems)
        {
            Dictionary<long, List<GeomPrimitive>> byHandle = new Dictionary<long, List<GeomPrimitive>>();
            List<GeomPrimitive> orphans = new List<GeomPrimitive>();

            foreach (GeomPrimitive g in list)
            {
                if (g.Matched != matchedVal) continue;
                if (g.RootHandle == 0) orphans.Add(g);
                else
                {
                    List<GeomPrimitive> grp;
                    if (!byHandle.TryGetValue(g.RootHandle, out grp))
                    {
                        grp = new List<GeomPrimitive>();
                        byHandle[g.RootHandle] = grp;
                    }
                    grp.Add(g);
                }
            }

            foreach (KeyValuePair<long, List<GeomPrimitive>> kv in byHandle)
            {
                List<GeomPrimitive> grp = kv.Value;
                Extents3d ex = grp[0].Bounds;
                for (int i = 1; i < grp.Count; i++) ex = UnionBounds(ex, grp[i].Bounds);
                GeomPrimitive first = grp[0];
                string detail = grp.Count == 1
                    ? string.Format("{0}{1} (层: {2})", verb, first.EntityTypeLabel, first.Layer)
                    : string.Format("{0}{1} ({2}段, 层: {3})", verb, first.EntityTypeLabel, grp.Count, first.Layer);

                outItems.Add(new CompareDiffItem
                {
                    Kind = kind,
                    EntityType = first.EntityTypeLabel,
                    Layer = first.Layer,
                    OldLayer = kind == DiffKind.Removed ? first.Layer : "",
                    NewLayer = kind == DiffKind.Added ? first.Layer : "",
                    OldContent = kind == DiffKind.Removed ? detail : "",
                    NewContent = kind == DiffKind.Added ? detail : "",
                    Summary = detail,
                    OldEntityId = kind == DiffKind.Removed ? first.RootId : ObjectId.Null,
                    NewEntityId = kind == DiffKind.Added ? first.RootId : ObjectId.Null,
                    OldEntityHandle = kind == DiffKind.Removed ? first.RootHandle : 0,
                    NewEntityHandle = kind == DiffKind.Added ? first.RootHandle : 0,
                    Bounds = ex,
                    CenterPoint = BoundsCenter(ex)
                });
            }

            foreach (GeomPrimitive g in orphans)
            {
                string detail = string.Format("{0}{1} (层: {2})", verb, g.EntityTypeLabel, g.Layer);
                outItems.Add(new CompareDiffItem
                {
                    Kind = kind,
                    EntityType = g.EntityTypeLabel,
                    Layer = g.Layer,
                    OldLayer = kind == DiffKind.Removed ? g.Layer : "",
                    NewLayer = kind == DiffKind.Added ? g.Layer : "",
                    Summary = detail,
                    Bounds = g.Bounds,
                    CenterPoint = BoundsCenter(g.Bounds)
                });
            }
        }

        private static bool IsGeomMatch(GeomPrimitive a, GeomPrimitive b, double tol, out double score)
        {
            score = double.MaxValue;
            if (a.TypeTag == 2)
            {
                double dc = a.P0.GetDistanceTo(b.P0);
                double dr = Math.Abs(a.Radius - b.Radius);
                if (dc <= tol && dr <= tol)
                {
                    score = dc + dr;
                    return true;
                }
                return false;
            }

            double dFwd = Math.Max(a.P0.GetDistanceTo(b.P0), a.P1.GetDistanceTo(b.P1));
            double dRev = Math.Max(a.P0.GetDistanceTo(b.P1), a.P1.GetDistanceTo(b.P0));
            double endDist = Math.Min(dFwd, dRev);
            if (endDist > tol) return false;

            double midDist = a.Mid.GetDistanceTo(b.Mid);
            double midTol = a.TypeTag == 1 ? Math.Max(tol * 1.5, 0.5) : Math.Max(tol * 1.2, 0.5);
            if (midDist > midTol) return false;

            score = endDist + midDist;
            return true;
        }

        private static int MatchTexts(List<TextSnapshot> oldTexts, List<TextSnapshot> newTexts, CompareOptions opts, List<CompareDiffItem> outItems)
        {
            double tol = Math.Max(opts.Tolerance, 0.1);
            double exactTol = Math.Max(tol * 2.0, 2.0);
            int matched = 0;

            Dictionary<string, List<int>> byContent = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int j = 0; j < newTexts.Count; j++)
            {
                string key = newTexts[j].Content ?? "";
                List<int> bucket;
                if (!byContent.TryGetValue(key, out bucket))
                {
                    bucket = new List<int>();
                    byContent[key] = bucket;
                }
                bucket.Add(j);
            }

            foreach (TextSnapshot ot in oldTexts)
            {
                List<int> cands;
                if (!byContent.TryGetValue(ot.Content ?? "", out cands)) continue;
                for (int k = 0; k < cands.Count; k++)
                {
                    TextSnapshot nt = newTexts[cands[k]];
                    if (nt.Matched) continue;
                    if (ot.Position.DistanceTo(nt.Position) <= exactTol)
                    {
                        ot.Matched = true;
                        nt.Matched = true;
                        matched++;

                        if (opts.DetectCrossLayerDiff && !string.Equals(ot.Layer, nt.Layer, StringComparison.OrdinalIgnoreCase))
                        {
                            ot.DiffChannelTag = 1;
                            nt.DiffChannelTag = 1;
                            outItems.Add(new CompareDiffItem
                            {
                                Kind = DiffKind.CrossLayerSameGeom,
                                EntityType = nt.EntityTypeLabel,
                                Layer = nt.Layer,
                                OldLayer = ot.Layer,
                                NewLayer = nt.Layer,
                                OldContent = ot.Layer,
                                NewContent = nt.Layer,
                                Summary = string.Format("文字同物异层 \"{0}\": [{1}] → [{2}]", nt.Content, ot.Layer, nt.Layer),
                                OldEntityId = ot.RootId,
                                NewEntityId = nt.RootId,
                                OldEntityHandle = ot.RootHandle,
                                NewEntityHandle = nt.RootHandle,
                                Bounds = nt.Bounds,
                                CenterPoint = BoundsCenter(nt.Bounds)
                            });
                        }
                        break;
                    }
                }
            }

            double textPairRadius = Math.Max(tol * 40.0, 350.0);
            double gridCell = textPairRadius;
            Dictionary<long, List<int>> spatialNew = new Dictionary<long, List<int>>();
            for (int j = 0; j < newTexts.Count; j++)
            {
                TextSnapshot nt = newTexts[j];
                if (nt.Matched) continue;
                long gx = (long)Math.Floor(nt.Position.X / gridCell);
                long gy = (long)Math.Floor(nt.Position.Y / gridCell);
                long pk = PackGridKey(gx, gy);
                List<int> sb;
                if (!spatialNew.TryGetValue(pk, out sb))
                {
                    sb = new List<int>();
                    spatialNew[pk] = sb;
                }
                sb.Add(j);
            }

            foreach (TextSnapshot ot in oldTexts)
            {
                if (ot.Matched) continue;
                int bestIdx = -1;
                double bestDist = textPairRadius;

                long gx = (long)Math.Floor(ot.Position.X / gridCell);
                long gy = (long)Math.Floor(ot.Position.Y / gridCell);
                for (long dx = -1; dx <= 1; dx++)
                {
                    for (long dy = -1; dy <= 1; dy++)
                    {
                        List<int> sb;
                        if (!spatialNew.TryGetValue(PackGridKey(gx + dx, gy + dy), out sb)) continue;
                        for (int k = 0; k < sb.Count; k++)
                        {
                            int j = sb[k];
                            TextSnapshot nt = newTexts[j];
                            if (nt.Matched) continue;
                            double d = ot.Position.DistanceTo(nt.Position);
                            if (d <= bestDist || BoundsIntersectsXY(ot.Bounds, nt.Bounds, Math.Max(tol * 5.0, 20.0)))
                            {
                                if (d < bestDist)
                                {
                                    bestDist = d;
                                    bestIdx = j;
                                }
                            }
                        }
                    }
                }

                if (bestIdx >= 0)
                {
                    ot.Matched = true;
                    ot.VisualDiff = true;
                    TextSnapshot nt = newTexts[bestIdx];
                    nt.Matched = true;
                    nt.VisualDiff = true;
                    matched++;

                    Extents3d union = UnionBounds(ot.Bounds, nt.Bounds);
                    string summary = string.Equals(ot.Content, nt.Content, StringComparison.Ordinal)
                        ? string.Format("文字位置移动: \"{0}\" (偏移 {1:0.#})", nt.Content, ot.Position.DistanceTo(nt.Position))
                        : string.Format("文字变更: \"{0}\" → \"{1}\"", ot.Content, nt.Content);

                    outItems.Add(new CompareDiffItem
                    {
                        Kind = DiffKind.TextChanged,
                        EntityType = nt.EntityTypeLabel,
                        Layer = nt.Layer,
                        OldLayer = ot.Layer,
                        NewLayer = nt.Layer,
                        OldContent = ot.Content,
                        NewContent = nt.Content,
                        Summary = summary,
                        OldEntityId = ot.RootId,
                        NewEntityId = nt.RootId,
                        OldEntityHandle = ot.RootHandle,
                        NewEntityHandle = nt.RootHandle,
                        Bounds = union,
                        CenterPoint = BoundsCenter(union)
                    });
                }
            }

            foreach (TextSnapshot ot in oldTexts)
            {
                if (ot.Matched) continue;
                outItems.Add(new CompareDiffItem
                {
                    Kind = DiffKind.Removed,
                    EntityType = ot.EntityTypeLabel,
                    Layer = ot.Layer,
                    OldLayer = ot.Layer,
                    OldContent = ot.Content,
                    NewContent = "",
                    Summary = string.Format("删除{0}: \"{1}\"", ot.EntityTypeLabel, ot.Content),
                    OldEntityId = ot.RootId,
                    OldEntityHandle = ot.RootHandle,
                    Bounds = ot.Bounds,
                    CenterPoint = BoundsCenter(ot.Bounds)
                });
            }

            foreach (TextSnapshot nt in newTexts)
            {
                if (nt.Matched) continue;
                outItems.Add(new CompareDiffItem
                {
                    Kind = DiffKind.Added,
                    EntityType = nt.EntityTypeLabel,
                    Layer = nt.Layer,
                    NewLayer = nt.Layer,
                    OldContent = "",
                    NewContent = nt.Content,
                    Summary = string.Format("新增{0}: \"{1}\"", nt.EntityTypeLabel, nt.Content),
                    NewEntityId = nt.RootId,
                    NewEntityHandle = nt.RootHandle,
                    Bounds = nt.Bounds,
                    CenterPoint = BoundsCenter(nt.Bounds)
                });
            }

            return matched;
        }

        private static int MatchBlockAttrs(List<BlockAttrSnapshot> oldBlocks, List<BlockAttrSnapshot> newBlocks, CompareOptions opts, List<CompareDiffItem> outItems)
        {
            double radius = Math.Max(opts.Tolerance * 20.0, 200.0);
            int matched = 0;

            foreach (BlockAttrSnapshot ob in oldBlocks)
            {
                int bestIdx = -1;
                double bestDist = radius;
                for (int j = 0; j < newBlocks.Count; j++)
                {
                    BlockAttrSnapshot nb = newBlocks[j];
                    if (nb.Matched) continue;
                    double d = ob.Position.DistanceTo(nb.Position);
                    if (d <= bestDist && string.Equals(ob.BlockName, nb.BlockName, StringComparison.OrdinalIgnoreCase))
                    {
                        bestDist = d;
                        bestIdx = j;
                    }
                }

                if (bestIdx >= 0)
                {
                    ob.Matched = true;
                    BlockAttrSnapshot nb = newBlocks[bestIdx];
                    nb.Matched = true;
                    matched++;

                    List<string> diffs = new List<string>();
                    foreach (KeyValuePair<string, string> kv in ob.Attrs)
                    {
                        string newVal;
                        if (nb.Attrs.TryGetValue(kv.Key, out newVal) && !string.Equals(kv.Value, newVal, StringComparison.Ordinal))
                        {
                            diffs.Add(string.Format("{0}: \"{1}\"→\"{2}\"", kv.Key, kv.Value, newVal));
                        }
                    }

                    if (diffs.Count > 0)
                    {
                        outItems.Add(new CompareDiffItem
                        {
                            Kind = DiffKind.AttrChanged,
                            EntityType = "属性块",
                            Layer = nb.Layer,
                            OldLayer = ob.Layer,
                            NewLayer = nb.Layer,
                            OldContent = string.Join("; ", diffs.ToArray()),
                            NewContent = nb.BlockName,
                            Summary = string.Format("属性变更 [{0}]: {1}", nb.BlockName, string.Join("; ", diffs.ToArray())),
                            OldEntityId = ob.RootId,
                            NewEntityId = nb.RootId,
                            Bounds = nb.Bounds,
                            CenterPoint = BoundsCenter(nb.Bounds)
                        });
                    }
                }
            }

            return matched;
        }

        private static void MatchLayoutViewportsMeta(
            List<ViewportInfoSnapshot> oldVps, List<ViewportInfoSnapshot> newVps, List<CompareDiffItem> outItems)
        {
            foreach (ViewportInfoSnapshot ov in oldVps)
            {
                ViewportInfoSnapshot matchedNv = null;
                double bestDist = double.MaxValue;
                foreach (ViewportInfoSnapshot nv in newVps)
                {
                    double d = ov.PaperCenter.DistanceTo(nv.PaperCenter);
                    if (d < bestDist && d < Math.Max(ov.PaperWidth, ov.PaperHeight))
                    {
                        bestDist = d;
                        matchedNv = nv;
                    }
                }
                if (matchedNv != null && Math.Abs(ov.CustomScale - matchedNv.CustomScale) > 1e-4)
                {
                    outItems.Add(new CompareDiffItem
                    {
                        Kind = DiffKind.StyleOrLayerChanged,
                        EntityType = "布局视口",
                        Layer = "视口参数",
                        OldContent = string.Format("比例 1:{0:0.#}", 1.0 / ov.CustomScale),
                        NewContent = string.Format("比例 1:{0:0.#}", 1.0 / matchedNv.CustomScale),
                        Summary = string.Format("视口#{0}比例变更: {1:0.####} → {2:0.####}", matchedNv.ViewportNumber, ov.CustomScale, matchedNv.CustomScale),
                        Bounds = new Extents3d(
                            new Point3d(matchedNv.PaperCenter.X - matchedNv.PaperWidth * 0.5, matchedNv.PaperCenter.Y - matchedNv.PaperHeight * 0.5, 0),
                            new Point3d(matchedNv.PaperCenter.X + matchedNv.PaperWidth * 0.5, matchedNv.PaperCenter.Y + matchedNv.PaperHeight * 0.5, 0)),
                        CenterPoint = matchedNv.PaperCenter
                    });
                }
            }
        }

        private static List<BlockQuantitySummary> BuildEngineeringQuantitySummary(DrawingSnapshot oldSnap, DrawingSnapshot newSnap)
        {
            List<BlockQuantitySummary> list = new List<BlockQuantitySummary>();

            HashSet<string> allBlocks = new HashSet<string>(oldSnap.BlockCounts.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string k in newSnap.BlockCounts.Keys) allBlocks.Add(k);
            foreach (string bn in allBlocks)
            {
                int oc = 0, nc = 0;
                oldSnap.BlockCounts.TryGetValue(bn, out oc);
                newSnap.BlockCounts.TryGetValue(bn, out nc);
                if (oc != nc)
                {
                    list.Add(new BlockQuantitySummary { Name = bn, Category = "图块数量", OldCount = oc, NewCount = nc });
                }
            }

            HashSet<string> allLayers = new HashSet<string>(oldSnap.LayerLengthsMm.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string k in newSnap.LayerLengthsMm.Keys) allLayers.Add(k);
            foreach (string ln in allLayers)
            {
                double ol = 0, nl = 0;
                oldSnap.LayerLengthsMm.TryGetValue(ln, out ol);
                newSnap.LayerLengthsMm.TryGetValue(ln, out nl);
                double om = ol / 1000.0;
                double nm = nl / 1000.0;
                if (Math.Abs(nm - om) >= 0.05)
                {
                    list.Add(new BlockQuantitySummary { Name = ln, Category = "线长统计(m)", OldLengthM = om, NewLengthM = nm });
                }
            }

            list.Sort(delegate(BlockQuantitySummary a, BlockQuantitySummary b)
            {
                double da = Math.Abs(a.DeltaCount) * 100.0 + Math.Abs(a.DeltaLengthM);
                double db = Math.Abs(b.DeltaCount) * 100.0 + Math.Abs(b.DeltaLengthM);
                return db.CompareTo(da);
            });
            return list;
        }

        // =====================================================================
        // 5. 高效聚类
        // =====================================================================
        public static List<DiffCluster> BuildSpatialClusters(List<CompareDiffItem> items, double clusterDist)
        {
            List<DiffCluster> clusters = new List<DiffCluster>();
            if (items == null || items.Count == 0) return clusters;

            double pad = Math.Max(clusterDist, 50.0);
            double cell = pad;
            double maxBridgeSpan = Math.Max(pad * 30.0, 20000.0);
            int n = items.Count;
            bool[] visited = new bool[n];

            Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
            bool[] isMegaSpan = new bool[n];
            for (int i = 0; i < n; i++)
            {
                Extents3d b = items[i].Bounds;
                double bw = b.MaxPoint.X - b.MinPoint.X;
                double bh = b.MaxPoint.Y - b.MinPoint.Y;
                if (bw > maxBridgeSpan || bh > maxBridgeSpan) { isMegaSpan[i] = true; continue; }

                long x0 = (long)Math.Floor((b.MinPoint.X - pad) / cell);
                long x1 = (long)Math.Floor((b.MaxPoint.X + pad) / cell);
                long y0 = (long)Math.Floor((b.MinPoint.Y - pad) / cell);
                long y1 = (long)Math.Floor((b.MaxPoint.Y + pad) / cell);
                if ((x1 - x0) * (y1 - y0) > 64) { isMegaSpan[i] = true; continue; }

                for (long gx = x0; gx <= x1; gx++)
                {
                    for (long gy = y0; gy <= y1; gy++)
                    {
                        long pk = PackGridKey(gx, gy);
                        List<int> bucket;
                        if (!grid.TryGetValue(pk, out bucket))
                        {
                            bucket = new List<int>();
                            grid[pk] = bucket;
                        }
                        bucket.Add(i);
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                if (visited[i]) continue;
                visited[i] = true;

                DiffCluster cl = new DiffCluster { ClusterId = clusters.Count + 1 };
                Queue<int> q = new Queue<int>();
                q.Enqueue(i);
                Extents3d cBounds = items[i].Bounds;

                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    CompareDiffItem curItem = items[cur];
                    curItem.ClusterId = cl.ClusterId;
                    cl.Items.Add(curItem);
                    cBounds = UnionBounds(cBounds, curItem.Bounds);
                    if (isMegaSpan[cur]) continue;

                    Extents3d eb = curItem.Bounds;
                    long x0 = (long)Math.Floor((eb.MinPoint.X - pad) / cell);
                    long x1 = (long)Math.Floor((eb.MaxPoint.X + pad) / cell);
                    long y0 = (long)Math.Floor((eb.MinPoint.Y - pad) / cell);
                    long y1 = (long)Math.Floor((eb.MaxPoint.Y + pad) / cell);

                    for (long gx = x0; gx <= x1; gx++)
                    {
                        for (long gy = y0; gy <= y1; gy++)
                        {
                            List<int> bucket;
                            if (!grid.TryGetValue(PackGridKey(gx, gy), out bucket)) continue;
                            for (int k = 0; k < bucket.Count; k++)
                            {
                                int j = bucket[k];
                                if (visited[j]) continue;
                                if (BoundsIntersectsXY(eb, items[j].Bounds, pad))
                                {
                                    visited[j] = true;
                                    q.Enqueue(j);
                                }
                            }
                        }
                    }
                }

                double margin = Math.Max(80.0, Math.Min(300.0, pad * 0.25));
                cl.Bounds = new Extents3d(
                    new Point3d(cBounds.MinPoint.X - margin, cBounds.MinPoint.Y - margin, 0),
                    new Point3d(cBounds.MaxPoint.X + margin, cBounds.MaxPoint.Y + margin, 0));
                cl.SummaryText = string.Format("区域#{0}: 共{1}处变更 ({2})", cl.ClusterId, cl.Items.Count, cl.Items[0].Summary);
                clusters.Add(cl);
            }

            clusters.Sort(delegate(DiffCluster a, DiffCluster b)
            {
                double ay = (a.Bounds.MinPoint.Y + a.Bounds.MaxPoint.Y) * 0.5;
                double by = (b.Bounds.MinPoint.Y + b.Bounds.MaxPoint.Y) * 0.5;
                if (Math.Abs(ay - by) > pad * 2.0) return by.CompareTo(ay);
                double ax = (a.Bounds.MinPoint.X + a.Bounds.MaxPoint.X) * 0.5;
                double bx = (b.Bounds.MinPoint.X + b.Bounds.MaxPoint.X) * 0.5;
                return ax.CompareTo(bx);
            });
            for (int k = 0; k < clusters.Count; k++)
            {
                clusters[k].ClusterId = k + 1;
                foreach (CompareDiffItem it in clusters[k].Items) it.ClusterId = k + 1;
            }
            return clusters;
        }

        private static VisualTextPrim ToVisualText(TextSnapshot ts)
        {
            return new VisualTextPrim
            {
                Content = ts.Content,
                Position = ts.RenderPos,
                Height = ts.Height > 0.1 ? ts.Height : 250.0,
                Rotation = ts.Rotation,
                WidthFactor = ts.WidthFactor > 0.05 ? ts.WidthFactor : 1.0,
                IsMText = ts.IsMText,
                BoxWidth = ts.BoxWidth,
                ViewportNumber = ts.ViewportNumber
            };
        }

        // =====================================================================
        // 6. 可视化会话控制 + 拾取参照拷贝到当前图
        // =====================================================================
        public static VisualOverlaySession ApplyVisualOverlay(
            Document doc, CompareResult res, BackgroundDimMode bgMode, CompareColorScheme scheme,
            bool showOld, bool showNew, bool showCrossLayer, bool showReferenceUnderlay)
        {
            if (doc == null || res == null) return null;

            VisualOverlaySession session = ActiveSession;
            if (session == null || session.TargetDoc != doc || !session.IsActive)
            {
                if (session != null && session.IsActive) RestoreVisualOverlay(session, false);
                session = new VisualOverlaySession { TargetDoc = doc, IsActive = true };
                ActiveSession = session;
            }

            session.SourceResult = res;
            session.BgDimMode = bgMode;
            session.ColorScheme = scheme;
            session.ShowOld = showOld;
            session.ShowNew = showNew;
            session.ShowCrossLayer = showCrossLayer;
            session.ShowReferenceUnderlay = showReferenceUnderlay;

            CompareVisualOverruleService.Instance.ActivateSession(session);
            return session;
        }

        /// <summary>
        /// 从已挂载的对比图参照(XY_对比参照)中直接交互点选图块/线条/文字，按原图层完整克隆进当前图纸真实空间
        /// </summary>
        public static int PickAndCopyFromReferenceLoop(Document doc, VisualOverlaySession session)
        {
            if (doc == null || session == null || session.MountedXrefRefId.IsNull) return 0;
            Editor ed = doc.Editor;
            Database curDb = doc.Database;
            Database refXrefDb = CompareVisualOverruleService.Instance.RefXrefDb;
            if (refXrefDb == null) return 0;

            int copied = 0;
            while (true)
            {
                PromptNestedEntityOptions nOpt = new PromptNestedEntityOptions(
                    "\n[以对比图为参考拷贝] 请点选对比图里的图块/线条/文字 [回车或Esc返回]: ");
                nOpt.AllowNone = true;
                PromptNestedEntityResult nRes = ed.GetNestedEntity(nOpt);
                if (nRes.Status != PromptStatus.OK) break;

                try
                {
                    ObjectId[] containers = nRes.GetContainers();
                    ObjectId sourceEntityId = nRes.ObjectId;
                    Matrix3d copyXform = nRes.Transform;
                    bool copyWholeInnerBlock = false;

                    // 如果点击位置位于“参照内部子块”（containers 里除了最外层 XY_对比参照，还有内层子块），默认整块拷贝更符合工程直觉
                    if (containers != null && containers.Length >= 2)
                    {
                        ObjectId innerBlkId = containers[containers.Length - 2];
                        if (!innerBlkId.IsNull && innerBlkId.Database == refXrefDb)
                        {
                            sourceEntityId = innerBlkId;
                            copyWholeInnerBlock = true;
                        }
                    }

                    if (sourceEntityId.Database != refXrefDb)
                    {
                        ed.WriteMessage("\n⚠ 您点中的是当前图已有对象，请点选来自对比图参照(红线/灰底参照)的对象。\n");
                        continue;
                    }

                    using (doc.LockDocument())
                    {
                        string destLayerName = "0";
                        short destColorIdx = 7;

                        using (Transaction refTr = refXrefDb.TransactionManager.StartTransaction())
                        {
                            Entity srcEnt = refTr.GetObject(sourceEntityId, OpenMode.ForRead) as Entity;
                            if (srcEnt != null && !srcEnt.IsErased)
                            {
                                destLayerName = NormalizeXrefLayerName(srcEnt.Layer);
                                if (copyWholeInnerBlock)
                                {
                                    // 对内层子块取外层 XY_对比参照 块的插入变换即可，不要叠加子块自身局部坐标系
                                    using (Transaction cTr = curDb.TransactionManager.StartTransaction())
                                    {
                                        BlockReference outerXref = cTr.GetObject(session.MountedXrefRefId, OpenMode.ForRead) as BlockReference;
                                        copyXform = outerXref != null ? outerXref.BlockTransform : Matrix3d.Identity;
                                        cTr.Commit();
                                    }
                                }
                                else
                                {
                                    copyXform = nRes.Transform;
                                }

                                LayerTable rLt = (LayerTable)refTr.GetObject(refXrefDb.LayerTableId, OpenMode.ForRead);
                                if (rLt.Has(srcEnt.Layer ?? ""))
                                {
                                    LayerTableRecord rLtr = refTr.GetObject(rLt[srcEnt.Layer], OpenMode.ForRead) as LayerTableRecord;
                                    if (rLtr != null) destColorIdx = rLtr.Color.ColorIndex;
                                }
                            }
                            refTr.Commit();
                        }

                        ObjectIdCollection ids = new ObjectIdCollection();
                        ids.Add(sourceEntityId);
                        IdMapping mapping = new IdMapping();
                        BlockTableRecord targetSpace = null;

                        ObjectId destSpaceId;
                        using (Transaction tr = curDb.TransactionManager.StartTransaction())
                        {
                            EnsureLayer(curDb, tr, destLayerName, destColorIdx);
                            BlockTable bt = (BlockTable)tr.GetObject(curDb.BlockTableId, OpenMode.ForRead);
                            destSpaceId = curDb.TileMode ? bt[BlockTableRecord.ModelSpace] : curDb.CurrentSpaceId;
                            tr.Commit();
                        }

                        curDb.WblockCloneObjects(ids, destSpaceId, mapping, DuplicateRecordCloning.Ignore, false);

                        using (Transaction tr2 = curDb.TransactionManager.StartTransaction())
                        {
                            targetSpace = tr2.GetObject(destSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                            IdPair pair = mapping[sourceEntityId];
                            if (pair != null && pair.IsCloned && !pair.Value.IsNull)
                            {
                                Entity clonedEnt = tr2.GetObject(pair.Value, OpenMode.ForWrite) as Entity;
                                if (clonedEnt != null)
                                {
                                    if (!copyXform.IsEqualTo(Matrix3d.Identity))
                                    {
                                        clonedEnt.TransformBy(copyXform);
                                    }
                                    clonedEnt.Layer = destLayerName;
                                    copied++;
                                    ed.WriteMessage("\n✔ 已从对比图拷贝 [{0}] 至当前图图层 [{1}]。\n",
                                        clonedEnt.GetRXClass().DxfName, destLayerName);
                                }
                            }
                            tr2.Commit();
                        }
                    }
                }
                catch (Exception ex)
                {
                    ed.WriteMessage("\n⚠ 参照拷贝失败: " + ex.Message + "\n");
                }
            }
            return copied;
        }

        public static void RestoreVisualOverlay(VisualOverlaySession session, bool keepClouds)
        {
            if (session == null) return;
            try
            {
                CompareVisualOverruleService.Instance.DeactivateSession(true);
                if (!keepClouds && session.TargetDoc != null && session.PersistedCloudIds.Count > 0)
                {
                    ClearEntityList(session.TargetDoc, session.PersistedCloudIds);
                    session.PersistedCloudIds.Clear();
                    ClearCompareOverlayLayers(session.TargetDoc.Database, false);
                }
            }
            catch { }
            finally
            {
                session.IsActive = false;
                if (ActiveSession == session) ActiveSession = null;
            }
        }

        public static void RestoreAndClearActive(Document doc, bool keepClouds)
        {
            if (ActiveSession != null && ActiveSession.IsActive && (doc == null || ActiveSession.TargetDoc == doc))
            {
                RestoreVisualOverlay(ActiveSession, keepClouds);
            }
            else
            {
                CompareVisualOverruleService.Instance.DeactivateSession(true);
            }
            if (doc != null)
            {
                ClearCompareOverlayLayers(doc.Database, keepClouds);
            }
        }

        public static int GenerateOverlayClouds(Document doc, VisualOverlaySession session, IList<DiffCluster> clusters, bool withTagsAndNotes)
        {
            if (doc == null || clusters == null || clusters.Count == 0) return 0;
            if (session != null) ClearSessionClouds(doc, session);

            Database db = doc.Database;
            int count = 0;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(db, tr, LAYER_CLOUD, 1);
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                ObjectIdCollection cloudOrder = new ObjectIdCollection();

                foreach (DiffCluster cl in clusters)
                {
                    bool anySelected = false;
                    foreach (CompareDiffItem it in cl.Items)
                    {
                        if (it.Selected) { anySelected = true; break; }
                    }
                    if (!anySelected) continue;

                    Extents3d ex = cl.Bounds;
                    List<Point3d> cwCorners = new List<Point3d>
                    {
                        new Point3d(ex.MinPoint.X, ex.MaxPoint.Y, 0),
                        new Point3d(ex.MaxPoint.X, ex.MaxPoint.Y, 0),
                        new Point3d(ex.MaxPoint.X, ex.MinPoint.Y, 0),
                        new Point3d(ex.MinPoint.X, ex.MinPoint.Y, 0)
                    };

                    Polyline cloudPl = TryBuildViaXyyxEngine(cwCorners, count + 1)
                        ?? BuildFallbackZeroGapCloud(cwCorners);

                    if (cloudPl != null)
                    {
                        cloudPl.Layer = LAYER_CLOUD;
                        cloudPl.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256);
                        ObjectId cid = btr.AppendEntity(cloudPl);
                        tr.AddNewlyCreatedDBObject(cloudPl, true);
                        cloudOrder.Add(cid);
                        if (session != null) session.PersistedCloudIds.Add(cid);
                        count++;

                        if (withTagsAndNotes)
                        {
                            double h = Math.Max(40.0, Math.Min(350.0, (ex.MaxPoint.Y - ex.MinPoint.Y) * 0.10));
                            string tagTxt = string.Format("△{0} ({1}处变更)", cl.ClusterId, cl.Items.Count);
                            DBText label = new DBText();
                            label.Position = new Point3d(ex.MinPoint.X, ex.MaxPoint.Y + h * 0.5, 0);
                            label.Height = h;
                            label.TextString = tagTxt;
                            label.Layer = LAYER_CLOUD;
                            label.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256);
                            ObjectId tid = btr.AppendEntity(label);
                            tr.AddNewlyCreatedDBObject(label, true);
                            cloudOrder.Add(tid);
                            if (session != null) session.PersistedCloudIds.Add(tid);
                        }
                    }
                }

                if (cloudOrder.Count > 0)
                {
                    try
                    {
                        DrawOrderTable dot = (DrawOrderTable)tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite);
                        dot.MoveToTop(cloudOrder);
                    }
                    catch { }
                }
                tr.Commit();
            }

            if (session != null) session.ShowClouds = true;
            try { doc.Editor.Regen(); doc.Editor.UpdateScreen(); } catch { }
            return count;
        }

        public static void ClearSessionClouds(Document doc, VisualOverlaySession session)
        {
            if (doc == null || session == null) return;
            ClearEntityList(doc, session.PersistedCloudIds);
            session.PersistedCloudIds.Clear();
            session.ShowClouds = false;
            try { doc.Editor.Regen(); doc.Editor.UpdateScreen(); } catch { }
        }

        private static void ClearEntityList(Document doc, List<ObjectId> ids)
        {
            if (doc == null || ids == null || ids.Count == 0) return;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || id.IsErased) continue;
                    try
                    {
                        DBObject obj = tr.GetObject(id, OpenMode.ForWrite);
                        if (obj != null && !obj.IsErased) obj.Erase();
                    }
                    catch { }
                }
                tr.Commit();
            }
        }

        public static void ClearCompareOverlayLayers(Database db, bool keepClouds)
        {
            if (db == null) return;
            HashSet<string> targetLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "XY_对比_旧版红", "XY_对比_新版绿", "XY_对比_旧图删除", "XY_对比_新版新增", "XY_对比_变更高亮", LAYER_TABLE
            };
            if (!keepClouds) targetLayers.Add(LAYER_CLOUD);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr == null || !btr.IsLayout) continue;
                    foreach (ObjectId id in btr)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent != null && !ent.IsErased && targetLayers.Contains(ent.Layer ?? ""))
                        {
                            ent.UpgradeOpen();
                            ent.Erase();
                        }
                    }
                }
                tr.Commit();
            }
        }

        private static Polyline TryBuildViaXyyxEngine(List<Point3d> cwCorners, int seed)
        {
            try
            {
                Type storeType = null;
                Type engineType = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (storeType == null) storeType = asm.GetType("XY_LinetypeMaker.CloudWaveConfigStore", false);
                    if (engineType == null) engineType = asm.GetType("XY_LinetypeMaker.CloudWaveGeometryEngine", false);
                }
                if (storeType == null || engineType == null) return null;

                MethodInfo mLoad = storeType.GetMethod("Load", BindingFlags.Public | BindingFlags.Static);
                MethodInfo mBuild = engineType.GetMethod("BuildPolylinePathCloud", BindingFlags.Public | BindingFlags.Static);
                if (mLoad == null || mBuild == null) return null;

                object cfg = mLoad.Invoke(null, null);
                object plObj = mBuild.Invoke(null, new object[] { cwCorners, true, cfg, seed });
                return plObj as Polyline;
            }
            catch { return null; }
        }

        private static Polyline BuildFallbackZeroGapCloud(List<Point3d> cwCorners)
        {
            using (Polyline basePl = new Polyline(cwCorners.Count))
            {
                for (int i = 0; i < cwCorners.Count; i++) basePl.AddVertexAt(i, new Point2d(cwCorners[i].X, cwCorners[i].Y), 0, 0, 0);
                basePl.Closed = true;
                double perim = basePl.Length;
                if (perim <= 1e-4) return null;

                int segs = 28;
                double dEnd = basePl.GetDistanceAtParameter(basePl.EndParam);
                Polyline outPl = new Polyline(segs);
                for (int i = 0; i < segs; i++)
                {
                    double dist = dEnd * (i / (double)segs);
                    if (dist >= dEnd) dist = dEnd - 1e-6;
                    Point3d pt = i == 0 ? basePl.StartPoint : basePl.GetPointAtDist(dist);
                    outPl.AddVertexAt(i, new Point2d(pt.X, pt.Y), -0.75, 0, 0);
                }
                outPl.Closed = true;
                return outPl;
            }
        }

        public static int SyncSelectedDiffsToCurrentDrawing(
            Document doc, CompareOptions opts, IList<CompareDiffItem> items, bool archiveOldInsteadOfDelete)
        {
            if (doc == null || opts == null || items == null) return 0;
            Database curDb = doc.Database;
            int synced = 0;

            Matrix3d alignInv = Matrix3d.Identity;
            if (opts.ScopeMode == CompareScopeMode.SameDrawingRegion && opts.RegionBoundsA.HasValue && opts.RegionBoundsB.HasValue)
            {
                Matrix3d align = opts.HasCustomAlignment
                    ? opts.AlignOldToNew
                    : ComputeRegionShiftMatrix(opts.RegionBoundsA.Value, opts.RegionBoundsB.Value, opts.ExternalOrFirstIsOld);
                alignInv = align.Inverse();
            }

            List<long> externalNewHandles = new List<long>();
            HashSet<long> seenExtHandles = new HashSet<long>();
            HashSet<ObjectId> seenSameAddIds = new HashSet<ObjectId>();

            using (doc.LockDocument())
            using (Transaction tr = curDb.TransactionManager.StartTransaction())
            {
                if (archiveOldInsteadOfDelete) EnsureLayer(curDb, tr, LAYER_ARCHIVE, 8);
                BlockTableRecord curSpace = (BlockTableRecord)tr.GetObject(curDb.CurrentSpaceId, OpenMode.ForWrite);

                foreach (CompareDiffItem item in items)
                {
                    if (!item.Selected) continue;

                    if (item.Kind == DiffKind.TextChanged)
                    {
                        if (!item.OldEntityId.IsNull && item.OldEntityId.Database == curDb)
                        {
                            Entity ent = tr.GetObject(item.OldEntityId, OpenMode.ForWrite) as Entity;
                            if (ent is DBText) { ((DBText)ent).TextString = item.NewContent; synced++; }
                            else if (ent is MText) { ((MText)ent).Contents = item.NewContent; synced++; }
                        }
                    }
                    else if (item.Kind == DiffKind.Removed)
                    {
                        if (!item.OldEntityId.IsNull && item.OldEntityId.Database == curDb)
                        {
                            Entity ent = tr.GetObject(item.OldEntityId, OpenMode.ForWrite) as Entity;
                            if (ent != null && !ent.IsErased)
                            {
                                if (archiveOldInsteadOfDelete) ent.Layer = LAYER_ARCHIVE;
                                else ent.Erase();
                                synced++;
                            }
                        }
                    }
                    else if (item.Kind == DiffKind.Added)
                    {
                        if (opts.SourceMode == CompareSourceMode.CrossDrawing && !opts.ExternalOrFirstIsOld && item.NewEntityHandle > 0)
                        {
                            if (seenExtHandles.Add(item.NewEntityHandle)) externalNewHandles.Add(item.NewEntityHandle);
                        }
                        else if (opts.ScopeMode == CompareScopeMode.SameDrawingRegion && !item.NewEntityId.IsNull && item.NewEntityId.Database == curDb)
                        {
                            if (seenSameAddIds.Add(item.NewEntityId))
                            {
                                Entity srcEnt = tr.GetObject(item.NewEntityId, OpenMode.ForRead) as Entity;
                                if (srcEnt != null && !srcEnt.IsErased)
                                {
                                    Entity copy = srcEnt.GetTransformedCopy(alignInv);
                                    curSpace.AppendEntity(copy);
                                    tr.AddNewlyCreatedDBObject(copy, true);
                                    synced++;
                                }
                            }
                        }
                    }
                }
                tr.Commit();
            }

            if (externalNewHandles.Count > 0)
            {
                if (opts.OpenTargetDoc != null && !opts.OpenTargetDoc.IsDisposed)
                {
                    synced += CloneHandlesIntoSpace(doc, opts.OpenTargetDoc.Database, externalNewHandles);
                }
                else if (File.Exists(opts.ExternalDwgPath))
                {
                    using (Database extDb = new Database(false, true))
                    {
                        extDb.ReadDwgFile(opts.ExternalDwgPath, FileOpenMode.OpenForReadAndAllShare, true, "");
                        synced += CloneHandlesIntoSpace(doc, extDb, externalNewHandles);
                    }
                }
            }
            return synced;
        }

        private static int CloneHandlesIntoSpace(Document targetDoc, Database sourceDb, List<long> handles)
        {
            ObjectIdCollection cloneIds = new ObjectIdCollection();
            foreach (long hVal in handles)
            {
                ObjectId oid;
                if (sourceDb.TryGetObjectId(new Handle(hVal), out oid) && !oid.IsNull) cloneIds.Add(oid);
            }
            if (cloneIds.Count == 0) return 0;

            using (targetDoc.LockDocument())
            {
                IdMapping mapping = new IdMapping();
                targetDoc.Database.WblockCloneObjects(cloneIds, targetDoc.Database.CurrentSpaceId, mapping, DuplicateRecordCloning.Ignore, false);
                return cloneIds.Count;
            }
        }

        public static void ZoomToBounds(Document doc, Extents3d bounds)
        {
            if (doc == null) return;
            try
            {
                Editor ed = doc.Editor;
                double cx = (bounds.MinPoint.X + bounds.MaxPoint.X) * 0.5;
                double cy = (bounds.MinPoint.Y + bounds.MaxPoint.Y) * 0.5;
                double w = Math.Max(bounds.MaxPoint.X - bounds.MinPoint.X, 400.0) * 2.4;
                double h = Math.Max(bounds.MaxPoint.Y - bounds.MinPoint.Y, 300.0) * 2.4;

                using (ViewTableRecord view = ed.GetCurrentView())
                {
                    view.CenterPoint = new Point2d(cx, cy);
                    view.Width = w;
                    view.Height = h;
                    ed.SetCurrentView(view);
                }
                ed.UpdateScreen();
            }
            catch { }
        }

        public static void ExportCsvReport(string filePath, CompareResult res)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("序号,云线组,变更类型,图元类型,图层,原内容,新内容,变更摘要,中心X,中心Y");
            if (res != null && res.Items != null)
            {
                foreach (CompareDiffItem it in res.Items)
                {
                    sb.AppendFormat("{0},△{1},{2},{3},{4},{5},{6},{7},{8:F2},{9:F2}\r\n",
                        it.Index, it.ClusterId, EscapeCsv(it.GetKindDisplayName()), EscapeCsv(it.EntityType),
                        EscapeCsv(it.Layer), EscapeCsv(it.OldContent), EscapeCsv(it.NewContent),
                        EscapeCsv(it.Summary), it.CenterPoint.X, it.CenterPoint.Y);
                }
            }
            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
        }

        public static int InsertCadDiffTable(Document doc, Point3d topLeft, CompareResult res, double rowTextHeight)
        {
            if (doc == null || res == null || res.Items == null || res.Items.Count == 0) return 0;
            List<CompareDiffItem> selected = new List<CompareDiffItem>();
            foreach (CompareDiffItem it in res.Items) { if (it.Selected) selected.Add(it); }
            if (selected.Count == 0) return 0;

            Database db = doc.Database;
            double th = Math.Max(rowTextHeight, 10.0);
            double rowH = th * 2.4;
            int rows = selected.Count + 2;
            int cols = 5;
            double[] colWidths = new double[] { th * 4.5, th * 5.0, th * 7.5, th * 11.0, th * 28.0 };

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(db, tr, LAYER_TABLE, 7);
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                Table tbl = new Table();
                tbl.TableStyle = db.Tablestyle;
                tbl.SetSize(rows, cols);
                tbl.Position = topLeft;
                tbl.Layer = LAYER_TABLE;

                for (int c = 0; c < cols; c++) tbl.Columns[c].Width = colWidths[c];
                for (int r = 0; r < rows; r++) tbl.Rows[r].Height = rowH;

                tbl.Cells[0, 0].TextString = string.Format("XY 图纸变更对照清单 (共 {0} 项)", selected.Count);
                tbl.Cells[0, 0].TextHeight = th * 1.15;
                tbl.Cells[0, 0].Alignment = CellAlignment.MiddleCenter;

                string[] headers = new string[] { "序号", "云线组", "变更类型", "图层", "变更明细" };
                for (int c = 0; c < cols; c++)
                {
                    tbl.Cells[1, c].TextString = headers[c];
                    tbl.Cells[1, c].TextHeight = th;
                    tbl.Cells[1, c].Alignment = CellAlignment.MiddleCenter;
                }

                for (int i = 0; i < selected.Count; i++)
                {
                    CompareDiffItem it = selected[i];
                    int r = i + 2;
                    tbl.Cells[r, 0].TextString = it.Index.ToString();
                    tbl.Cells[r, 1].TextString = "△" + it.ClusterId;
                    tbl.Cells[r, 2].TextString = it.GetKindDisplayName();
                    tbl.Cells[r, 3].TextString = it.Layer ?? "";
                    tbl.Cells[r, 4].TextString = it.Summary ?? "";
                    for (int c = 0; c < cols; c++)
                    {
                        tbl.Cells[r, c].TextHeight = th * 0.9;
                        tbl.Cells[r, c].Alignment = c < 3 ? CellAlignment.MiddleCenter : CellAlignment.MiddleLeft;
                    }
                }

                tbl.GenerateLayout();
                btr.AppendEntity(tbl);
                tr.AddNewlyCreatedDBObject(tbl, true);
                tr.Commit();
            }
            return selected.Count;
        }

        private static Matrix3d ComputeRegionShiftMatrix(Extents3d regA, Extents3d regB, bool aIsOld)
        {
            Point3d srcMin = aIsOld ? regA.MinPoint : regB.MinPoint;
            Point3d dstMin = aIsOld ? regB.MinPoint : regA.MinPoint;
            return Matrix3d.Displacement(new Vector3d(dstMin.X - srcMin.X, dstMin.Y - srcMin.Y, 0.0));
        }

        private static Extents3d TransformBoundsCorners(Extents3d rb, Matrix3d mat)
        {
            Point3d[] pts = new Point3d[]
            {
                new Point3d(rb.MinPoint.X, rb.MinPoint.Y, 0).TransformBy(mat),
                new Point3d(rb.MaxPoint.X, rb.MinPoint.Y, 0).TransformBy(mat),
                new Point3d(rb.MaxPoint.X, rb.MaxPoint.Y, 0).TransformBy(mat),
                new Point3d(rb.MinPoint.X, rb.MaxPoint.Y, 0).TransformBy(mat)
            };
            double minX = pts[0].X, maxX = pts[0].X, minY = pts[0].Y, maxY = pts[0].Y;
            for (int p = 1; p < 4; p++)
            {
                if (pts[p].X < minX) minX = pts[p].X;
                if (pts[p].X > maxX) maxX = pts[p].X;
                if (pts[p].Y < minY) minY = pts[p].Y;
                if (pts[p].Y > maxY) maxY = pts[p].Y;
            }
            return new Extents3d(new Point3d(minX, minY, 0), new Point3d(maxX, maxY, 0));
        }

        private static string EscapeCsv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Contains(",") || s.Contains("\"") || s.Contains("\r") || s.Contains("\n")) return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static void EnsureLayer(Database db, Transaction tr, string layerName, short colorIdx)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(layerName))
            {
                lt.UpgradeOpen();
                LayerTableRecord ltr = new LayerTableRecord();
                ltr.Name = layerName;
                ltr.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx);
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
        }

        private static string CleanMTextFormatting(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw;
            s = s.Replace("\\P", " ").Replace("\\p", " ");
            s = Regex.Replace(s, @"\\[fFcChHwWqQtTaAlLoOkK][^;]*;", "");
            s = Regex.Replace(s, @"\\[\\{}]", "");
            s = s.Replace("{", "").Replace("}", "");
            return s.Trim();
        }

        private static long PackGridKey(long x, long y)
        {
            unchecked { return (x << 32) ^ (y & 0xFFFFFFFFL); }
        }

        private static Extents3d SafeTransformedBounds(Entity ent, Matrix3d xform, Point3d fallbackPt)
        {
            try
            {
                Extents3d ex = ent.GeometricExtents;
                ex.TransformBy(xform);
                return ex;
            }
            catch
            {
                return new Extents3d(
                    new Point3d(fallbackPt.X - 5, fallbackPt.Y - 5, fallbackPt.Z),
                    new Point3d(fallbackPt.X + 5, fallbackPt.Y + 5, fallbackPt.Z));
            }
        }

        private static Extents3d UnionBounds(Extents3d a, Extents3d b)
        {
            return new Extents3d(
                new Point3d(Math.Min(a.MinPoint.X, b.MinPoint.X), Math.Min(a.MinPoint.Y, b.MinPoint.Y), Math.Min(a.MinPoint.Z, b.MinPoint.Z)),
                new Point3d(Math.Max(a.MaxPoint.X, b.MaxPoint.X), Math.Max(a.MaxPoint.Y, b.MaxPoint.Y), Math.Max(a.MaxPoint.Z, b.MaxPoint.Z)));
        }

        private static bool BoundsIntersectsXY(Extents3d a, Extents3d b, double expand)
        {
            return a.MaxPoint.X + expand >= b.MinPoint.X && a.MinPoint.X - expand <= b.MaxPoint.X &&
                   a.MaxPoint.Y + expand >= b.MinPoint.Y && a.MinPoint.Y - expand <= b.MaxPoint.Y;
        }

        private static Point3d BoundsCenter(Extents3d ex)
        {
            return new Point3d((ex.MinPoint.X + ex.MaxPoint.X) * 0.5, (ex.MinPoint.Y + ex.MaxPoint.Y) * 0.5, 0);
        }
    }
}
