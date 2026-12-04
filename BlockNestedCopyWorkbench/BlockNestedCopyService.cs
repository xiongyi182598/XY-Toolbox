using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;

[assembly: CommandClass(typeof(XYToolbox.BlockNestedCopyService))]

namespace XYToolbox
{
    /// <summary>
    /// 穿透图块框选原位复制工具 (KFZ / XKF / XKC / NCOPYBOX)
    /// 特性：
    /// 1. 左拉绿框(Crossing相交) / 右拉蓝框(Window全包含) 精准穿透大块与外部参照 Xref；
    /// 2. 块中块(Nested BlockReference) 自动保持完整子块实例复制（保留块名/属性/动态块/嵌套层次），绝不炸碎；
    /// 3. 支持 1级直接子块(默认) 或 D深层自适应穿透，并支持 0层/随块颜色继承与复制后自动亮选夹点。
    /// </summary>
    public class BlockNestedCopyService
    {
        private static bool _deepAdaptiveMode = false; // false=直接保留块内首层子块, true=未全包含时自适应深层穿透
        private static bool _inheritZeroLayer = true;  // true=块内0层图元继承外层有效图层

        private class CopyPlanItem
        {
            public Entity SourceEntity;
            public Matrix3d WorldTransform;
            public string InheritedLayer;
            public AcadColor InheritedColor;
            public bool IsBlockInstance;
            public bool IsFromXref;
            public Database SourceDb;
            public ObjectId SourceId;
        }

        [CommandMethod("KFZ")]
        [CommandMethod("XKF")]
        [CommandMethod("XKC")]
        [CommandMethod("NCOPYBOX")]
        public void CmdBlockNestedBoxCopy()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(BlockNestedCopyService), "CmdBlockNestedBoxCopy")) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            Point3d p1;
            while (true)
            {
                string modeStr = _deepAdaptiveMode ? "深层自适应(D)" : "整块优先(1)";
                string lyrStr = _inheritZeroLayer ? "0层随母层(L开)" : "保留0层(L关)";
                PromptPointOptions ppo = new PromptPointOptions(
                    string.Format("\n>> [穿透复制 KFZ] 请指定框选第1角点（右拉蓝框全包/左拉绿框相交）[1整块优先 / D深层穿透 / L切换0层继承] <{0}, {1}>: ",
                        modeStr, lyrStr));
                ppo.Keywords.Add("1", "1", "整块优先(1)");
                ppo.Keywords.Add("D", "D", "深层穿透(D)");
                ppo.Keywords.Add("L", "L", "切换0层继承(L)");
                ppo.AllowNone = false;

                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Keyword)
                {
                    if (ppr.StringResult == "1")
                    {
                        _deepAdaptiveMode = false;
                        ed.WriteMessage("\n★ 已设为【整块优先(1)】：遇到块中块时直接将内层子块整块原位复制出来。\n");
                    }
                    else if (ppr.StringResult == "D")
                    {
                        _deepAdaptiveMode = true;
                        ed.WriteMessage("\n★ 已设为【深层自适应(D)】：大子块未被全包含时继续向内穿透抠取更深层子块/图元。\n");
                    }
                    else if (ppr.StringResult == "L")
                    {
                        _inheritZeroLayer = !_inheritZeroLayer;
                        ed.WriteMessage("\n★ 块内 0 层继承外层图层已{0}。\n", _inheritZeroLayer ? "开启" : "关闭（保持0层）");
                    }
                    continue;
                }
                if (ppr.Status != PromptStatus.OK) return;
                p1 = ppr.Value;
                break;
            }

            PromptCornerOptions pco = new PromptCornerOptions(
                "\n>> 指定对角点（向右=全包含 / 向左=交叉框选）: ", p1);
            pco.UseDashedLine = true;
            PromptPointResult ppr2 = ed.GetCorner(pco);
            if (ppr2.Status != PromptStatus.OK) return;
            Point3d p2 = ppr2.Value;

            bool isWindowMode = p2.X >= p1.X;
            double minX = Math.Min(p1.X, p2.X);
            double maxX = Math.Max(p1.X, p2.X);
            double minY = Math.Min(p1.Y, p2.Y);
            double maxY = Math.Max(p1.Y, p2.Y);

            // 必须使用 SelectCrossingWindow 捕获可能只是部分跨框的大型母块
            PromptSelectionResult selRes = ed.SelectCrossingWindow(p1, p2);
            if (selRes.Status != PromptStatus.OK || selRes.Value == null || selRes.Value.Count == 0)
            {
                ed.WriteMessage("\n[提示] 未框选到任何可穿透图元或图块。\n");
                return;
            }

            List<ObjectId> createdIds = new List<ObjectId>();
            int blockCopiedCount = 0;
            int entityCopiedCount = 0;

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                HashSet<string> hiddenLayers = CollectHiddenLayerNames(db, tr);
                Dictionary<string, AcadColor> layerColors = CollectLayerColors(db, tr);
                List<CopyPlanItem> planItems = new List<CopyPlanItem>();
                HashSet<ObjectId> visitedOuter = new HashSet<ObjectId>();

                foreach (SelectedObject so in selRes.Value)
                {
                    if (so == null || so.ObjectId.IsNull || visitedOuter.Contains(so.ObjectId)) continue;
                    visitedOuter.Add(so.ObjectId);

                    Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased || !ent.Visible) continue;
                    if (ent is Viewport) continue;

                    string topLyr = ent.Layer ?? "0";
                    if (hiddenLayers.Contains(topLyr)) continue;

                    AcadColor topColor = ResolveEntityColor(ent, topLyr, layerColors);
                    BlockReference outerBr = ent as BlockReference;

                    if (outerBr != null)
                    {
                        TraverseBlockForCopy(
                            outerBr, tr, db, Matrix3d.Identity,
                            topLyr, topColor, hiddenLayers, layerColors,
                            minX, maxX, minY, maxY, isWindowMode,
                            false, planItems, 0);
                    }
                    else
                    {
                        // 顶层非块独立图元也按同样窗口/交叉判定一并原位复制
                        if (IsEntityHitByBox(ent, Matrix3d.Identity, minX, maxX, minY, maxY, isWindowMode, tr, hiddenLayers))
                        {
                            planItems.Add(new CopyPlanItem
                            {
                                SourceEntity = ent,
                                WorldTransform = Matrix3d.Identity,
                                InheritedLayer = topLyr,
                                InheritedColor = topColor,
                                IsBlockInstance = false,
                                IsFromXref = false,
                                SourceDb = db,
                                SourceId = ent.ObjectId
                            });
                        }
                    }
                }

                List<CopyPlanItem> sameDbItems = new List<CopyPlanItem>();
                List<CopyPlanItem> xrefItems = new List<CopyPlanItem>();
                foreach (CopyPlanItem item in planItems)
                {
                    if (item.IsFromXref) xrefItems.Add(item);
                    else sameDbItems.Add(item);
                }

                if (sameDbItems.Count > 0)
                {
                    BlockTableRecord curSpace = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    foreach (CopyPlanItem item in sameDbItems)
                    {
                        List<ObjectId> newlyCreated = ExecuteSameDbCopyPlanItem(db, tr, curSpace, item);
                        foreach (ObjectId nid in newlyCreated)
                        {
                            createdIds.Add(nid);
                            if (item.IsBlockInstance) blockCopiedCount++;
                            else entityCopiedCount++;
                        }
                    }
                }

                tr.Commit();

                // Xref 跨库 WblockCloneObjects 必须在释放 CurrentSpace 写锁后再执行，避免 eWasOpenForWrite
                if (xrefItems.Count > 0)
                {
                    ExecuteXrefCopyPlanItems(db, xrefItems, createdIds, ref blockCopiedCount, ref entityCopiedCount);
                }
            }

            if (createdIds.Count > 0)
            {
                try
                {
                    ed.SetImpliedSelection(createdIds.ToArray());
                    ed.UpdateScreen();
                }
                catch { }

                ed.WriteMessage(
                    "\n✔ [XY工具箱·穿透复制] [{0}] 原位复制完成！共复制 {1} 项（子图块 {2} 个，图元 {3} 个）。已自动亮选新对象，可直接移动或按 Esc 原位保留。\n",
                    isWindowMode ? "蓝框全包含" : "绿框交叉",
                    createdIds.Count, blockCopiedCount, entityCopiedCount);
            }
            else
            {
                ed.WriteMessage("\n[提示] 框选区域内未命中符合条件的块内图元或子块（可尝试向左拉绿框或输入 D 切换深层自适应模式）。\n");
            }
        }

        private static void TraverseBlockForCopy(
            BlockReference br,
            Transaction tr,
            Database hostDb,
            Matrix3d parentXform,
            string parentLayer,
            AcadColor parentColor,
            HashSet<string> hiddenLayers,
            Dictionary<string, AcadColor> layerColors,
            double minX, double maxX, double minY, double maxY,
            bool isWindowMode,
            bool insideXref,
            List<CopyPlanItem> planItems,
            int depth)
        {
            if (br == null || depth > 8) return;

            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsErased) return;

            Matrix3d combinedXform = parentXform * br.BlockTransform;
            bool isXrefDef = btr.IsFromExternalReference || btr.IsFromOverlayReference;

            string curBrLyr = StripXrefPrefix(br.Layer ?? "0");
            string effLayer = string.Equals(curBrLyr, "0", StringComparison.OrdinalIgnoreCase) ? parentLayer : curBrLyr;
            AcadColor effColor = ResolveChildColor(br, effLayer, parentColor, layerColors);

            if (isXrefDef)
            {
                Database xDb = null;
                try { xDb = btr.GetXrefDatabase(false); } catch { }
                if (xDb == null) return;

                using (Transaction xTr = xDb.TransactionManager.StartTransaction())
                {
                    HashSet<string> xHidden = CollectHiddenLayerNames(xDb, xTr);
                    foreach (string hl in hiddenLayers) xHidden.Add(StripXrefPrefix(hl));
                    Dictionary<string, AcadColor> xLayerCols = CollectLayerColors(xDb, xTr);

                    BlockTable xBt = (BlockTable)xTr.GetObject(xDb.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord xMs = xTr.GetObject(xBt[BlockTableRecord.ModelSpace], OpenMode.ForRead) as BlockTableRecord;
                    if (xMs != null)
                    {
                        TraverseBlockDefChildren(
                            xMs, xTr, xDb, combinedXform, effLayer, effColor,
                            xHidden, xLayerCols, minX, maxX, minY, maxY,
                            isWindowMode, true, planItems, depth + 1);
                    }
                    xTr.Commit();
                }
                return;
            }

            TraverseBlockDefChildren(
                btr, tr, hostDb, combinedXform, effLayer, effColor,
                hiddenLayers, layerColors, minX, maxX, minY, maxY,
                isWindowMode, insideXref, planItems, depth + 1);
        }

        private static void TraverseBlockDefChildren(
            BlockTableRecord btr,
            Transaction tr,
            Database srcDb,
            Matrix3d containerXform,
            string containerLayer,
            AcadColor containerColor,
            HashSet<string> hiddenLayers,
            Dictionary<string, AcadColor> layerColors,
            double minX, double maxX, double minY, double maxY,
            bool isWindowMode,
            bool insideXref,
            List<CopyPlanItem> planItems,
            int depth)
        {
            foreach (ObjectId entId in btr)
            {
                Entity sub = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                if (sub == null || sub.IsErased || !sub.Visible) continue;
                if (sub is AttributeDefinition || sub is Viewport) continue;

                string rawLyr = sub.Layer ?? "0";
                string normLyr = StripXrefPrefix(rawLyr);
                if (!string.Equals(normLyr, "0", StringComparison.OrdinalIgnoreCase) && hiddenLayers.Contains(normLyr)) continue;
                if (hiddenLayers.Contains(rawLyr)) continue;

                string childEffLayer = string.Equals(normLyr, "0", StringComparison.OrdinalIgnoreCase) ? containerLayer : normLyr;
                AcadColor childEffColor = ResolveChildColor(sub, childEffLayer, containerColor, layerColors);

                BlockReference nestedBr = sub as BlockReference;
                if (nestedBr != null)
                {
                    BlockTableRecord nestedBtr = tr.GetObject(nestedBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (nestedBtr == null || nestedBtr.IsErased) continue;

                    bool nestedIsXref = nestedBtr.IsFromExternalReference || nestedBtr.IsFromOverlayReference;
                    if (nestedIsXref)
                    {
                        TraverseBlockForCopy(
                            nestedBr, tr, srcDb, containerXform, childEffLayer, childEffColor,
                            hiddenLayers, layerColors, minX, maxX, minY, maxY,
                            isWindowMode, true, planItems, depth);
                        continue;
                    }

                    // 块中块核心判断：
                    // 1) 在整块优先模式下，只要内层子块命中框选（蓝框全包或绿框交叉命中内部实际几何），直接把“内层子块”作为完整 BlockReference 复制！
                    // 2) 在深层自适应(D)模式下，如果内层子块太大未能全被蓝框包住，则先看是否要继续向下深入穿透其内部子块
                    Matrix3d nestedWorldXform = containerXform * nestedBr.BlockTransform;
                    bool fullContained = IsEntityHitByBox(nestedBr, containerXform, minX, maxX, minY, maxY, true, tr, hiddenLayers);

                    if (_deepAdaptiveMode && !fullContained && !nestedIsXref)
                    {
                        bool anyIntersection = IsEntityHitByBox(nestedBr, containerXform, minX, maxX, minY, maxY, false, tr, hiddenLayers);
                        if (anyIntersection)
                        {
                            TraverseBlockForCopy(
                                nestedBr, tr, srcDb, containerXform, childEffLayer, childEffColor,
                                hiddenLayers, layerColors, minX, maxX, minY, maxY,
                                isWindowMode, insideXref, planItems, depth);
                        }
                        continue;
                    }

                    bool hitAsWhole = isWindowMode
                        ? fullContained
                        : IsEntityHitByBox(nestedBr, containerXform, minX, maxX, minY, maxY, false, tr, hiddenLayers);

                    if (hitAsWhole)
                    {
                        planItems.Add(new CopyPlanItem
                        {
                            SourceEntity = nestedBr,
                            WorldTransform = containerXform,
                            InheritedLayer = childEffLayer,
                            InheritedColor = childEffColor,
                            IsBlockInstance = true,
                            IsFromXref = insideXref,
                            SourceDb = srcDb,
                            SourceId = nestedBr.ObjectId
                        });
                    }
                    continue;
                }

                // 普通叶子图元（直线/多段线/圆/弧/文字/标注等）
                if (IsEntityHitByBox(sub, containerXform, minX, maxX, minY, maxY, isWindowMode, tr, hiddenLayers))
                {
                    planItems.Add(new CopyPlanItem
                    {
                        SourceEntity = sub,
                        WorldTransform = containerXform,
                        InheritedLayer = childEffLayer,
                        InheritedColor = childEffColor,
                        IsBlockInstance = false,
                        IsFromXref = insideXref,
                        SourceDb = srcDb,
                        SourceId = sub.ObjectId
                    });
                }
            }
        }

        private static List<ObjectId> ExecuteSameDbCopyPlanItem(
            Database destDb, Transaction destTr, BlockTableRecord curSpace, CopyPlanItem item)
        {
            List<ObjectId> outIds = new List<ObjectId>();

            // 同数据库（常规图块或块中块）：直接整对象 Clone() + 叠加父级世界变换矩阵，完美保留子块结构与动态块
            try
            {
                Entity cloned = item.SourceEntity.Clone() as Entity;
                if (cloned == null) return outIds;

                // 记录源块的属性文字（BlockReference.Clone() 不会自动克隆 AttributeReference）
                List<AttributeReference> clonedAttrs = null;
                BlockReference srcBr = item.SourceEntity as BlockReference;
                BlockReference dstBr = cloned as BlockReference;
                if (srcBr != null && dstBr != null && srcBr.AttributeCollection != null && srcBr.AttributeCollection.Count > 0)
                {
                    clonedAttrs = new List<AttributeReference>();
                    Transaction srcTr = item.SourceEntity.Database.TransactionManager.TopTransaction;
                    foreach (ObjectId attId in srcBr.AttributeCollection)
                    {
                        AttributeReference ar = srcTr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                        if (ar != null && !ar.IsErased)
                        {
                            AttributeReference arCopy = ar.Clone() as AttributeReference;
                            if (arCopy != null) clonedAttrs.Add(arCopy);
                        }
                    }
                }

                ApplyTransformAndInheritProps(destDb, destTr, cloned, item, clonedAttrs);
                ObjectId newId = curSpace.AppendEntity(cloned);
                destTr.AddNewlyCreatedDBObject(cloned, true);

                if (dstBr != null && clonedAttrs != null)
                {
                    foreach (AttributeReference arCopy in clonedAttrs)
                    {
                        dstBr.AttributeCollection.AppendAttribute(arCopy);
                        destTr.AddNewlyCreatedDBObject(arCopy, true);
                    }
                }

                outIds.Add(newId);
            }
            catch { }

            return outIds;
        }

        private static void ExecuteXrefCopyPlanItems(
            Database destDb, List<CopyPlanItem> xrefItems,
            List<ObjectId> createdIds, ref int blockCopiedCount, ref int entityCopiedCount)
        {
            foreach (CopyPlanItem it in xrefItems)
            {
                if (it.SourceDb == null || it.SourceId.IsNull) continue;
                try
                {
                    ObjectIdCollection ids = new ObjectIdCollection();
                    ids.Add(it.SourceId);
                    IdMapping mapping = new IdMapping();
                    destDb.WblockCloneObjects(ids, destDb.CurrentSpaceId, mapping, DuplicateRecordCloning.Ignore, false);

                    IdPair pair = mapping[it.SourceId];
                    if (pair != null && pair.IsCloned && !pair.Value.IsNull)
                    {
                        using (Transaction tr2 = destDb.TransactionManager.StartTransaction())
                        {
                            Entity cloned = tr2.GetObject(pair.Value, OpenMode.ForWrite) as Entity;
                            if (cloned != null)
                            {
                                ApplyTransformAndInheritProps(destDb, tr2, cloned, it, null);
                                createdIds.Add(cloned.ObjectId);
                                if (it.IsBlockInstance) blockCopiedCount++;
                                else entityCopiedCount++;
                            }
                            tr2.Commit();
                        }
                    }
                }
                catch { }
            }
        }

        private static void ApplyTransformAndInheritProps(
            Database destDb, Transaction destTr, Entity cloned, CopyPlanItem item, List<AttributeReference> attrsToTransform)
        {
            if (!item.WorldTransform.IsEqualTo(Matrix3d.Identity))
            {
                try
                {
                    cloned.TransformBy(item.WorldTransform);
                }
                catch
                {
                    // 非均匀缩放斜拉块兜底：强制正交化旋转/均匀比例分量再变换
                    Matrix3d safeMat = MakeSafeUniformOrOrthoTransform(item.WorldTransform);
                    try { cloned.TransformBy(safeMat); } catch { }
                }

                if (attrsToTransform != null)
                {
                    foreach (AttributeReference ar in attrsToTransform)
                    {
                        try { ar.TransformBy(item.WorldTransform); } catch { }
                    }
                }
            }

            string origNormLyr = StripXrefPrefix(cloned.Layer ?? "0");
            string targetLyr = (_inheritZeroLayer && string.Equals(origNormLyr, "0", StringComparison.OrdinalIgnoreCase))
                ? item.InheritedLayer
                : origNormLyr;

            if (string.IsNullOrEmpty(targetLyr)) targetLyr = "0";
            EnsureLayerExists(destDb, destTr, targetLyr, item.InheritedColor);
            cloned.Layer = targetLyr;

            if (cloned.ColorIndex == 0 && item.InheritedColor != null)
            {
                // 子图元为 ByBlock 时，复制出来变为独立对象后需固化其原先呈现颜色
                cloned.Color = item.InheritedColor;
            }
        }

        private static Matrix3d MakeSafeUniformOrOrthoTransform(Matrix3d mat)
        {
            try
            {
                CoordinateSystem3d cs = mat.CoordinateSystem3d;
                double sx = cs.Xaxis.Length;
                double sy = cs.Yaxis.Length;
                double avg = Math.Max(1e-4, (sx + sy) * 0.5);
                Vector3d xDir = cs.Xaxis.GetNormal() * avg;
                Vector3d yDir = cs.Yaxis.GetNormal() * avg;
                Vector3d zDir = xDir.CrossProduct(yDir).GetNormal() * avg;
                return Matrix3d.AlignCoordinateSystem(
                    Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                    cs.Origin, xDir, yDir, zDir);
            }
            catch
            {
                return mat;
            }
        }

        // =====================================================================
        // 精准几何包含与交叉命中判定 (Window vs Crossing)
        // =====================================================================
        private static bool IsEntityHitByBox(
            Entity ent, Matrix3d worldXform,
            double minX, double maxX, double minY, double maxY,
            bool isWindowMode, Transaction tr, HashSet<string> hiddenLayers)
        {
            const double tol = 1e-3;
            Extents3d? wBoundsOpt = TryGetTransformedEntityBounds(ent, worldXform);
            if (!wBoundsOpt.HasValue) return false;
            Extents3d wb = wBoundsOpt.Value;

            if (isWindowMode)
            {
                return wb.MinPoint.X >= minX - tol && wb.MaxPoint.X <= maxX + tol &&
                       wb.MinPoint.Y >= minY - tol && wb.MaxPoint.Y <= maxY + tol;
            }

            // Crossing 模式快速包围盒排斥
            if (wb.MaxPoint.X < minX - tol || wb.MinPoint.X > maxX + tol ||
                wb.MaxPoint.Y < minY - tol || wb.MinPoint.Y > maxY + tol)
            {
                return false;
            }

            // 若包围盒已完全落入绿框，直接命中
            if (wb.MinPoint.X >= minX && wb.MaxPoint.X <= maxX &&
                wb.MinPoint.Y >= minY && wb.MaxPoint.Y <= maxY)
            {
                return true;
            }

            // 针对曲线进行真几何相交判定（消除大斜线包围盒虚胖误选中）
            Line line = ent as Line;
            if (line != null)
            {
                Point3d a = line.StartPoint.TransformBy(worldXform);
                Point3d b = line.EndPoint.TransformBy(worldXform);
                return SegmentIntersectsRect(a.X, a.Y, b.X, b.Y, minX, maxX, minY, maxY);
            }

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                int segs = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                for (int i = 0; i < segs; i++)
                {
                    SegmentType st = pl.GetSegmentType(i);
                    if (st == SegmentType.Line)
                    {
                        LineSegment3d ls = pl.GetLineSegmentAt(i);
                        Point3d a = ls.StartPoint.TransformBy(worldXform);
                        Point3d b = ls.EndPoint.TransformBy(worldXform);
                        if (SegmentIntersectsRect(a.X, a.Y, b.X, b.Y, minX, maxX, minY, maxY)) return true;
                    }
                    else if (st == SegmentType.Arc)
                    {
                        int subSteps = 8;
                        Point3d prev = pl.GetPointAtParameter(i).TransformBy(worldXform);
                        for (int s = 1; s <= subSteps; s++)
                        {
                            Point3d cur = pl.GetPointAtParameter(i + s / (double)subSteps).TransformBy(worldXform);
                            if (SegmentIntersectsRect(prev.X, prev.Y, cur.X, cur.Y, minX, maxX, minY, maxY)) return true;
                            prev = cur;
                        }
                    }
                }
                return false;
            }

            Curve cv = ent as Curve;
            if (cv != null)
            {
                try
                {
                    double t0 = cv.StartParam;
                    double t1 = cv.EndParam;
                    int steps = 20;
                    Point3d prev = cv.GetPointAtParameter(t0).TransformBy(worldXform);
                    for (int s = 1; s <= steps; s++)
                    {
                        double t = t0 + (t1 - t0) * (s / (double)steps);
                        Point3d cur = cv.GetPointAtParameter(t).TransformBy(worldXform);
                        if (SegmentIntersectsRect(prev.X, prev.Y, cur.X, cur.Y, minX, maxX, minY, maxY)) return true;
                        prev = cur;
                    }
                    return false;
                }
                catch { }
            }

            // 块中块在 Crossing 模式下进一步检测内部是否有任意子图元真正相交
            BlockReference nestedBr = ent as BlockReference;
            if (nestedBr != null && tr != null)
            {
                BlockTableRecord nbtr = tr.GetObject(nestedBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (nbtr != null && !nbtr.IsErased)
                {
                    Matrix3d subMat = worldXform * nestedBr.BlockTransform;
                    foreach (ObjectId cid in nbtr)
                    {
                        Entity cEnt = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                        if (cEnt == null || cEnt.IsErased || !cEnt.Visible || cEnt is AttributeDefinition) continue;
                        string cLyr = StripXrefPrefix(cEnt.Layer ?? "0");
                        if (!string.Equals(cLyr, "0", StringComparison.OrdinalIgnoreCase) && hiddenLayers.Contains(cLyr)) continue;
                        if (IsEntityHitByBox(cEnt, subMat, minX, maxX, minY, maxY, false, tr, hiddenLayers)) return true;
                    }
                    return false;
                }
            }

            return true;
        }

        private static Extents3d? TryGetTransformedEntityBounds(Entity ent, Matrix3d xform)
        {
            try
            {
                Extents3d ex = ent.GeometricExtents;
                if (!xform.IsEqualTo(Matrix3d.Identity)) ex.TransformBy(xform);
                return ex;
            }
            catch
            {
                return null;
            }
        }

        private static bool SegmentIntersectsRect(
            double x1, double y1, double x2, double y2,
            double minX, double maxX, double minY, double maxY)
        {
            if ((x1 >= minX && x1 <= maxX && y1 >= minY && y1 <= maxY) ||
                (x2 >= minX && x2 <= maxX && y2 >= minY && y2 <= maxY))
            {
                return true;
            }
            if ((x1 < minX && x2 < minX) || (x1 > maxX && x2 > maxX) ||
                (y1 < minY && y2 < minY) || (y1 > maxY && y2 > maxY))
            {
                return false;
            }

            return SegmentsIntersect(x1, y1, x2, y2, minX, minY, maxX, minY) ||
                   SegmentsIntersect(x1, y1, x2, y2, maxX, minY, maxX, maxY) ||
                   SegmentsIntersect(x1, y1, x2, y2, maxX, maxY, minX, maxY) ||
                   SegmentsIntersect(x1, y1, x2, y2, minX, maxY, minX, minY);
        }

        private static bool SegmentsIntersect(
            double ax, double ay, double bx, double by,
            double cx, double cy, double dx, double dy)
        {
            double ccw1 = (dx - cx) * (ay - cy) - (dy - cy) * (ax - cx);
            double ccw2 = (dx - cx) * (by - cy) - (dy - cy) * (bx - cx);
            double ccw3 = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            double ccw4 = (bx - ax) * (dy - ay) - (by - ay) * (dx - ax);
            return ((ccw1 > 0 && ccw2 < 0) || (ccw1 < 0 && ccw2 > 0) || Math.Abs(ccw1) < 1e-9 || Math.Abs(ccw2) < 1e-9) &&
                   ((ccw3 > 0 && ccw4 < 0) || (ccw3 < 0 && ccw4 > 0) || Math.Abs(ccw3) < 1e-9 || Math.Abs(ccw4) < 1e-9);
        }

        // =====================================================================
        // 图层与颜色工具方法
        // =====================================================================
        private static HashSet<string> CollectHiddenLayerNames(Database db, Transaction tr)
        {
            HashSet<string> hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                {
                    LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                    if (ltr != null && (ltr.IsOff || ltr.IsFrozen))
                    {
                        hidden.Add(ltr.Name);
                        hidden.Add(StripXrefPrefix(ltr.Name));
                    }
                }
            }
            catch { }
            return hidden;
        }

        private static Dictionary<string, AcadColor> CollectLayerColors(Database db, Transaction tr)
        {
            Dictionary<string, AcadColor> map = new Dictionary<string, AcadColor>(StringComparer.OrdinalIgnoreCase);
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                {
                    LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                    if (ltr != null && !string.IsNullOrEmpty(ltr.Name))
                    {
                        map[ltr.Name] = ltr.Color;
                    }
                }
            }
            catch { }
            return map;
        }

        private static AcadColor ResolveEntityColor(Entity ent, string layerName, Dictionary<string, AcadColor> layerColors)
        {
            if (ent.ColorIndex == 256 && layerColors.ContainsKey(layerName)) return layerColors[layerName];
            return ent.Color;
        }

        private static AcadColor ResolveChildColor(
            Entity ent, string effLayer, AcadColor parentColor, Dictionary<string, AcadColor> layerColors)
        {
            if (ent.ColorIndex == 0) return parentColor; // ByBlock 继承父块外观
            if (ent.ColorIndex == 256)
            {
                AcadColor lc;
                if (layerColors.TryGetValue(ent.Layer ?? "", out lc)) return lc;
                if (layerColors.TryGetValue(effLayer, out lc)) return lc;
                return parentColor;
            }
            return ent.Color;
        }

        private static void EnsureLayerExists(Database db, Transaction tr, string layerName, AcadColor col)
        {
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName))
                {
                    lt.UpgradeOpen();
                    LayerTableRecord ltr = new LayerTableRecord();
                    ltr.Name = layerName;
                    if (col != null) ltr.Color = col;
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }
            }
            catch { }
        }

        private static string StripXrefPrefix(string name)
        {
            if (string.IsNullOrEmpty(name)) return "0";
            int idx = name.LastIndexOf('|');
            if (idx >= 0 && idx + 1 < name.Length) return name.Substring(idx + 1);
            return name;
        }
    }
}
