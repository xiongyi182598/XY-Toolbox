using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using XYToolbox.BlockStyleWorkbench.Models;
using AcadColor = Autodesk.AutoCAD.Colors.Color;

namespace XYToolbox.BlockStyleWorkbench.Services
{
    /// <summary>
    /// 块内图元颜色与线型极速修改核心引擎
    /// 支持：嵌套穿透点选、左绿/右蓝框选穿透、整块统一刷样式、联动/独占(自动克隆)、吸管格式刷、线型静默加载与步进撤销
    /// </summary>
    public static class BlockStyleEngine
    {
        /// <summary>
        /// 获取当前图纸内所有可用线型（内置常用虚线置顶展示，未加载的会在使用时自动加载）
        /// </summary>
        public static List<string> GetAvailableLinetypeNames(Database db)
        {
            List<string> ordered = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] presets = new string[]
            {
                "ByLayer", "ByBlock", "Continuous",
                "DASHED", "DASHED2", "HIDDEN", "HIDDEN2",
                "CENTER", "CENTER2", "DOT", "DASHDOT", "PHANTOM"
            };
            foreach (string p in presets)
            {
                if (seen.Add(p)) ordered.Add(p);
            }

            if (db == null || db.IsDisposed) return ordered;

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                    foreach (ObjectId id in ltt)
                    {
                        LinetypeTableRecord ltr = tr.GetObject(id, OpenMode.ForRead) as LinetypeTableRecord;
                        if (ltr == null || string.IsNullOrEmpty(ltr.Name)) continue;
                        if (seen.Add(ltr.Name)) ordered.Add(ltr.Name);
                    }
                    tr.Commit();
                }
            }
            catch { }

            return ordered;
        }

        /// <summary>
        /// 解析或自动按需从 acadiso.lin / acad.lin 加载线型 ObjectId
        /// </summary>
        public static ObjectId EnsureLinetypeId(Database db, Transaction tr, string linetypeName, out string errMsg)
        {
            errMsg = "";
            if (db == null || string.IsNullOrEmpty(linetypeName)) return db.ByLayerLinetype;

            string trimmed = linetypeName.Trim();
            if (string.Equals(trimmed, "ByLayer", StringComparison.OrdinalIgnoreCase))
            {
                return db.ByLayerLinetype;
            }
            if (string.Equals(trimmed, "ByBlock", StringComparison.OrdinalIgnoreCase))
            {
                return db.ByBlockLinetype;
            }
            if (string.Equals(trimmed, "Continuous", StringComparison.OrdinalIgnoreCase))
            {
                return db.ContinuousLinetype;
            }

            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (ltt.Has(trimmed))
            {
                return ltt[trimmed];
            }

            // 当前 DWG 尚未加载该线型时，尝试从标准线型文件自动加载
            string[] linFiles = new string[] { "acadiso.lin", "acad.lin" };
            foreach (string linFile in linFiles)
            {
                try
                {
                    db.LoadLineTypeFile(trimmed, linFile);
                    ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                    if (ltt.Has(trimmed))
                    {
                        return ltt[trimmed];
                    }
                }
                catch { }
            }

            errMsg = string.Format("未能在 DWG 或 acadiso.lin/acad.lin 中找到线型 \"{0}\"", trimmed);
            return ObjectId.Null;
        }

        /// <summary>
        /// 对单点嵌套拾取命中的目标图元应用样式修改
        /// </summary>
        public static BlockStyleApplyResult ApplyToNestedPick(
            Document doc,
            ObjectId pickedEntityId,
            ObjectId[] containersOutermostOrInnermost,
            BlockStyleSettings settings)
        {
            BlockStyleApplyResult result = new BlockStyleApplyResult();
            BlockStyleUndoBatch undoBatch = new BlockStyleUndoBatch();
            result.UndoBatch = undoBatch;

            if (doc == null || pickedEntityId.IsNull || settings == null) return result;
            if (!settings.ModifyColor && !settings.ModifyLinetype && !settings.ModifyLinetypeScale)
            {
                result.Message = "未勾选任何要修改的属性（颜色/线型/比例）";
                return result;
            }

            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId targetLtId = ObjectId.Null;
                if (settings.ModifyLinetype)
                {
                    string ltErr;
                    targetLtId = EnsureLinetypeId(db, tr, settings.TargetLinetypeName, out ltErr);
                    if (targetLtId.IsNull)
                    {
                        result.Message = ltErr;
                        tr.Commit();
                        return result;
                    }
                }

                Entity rawPicked = tr.GetObject(pickedEntityId, OpenMode.ForRead) as Entity;
                if (rawPicked == null || rawPicked.IsErased)
                {
                    tr.Commit();
                    return result;
                }

                // 外部参照拦截保护
                if (rawPicked.Database != db || IsAnyContainerXref(containersOutermostOrInnermost, tr))
                {
                    result.SkippedXrefEntities = 1;
                    result.Message = "命中图元属于外部参照 (Xref)，仅本图块定义支持直接修改";
                    tr.Commit();
                    return result;
                }

                // 规范容器链为 [最外层BlockReference -> ... -> 最内层BlockReference]
                List<ObjectId> chain = NormalizeContainerChain(containersOutermostOrInnermost, tr);
                if (chain.Count > 0)
                {
                    undoBatch.RefreshRootBlockRefIds.Add(chain[0]);
                }

                // 同类内部线模式：点击1根内部样板线 -> 联动同块内同层同色且非外轮廓的内部碎线
                if (settings.PickMode == BlockStylePickMode.SimilarInteriorLines)
                {
                    tr.Commit();
                    return ApplySimilarInteriorLines(doc, pickedEntityId, containersOutermostOrInnermost, settings);
                }

                // 整块模式 / 整块智能识别内部线模式
                if ((settings.PickMode == BlockStylePickMode.WholeBlock ||
                     settings.PickMode == BlockStylePickMode.WholeBlockInterior) && chain.Count > 0)
                {
                    Dictionary<ObjectId, ObjectId> clonedCache = new Dictionary<ObjectId, ObjectId>();
                    // 整块刷样式作用于最外层块；仅识别内部线时优先作用于命中所在子块（若无嵌套则即为最外层块）
                    int chainIdx = (settings.PickMode == BlockStylePickMode.WholeBlockInterior) ? (chain.Count - 1) : 0;
                    ObjectId targetBrId = chain[chainIdx];
                    ObjectId workingBtrId;
                    if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent)
                    {
                        int clonedCount = 0;
                        if (chainIdx == 0)
                        {
                            workingBtrId = EnsureExclusiveRootBlockDef(db, tr, targetBrId, clonedCache, undoBatch, ref clonedCount);
                        }
                        else
                        {
                            ObjectId mappedDummy = EnsureExclusiveEntityAlongChain(
                                db, tr, chain.GetRange(0, chainIdx + 1), pickedEntityId, clonedCache,
                                new Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>>(), undoBatch, ref clonedCount);
                            Entity mappedEnt = !mappedDummy.IsNull ? (tr.GetObject(mappedDummy, OpenMode.ForRead) as Entity) : null;
                            workingBtrId = (mappedEnt != null) ? mappedEnt.OwnerId : ObjectId.Null;
                        }
                        result.ClonedBlockDefs += clonedCount;
                    }
                    else
                    {
                        BlockReference br = tr.GetObject(targetBrId, OpenMode.ForRead) as BlockReference;
                        workingBtrId = (br != null) ? br.BlockTableRecord : ObjectId.Null;
                    }

                    if (!workingBtrId.IsNull)
                    {
                        if (settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                        {
                            ApplyInteriorLinesToBtrRecursive(workingBtrId, db, tr, settings, targetLtId, clonedCache, undoBatch, result, new HashSet<ObjectId>(), 0);
                        }
                        else
                        {
                            ApplyWholeBlockDefRecursive(workingBtrId, db, tr, settings, targetLtId, clonedCache, undoBatch, result, new HashSet<ObjectId>(), 0);
                        }

                        if (settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName)
                        {
                            HashSet<ObjectId> touched = new HashSet<ObjectId>();
                            touched.Add(workingBtrId);
                            CollectAllReferencingBlockRefs(db, tr, touched, undoBatch.RefreshRootBlockRefIds);
                        }
                    }

                    RefreshBlockRefsInTransaction(tr, undoBatch.RefreshRootBlockRefIds);
                    tr.Commit();
                    doc.Editor.Regen();
                    return result;
                }

                // 局部单点修改：如果是 AttributeReference，需特殊判断；如果是普通块内图元，必要时独占克隆链路
                if (rawPicked is AttributeReference)
                {
                    if (settings.ProtectTextAndDimension)
                    {
                        result.SkippedProtectedEntities++;
                        result.Message = "已开启【保护文字/标注】，跳过块属性文字";
                        tr.Commit();
                        return result;
                    }
                    ModifySingleEntity(rawPicked, db, tr, settings, targetLtId, undoBatch, result, new HashSet<ObjectId>());
                    if (chain.Count > 0) RefreshBlockRefsInTransaction(tr, undoBatch.RefreshRootBlockRefIds);
                    tr.Commit();
                    doc.Editor.Regen();
                    return result;
                }

                if (IsEntityProtected(rawPicked, settings))
                {
                    result.SkippedProtectedEntities++;
                    result.Message = "该图元受文字/填充保护开关过滤，未修改（可取消勾选保护）";
                    tr.Commit();
                    return result;
                }

                ObjectId finalTargetEntityId = pickedEntityId;
                if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent && chain.Count > 0)
                {
                    int clonedCount = 0;
                    finalTargetEntityId = CloneBranchAndMapLeafEntity(db, tr, chain, pickedEntityId, undoBatch, ref clonedCount);
                    result.ClonedBlockDefs += clonedCount;
                }

                if (!finalTargetEntityId.IsNull)
                {
                    Entity targetEnt = tr.GetObject(finalTargetEntityId, OpenMode.ForRead) as Entity;
                    if (targetEnt != null)
                    {
                        ModifySingleEntity(targetEnt, db, tr, settings, targetLtId, undoBatch, result, new HashSet<ObjectId>());
                    }
                }

                RefreshAllReferencesForModifiedBlocks(db, tr, chain, settings.ScopeMode, undoBatch.RefreshRootBlockRefIds);
                tr.Commit();
                doc.Editor.Regen();
            }

            return result;
        }

        /// <summary>
        /// 穿透框选（右拉蓝框全包含 / 左拉绿框相交）修改框内块图元样式
        /// </summary>
        public static BlockStyleApplyResult ApplyToBoxSelection(
            Document doc,
            Point3d p1,
            Point3d p2,
            BlockStyleSettings settings)
        {
            return ApplyToBoxSelection(doc, p1, p2, settings, null);
        }

        /// <summary>
        /// 穿透框选（支持由 GetSelection 传入显式 Window/Crossing 标记）
        /// </summary>
        public static BlockStyleApplyResult ApplyToBoxSelection(
            Document doc,
            Point3d p1,
            Point3d p2,
            BlockStyleSettings settings,
            bool? explicitWindowMode)
        {
            BlockStyleApplyResult result = new BlockStyleApplyResult();
            BlockStyleUndoBatch undoBatch = new BlockStyleUndoBatch();
            result.UndoBatch = undoBatch;

            if (doc == null || settings == null) return result;
            if (!settings.ModifyColor && !settings.ModifyLinetype && !settings.ModifyLinetypeScale)
            {
                result.Message = "未勾选任何要修改的属性（颜色/线型/比例）";
                return result;
            }

            Editor ed = doc.Editor;
            Database db = doc.Database;
            bool isWindowMode = explicitWindowMode.HasValue ? explicitWindowMode.Value : (p2.X >= p1.X);
            double minX = Math.Min(p1.X, p2.X);
            double maxX = Math.Max(p1.X, p2.X);
            double minY = Math.Min(p1.Y, p2.Y);
            double maxY = Math.Max(p1.Y, p2.Y);

            PromptSelectionResult selRes = ed.SelectCrossingWindow(p1, p2);
            if (selRes.Status != PromptStatus.OK || selRes.Value == null || selRes.Value.Count == 0)
            {
                result.Message = "框选范围内没有可修改对象";
                return result;
            }

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId targetLtId = ObjectId.Null;
                if (settings.ModifyLinetype)
                {
                    string ltErr;
                    targetLtId = EnsureLinetypeId(db, tr, settings.TargetLinetypeName, out ltErr);
                    if (targetLtId.IsNull)
                    {
                        result.Message = ltErr;
                        tr.Commit();
                        return result;
                    }
                }

                HashSet<string> hiddenLayers = CollectHiddenLayerNames(db, tr);
                HashSet<ObjectId> modifiedEntityIds = new HashSet<ObjectId>();
                HashSet<ObjectId> visitedOuterIds = new HashSet<ObjectId>();
                Dictionary<ObjectId, ObjectId> btrCloneMap = new Dictionary<ObjectId, ObjectId>();
                HashSet<ObjectId> touchedBtrIds = new HashSet<ObjectId>();

                foreach (SelectedObject so in selRes.Value)
                {
                    if (so == null || so.ObjectId.IsNull || !visitedOuterIds.Add(so.ObjectId)) continue;
                    Entity outerEnt = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                    if (outerEnt == null || outerEnt.IsErased || !outerEnt.Visible) continue;
                    if (outerEnt is Viewport) continue;

                    string topLyr = outerEnt.Layer ?? "0";
                    if (hiddenLayers.Contains(topLyr)) continue;

                    BlockReference outerBr = outerEnt as BlockReference;
                    if (outerBr != null)
                    {
                        BlockTableRecord outerBtr = tr.GetObject(outerBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (outerBtr == null || outerBtr.IsErased) continue;
                        if (outerBtr.IsFromExternalReference || outerBtr.IsFromOverlayReference)
                        {
                            result.SkippedXrefEntities++;
                            continue;
                        }

                        undoBatch.RefreshRootBlockRefIds.Add(outerBr.ObjectId);

                        if (settings.PickMode == BlockStylePickMode.WholeBlock ||
                            settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                        {
                            // 整块 / 整块仅改内部线模式：Window 必须整块落入蓝框，Crossing 相交即命中
                            if (!IsEntityHitByBox(outerBr, Matrix3d.Identity, minX, maxX, minY, maxY, isWindowMode, tr, hiddenLayers))
                            {
                                continue;
                            }

                            ObjectId targetBtrId = outerBr.BlockTableRecord;
                            if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent)
                            {
                                int c = 0;
                                targetBtrId = EnsureExclusiveRootBlockDef(db, tr, outerBr.ObjectId, btrCloneMap, undoBatch, ref c);
                                result.ClonedBlockDefs += c;
                            }

                            if (!targetBtrId.IsNull)
                            {
                                if (settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                                {
                                    ApplyInteriorLinesToBtrRecursive(targetBtrId, db, tr, settings, targetLtId, btrCloneMap, undoBatch, result, modifiedEntityIds, 0);
                                }
                                else
                                {
                                    ApplyWholeBlockDefRecursive(targetBtrId, db, tr, settings, targetLtId, btrCloneMap, undoBatch, result, modifiedEntityIds, 0);
                                }
                                touchedBtrIds.Add(targetBtrId);
                            }
                            continue;
                        }

                        // 局部穿透框选模式
                        List<ObjectId> outerChain = new List<ObjectId>();
                        outerChain.Add(outerBr.ObjectId);
                        Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>> entityMapsPerBr =
                            new Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>>();
                        TraverseBlockBoxModify(
                            outerBr, Matrix3d.Identity, outerChain,
                            db, tr, hiddenLayers,
                            minX, maxX, minY, maxY, isWindowMode,
                            settings, targetLtId, btrCloneMap, entityMapsPerBr,
                            touchedBtrIds, modifiedEntityIds, undoBatch, result, 0);
                    }
                    else
                    {
                        // 非块独立顶层图元同样按蓝框/绿框规则直接改色改线型
                        if (IsEntityHitByBox(outerEnt, Matrix3d.Identity, minX, maxX, minY, maxY, isWindowMode, tr, hiddenLayers))
                        {
                            if (IsEntityProtected(outerEnt, settings))
                            {
                                result.SkippedProtectedEntities++;
                            }
                            else
                            {
                                ModifySingleEntity(outerEnt, db, tr, settings, targetLtId, undoBatch, result, modifiedEntityIds);
                            }
                        }
                    }
                }

                // 联动模式下，同一块定义被修改后，要同步刷新当前空间及块内所有该定义的参照显示
                if (settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName && touchedBtrIds.Count > 0)
                {
                    CollectAllReferencingBlockRefs(db, tr, touchedBtrIds, undoBatch.RefreshRootBlockRefIds);
                }

                RefreshBlockRefsInTransaction(tr, undoBatch.RefreshRootBlockRefIds);
                tr.Commit();
                ed.Regen();
            }

            return result;
        }

        /// <summary>
        /// 整块模式点选外部 BlockReference 时统一刷样式
        /// </summary>
        public static BlockStyleApplyResult ApplyToWholeBlockReference(
            Document doc,
            ObjectId blockRefId,
            BlockStyleSettings settings)
        {
            BlockStyleApplyResult result = new BlockStyleApplyResult();
            BlockStyleUndoBatch undoBatch = new BlockStyleUndoBatch();
            result.UndoBatch = undoBatch;

            if (doc == null || blockRefId.IsNull || settings == null) return result;
            if (!settings.ModifyColor && !settings.ModifyLinetype && !settings.ModifyLinetypeScale)
            {
                result.Message = "未勾选任何要修改的属性（颜色/线型/比例）";
                return result;
            }

            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId targetLtId = ObjectId.Null;
                if (settings.ModifyLinetype)
                {
                    string ltErr;
                    targetLtId = EnsureLinetypeId(db, tr, settings.TargetLinetypeName, out ltErr);
                    if (targetLtId.IsNull)
                    {
                        result.Message = ltErr;
                        tr.Commit();
                        return result;
                    }
                }

                BlockReference br = tr.GetObject(blockRefId, OpenMode.ForRead) as BlockReference;
                if (br == null || br.IsErased)
                {
                    tr.Commit();
                    return result;
                }

                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (btr == null || btr.IsErased)
                {
                    tr.Commit();
                    return result;
                }
                if (btr.IsFromExternalReference || btr.IsFromOverlayReference)
                {
                    result.SkippedXrefEntities = 1;
                    result.Message = "选中图块为外部参照 (Xref)，不可直接跨文件改色";
                    tr.Commit();
                    return result;
                }

                undoBatch.RefreshRootBlockRefIds.Add(br.ObjectId);
                Dictionary<ObjectId, ObjectId> cloneMap = new Dictionary<ObjectId, ObjectId>();
                ObjectId targetBtrId = br.BlockTableRecord;

                if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent)
                {
                    int c = 0;
                    targetBtrId = EnsureExclusiveRootBlockDef(db, tr, br.ObjectId, cloneMap, undoBatch, ref c);
                    result.ClonedBlockDefs += c;
                }

                HashSet<ObjectId> modifiedIds = new HashSet<ObjectId>();
                if (settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                {
                    ApplyInteriorLinesToBtrRecursive(targetBtrId, db, tr, settings, targetLtId, cloneMap, undoBatch, result, modifiedIds, 0);
                }
                else
                {
                    ApplyWholeBlockDefRecursive(targetBtrId, db, tr, settings, targetLtId, cloneMap, undoBatch, result, modifiedIds, 0);
                }

                if (settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName)
                {
                    HashSet<ObjectId> touched = new HashSet<ObjectId>();
                    touched.Add(targetBtrId);
                    CollectAllReferencingBlockRefs(db, tr, touched, undoBatch.RefreshRootBlockRefIds);
                }

                RefreshBlockRefsInTransaction(tr, undoBatch.RefreshRootBlockRefIds);
                tr.Commit();
                doc.Editor.Regen();
            }

            return result;
        }

        /// <summary>
        /// 模式 K：点选 1 根样板内部线，智能识别同一块内同层同色（且非外包络轮廓）的全部同类内部线条并批量修改
        /// </summary>
        public static BlockStyleApplyResult ApplySimilarInteriorLines(
            Document doc,
            ObjectId seedEntityId,
            ObjectId[] containersOutermostOrInnermost,
            BlockStyleSettings settings)
        {
            BlockStyleApplyResult result = new BlockStyleApplyResult();
            BlockStyleUndoBatch undoBatch = new BlockStyleUndoBatch();
            result.UndoBatch = undoBatch;

            if (doc == null || seedEntityId.IsNull || settings == null) return result;
            if (!settings.ModifyColor && !settings.ModifyLinetype && !settings.ModifyLinetypeScale)
            {
                result.Message = "未勾选任何要修改的属性（颜色/线型/比例）";
                return result;
            }

            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId targetLtId = ObjectId.Null;
                if (settings.ModifyLinetype)
                {
                    string ltErr;
                    targetLtId = EnsureLinetypeId(db, tr, settings.TargetLinetypeName, out ltErr);
                    if (targetLtId.IsNull)
                    {
                        result.Message = ltErr;
                        tr.Commit();
                        return result;
                    }
                }

                Entity rawSeed = tr.GetObject(seedEntityId, OpenMode.ForRead) as Entity;
                if (rawSeed == null || rawSeed.IsErased)
                {
                    tr.Commit();
                    return result;
                }

                if (rawSeed.Database != db || IsAnyContainerXref(containersOutermostOrInnermost, tr))
                {
                    result.SkippedXrefEntities = 1;
                    result.Message = "命中图元属于外部参照 (Xref)，不可直接改色";
                    tr.Commit();
                    return result;
                }

                if (IsEntityProtected(rawSeed, settings))
                {
                    result.SkippedProtectedEntities++;
                    result.Message = "点中的图元受【保文字/跳填充】过滤，未执行同行识别";
                    tr.Commit();
                    return result;
                }

                List<ObjectId> chain = NormalizeContainerChain(containersOutermostOrInnermost, tr);
                if (chain.Count > 0)
                {
                    undoBatch.RefreshRootBlockRefIds.Add(chain[0]);
                }

                ObjectId workingSeedId = seedEntityId;
                if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent && chain.Count > 0)
                {
                    int clonedCount = 0;
                    workingSeedId = CloneBranchAndMapLeafEntity(db, tr, chain, seedEntityId, undoBatch, ref clonedCount);
                    result.ClonedBlockDefs += clonedCount;
                }

                Entity seedEnt = tr.GetObject(workingSeedId, OpenMode.ForRead) as Entity;
                if (seedEnt == null || seedEnt.OwnerId.IsNull)
                {
                    tr.Commit();
                    return result;
                }

                ObjectId ownerBtrId = seedEnt.OwnerId;
                BlockTableRecord ownerBtr = tr.GetObject(ownerBtrId, OpenMode.ForRead) as BlockTableRecord;
                if (ownerBtr == null || ownerBtr.IsErased)
                {
                    tr.Commit();
                    return result;
                }

                string seedLayer = seedEnt.Layer ?? "0";
                AcadColor seedColor = seedEnt.Color;
                Point2d seedMid = GetEntityCenterOrMid2D(seedEnt);
                double seedDiag = GetEntityDiag2D(seedEnt);

                // 提取闭合主外轮廓，保护包络在种子外围的闭合大轮廓不因撞色而被误改
                List<BoundaryLoop2D> outerLoops;
                HashSet<ObjectId> protectedOuterIds;
                ExtractPrimaryOuterLoops(ownerBtr, tr, out outerLoops, out protectedOuterIds);

                HashSet<ObjectId> modifiedIds = new HashSet<ObjectId>();
                List<ObjectId> candidates = new List<ObjectId>();
                foreach (ObjectId cid in ownerBtr) candidates.Add(cid);

                foreach (ObjectId cid in candidates)
                {
                    Entity cand = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                    if (cand == null || cand.IsErased || !cand.Visible) continue;
                    if (cand is AttributeDefinition || cand is Viewport || cand is BlockReference) continue;

                    if (!string.Equals(cand.Layer ?? "0", seedLayer, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!AreAcadColorsEquivalent(cand.Color, seedColor)) continue;

                    if (IsEntityProtected(cand, settings))
                    {
                        result.SkippedProtectedEntities++;
                        continue;
                    }

                    // 外轮廓防误伤：非种子本身且属于主外轮廓（尤其当其包裹了种子线或尺度明显远大于零碎纹理）
                    if (cand.ObjectId != seedEnt.ObjectId && protectedOuterIds.Contains(cand.ObjectId))
                    {
                        double candDiag = GetEntityDiag2D(cand);
                        if (candDiag > Math.Max(seedDiag * 2.2, 1e-3) || IsPointInsideAnyLoop(seedMid, outerLoops))
                        {
                            continue;
                        }
                    }

                    ModifySingleEntity(cand, db, tr, settings, targetLtId, undoBatch, result, modifiedIds);
                }

                RefreshAllReferencesForModifiedBlocks(db, tr, chain, settings.ScopeMode, undoBatch.RefreshRootBlockRefIds);
                tr.Commit();
                doc.Editor.Regen();
            }

            return result;
        }

        /// <summary>
        /// 从图面任意图元（穿透块内或块外）吸取真实样式（含 ByLayer/ByBlock 还原为显式图层样式还是直接原样吸取）
        /// </summary>
        public static bool SampleStyleFromNestedPick(
            Document doc,
            ObjectId pickedId,
            out AcadColor sampledColor,
            out string sampledLinetype,
            out double sampledLtScale,
            out string sourceDesc)
        {
            sampledColor = null;
            sampledLinetype = "Continuous";
            sampledLtScale = 1.0;
            sourceDesc = "";

            if (doc == null || pickedId.IsNull) return false;
            Database db = doc.Database;

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Entity ent = tr.GetObject(pickedId, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased)
                {
                    tr.Commit();
                    return false;
                }

                Database entDb = ent.Database ?? db;
                using (Transaction entTr = (entDb == db) ? null : entDb.TransactionManager.StartTransaction())
                {
                    Transaction activeTr = entTr ?? tr;
                    Entity readEnt = (entDb == db) ? ent : (activeTr.GetObject(pickedId, OpenMode.ForRead) as Entity);
                    if (readEnt == null)
                    {
                        if (entTr != null) entTr.Commit();
                        tr.Commit();
                        return false;
                    }

                    // 优先保留图元真实属性；若为 ByLayer，解析其所在图层的真实颜色/线型以便刷到其它图层也一致
                    sampledColor = readEnt.Color;
                    if (sampledColor != null && sampledColor.IsByLayer && !readEnt.LayerId.IsNull)
                    {
                        LayerTableRecord ltr = activeTr.GetObject(readEnt.LayerId, OpenMode.ForRead) as LayerTableRecord;
                        if (ltr != null) sampledColor = ltr.Color;
                    }

                    sampledLinetype = readEnt.Linetype ?? "ByLayer";
                    if (string.Equals(sampledLinetype, "ByLayer", StringComparison.OrdinalIgnoreCase) && !readEnt.LayerId.IsNull)
                    {
                        LayerTableRecord ltr = activeTr.GetObject(readEnt.LayerId, OpenMode.ForRead) as LayerTableRecord;
                        if (ltr != null && !ltr.LinetypeObjectId.IsNull)
                        {
                            LinetypeTableRecord ltRec = activeTr.GetObject(ltr.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord;
                            if (ltRec != null && !string.IsNullOrEmpty(ltRec.Name)) sampledLinetype = ltRec.Name;
                        }
                    }

                    sampledLtScale = readEnt.LinetypeScale;
                    if (sampledLtScale <= 0) sampledLtScale = 1.0;

                    sourceDesc = string.Format("{0} (图层: {1})", readEnt.GetType().Name, readEnt.Layer);
                    if (entTr != null) entTr.Commit();
                }

                tr.Commit();
            }

            return sampledColor != null;
        }

        /// <summary>
        /// 撤销上一步批量修改（U 键或界面撤销按钮）
        /// </summary>
        public static bool UndoBatch(Document doc, BlockStyleUndoBatch batch)
        {
            if (doc == null || batch == null) return false;
            Database db = doc.Database;

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // 1. 先还原实体原有属性
                for (int i = batch.EntitySnapshots.Count - 1; i >= 0; i--)
                {
                    EntityStyleSnapshot snap = batch.EntitySnapshots[i];
                    if (snap.EntityId.IsNull) continue;
                    Entity ent = tr.GetObject(snap.EntityId, OpenMode.ForWrite, false, true) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    try
                    {
                        if (snap.OldColor != null) ent.Color = snap.OldColor;
                        if (!snap.OldLinetypeId.IsNull) ent.LinetypeId = snap.OldLinetypeId;
                        if (snap.OldLinetypeScale > 0) ent.LinetypeScale = snap.OldLinetypeScale;
                        ent.RecordGraphicsModified(true);
                    }
                    catch { }
                }

                // 2. 若独占克隆过块参照，将块参照挂回旧块定义
                for (int i = batch.BlockRebinds.Count - 1; i >= 0; i--)
                {
                    BlockRefRebindSnapshot rb = batch.BlockRebinds[i];
                    if (rb.BlockRefId.IsNull || rb.OldBlockTableRecordId.IsNull) continue;
                    BlockReference br = tr.GetObject(rb.BlockRefId, OpenMode.ForWrite, false, true) as BlockReference;
                    if (br == null || br.IsErased) continue;
                    try
                    {
                        br.BlockTableRecord = rb.OldBlockTableRecordId;
                        br.RecordGraphicsModified(true);
                    }
                    catch { }
                }

                RefreshBlockRefsInTransaction(tr, batch.RefreshRootBlockRefIds);
                tr.Commit();
                doc.Editor.Regen();
            }

            return true;
        }

        #region 内部穿透遍历、克隆与几何盒判定

        private static void TraverseBlockBoxModify(
            BlockReference curBr,
            Matrix3d parentXform,
            List<ObjectId> chainFromRoot,
            Database db,
            Transaction tr,
            HashSet<string> hiddenLayers,
            double minX, double maxX, double minY, double maxY,
            bool isWindowMode,
            BlockStyleSettings settings,
            ObjectId targetLtId,
            Dictionary<ObjectId, ObjectId> btrCloneMap,
            Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>> entityMapsPerBr,
            HashSet<ObjectId> touchedBtrIds,
            HashSet<ObjectId> modifiedEntityIds,
            BlockStyleUndoBatch undoBatch,
            BlockStyleApplyResult result,
            int depth)
        {
            if (curBr == null || depth > 8) return;
            BlockTableRecord curBtr = tr.GetObject(curBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (curBtr == null || curBtr.IsErased) return;
            if (curBtr.IsFromExternalReference || curBtr.IsFromOverlayReference)
            {
                result.SkippedXrefEntities++;
                return;
            }

            Matrix3d combinedXform = parentXform * curBr.BlockTransform;

            // 先快照子节点 ID（避免独占克隆或改属性期间修改集合导致遍历异常）
            List<ObjectId> childIds = new List<ObjectId>();
            foreach (ObjectId cid in curBtr) childIds.Add(cid);

            foreach (ObjectId cid in childIds)
            {
                Entity sub = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                if (sub == null || sub.IsErased || !sub.Visible) continue;
                if (sub is AttributeDefinition || sub is Viewport) continue;

                string normLyr = sub.Layer ?? "0";
                if (!string.Equals(normLyr, "0", StringComparison.OrdinalIgnoreCase) && hiddenLayers.Contains(normLyr)) continue;

                BlockReference nestedBr = sub as BlockReference;
                if (nestedBr != null)
                {
                    List<ObjectId> subChain = new List<ObjectId>(chainFromRoot);
                    subChain.Add(nestedBr.ObjectId);
                    TraverseBlockBoxModify(
                        nestedBr, combinedXform, subChain,
                        db, tr, hiddenLayers,
                        minX, maxX, minY, maxY, isWindowMode,
                        settings, targetLtId, btrCloneMap, entityMapsPerBr,
                        touchedBtrIds, modifiedEntityIds, undoBatch, result, depth + 1);
                    continue;
                }

                if (!IsEntityHitByBox(sub, combinedXform, minX, maxX, minY, maxY, isWindowMode, tr, hiddenLayers))
                {
                    continue;
                }

                if (IsEntityProtected(sub, settings))
                {
                    result.SkippedProtectedEntities++;
                    continue;
                }

                ObjectId targetEntId = sub.ObjectId;
                if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent)
                {
                    int clonedCount = 0;
                    targetEntId = EnsureExclusiveEntityAlongChain(db, tr, chainFromRoot, sub.ObjectId, btrCloneMap, entityMapsPerBr, undoBatch, ref clonedCount);
                    result.ClonedBlockDefs += clonedCount;
                }
                else
                {
                    touchedBtrIds.Add(curBtr.ObjectId);
                }

                if (!targetEntId.IsNull)
                {
                    Entity targetEnt = tr.GetObject(targetEntId, OpenMode.ForRead) as Entity;
                    if (targetEnt != null)
                    {
                        ModifySingleEntity(targetEnt, db, tr, settings, targetLtId, undoBatch, result, modifiedEntityIds);
                    }
                }
            }
        }

        private static void ApplyWholeBlockDefRecursive(
            ObjectId btrId,
            Database db,
            Transaction tr,
            BlockStyleSettings settings,
            ObjectId targetLtId,
            Dictionary<ObjectId, ObjectId> cloneMap,
            BlockStyleUndoBatch undoBatch,
            BlockStyleApplyResult result,
            HashSet<ObjectId> modifiedEntityIds,
            int depth)
        {
            if (btrId.IsNull || depth > 8) return;
            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsErased) return;
            if (btr.IsFromExternalReference || btr.IsFromOverlayReference)
            {
                result.SkippedXrefEntities++;
                return;
            }

            List<ObjectId> childIds = new List<ObjectId>();
            foreach (ObjectId id in btr) childIds.Add(id);

            foreach (ObjectId id in childIds)
            {
                Entity sub = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (sub == null || sub.IsErased || !sub.Visible) continue;
                if (sub is AttributeDefinition || sub is Viewport) continue;

                BlockReference childBr = sub as BlockReference;
                if (childBr != null)
                {
                    ObjectId childBtrId = childBr.BlockTableRecord;
                    if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent)
                    {
                        int c = 0;
                        childBtrId = EnsureExclusiveRootBlockDef(db, tr, childBr.ObjectId, cloneMap, undoBatch, ref c);
                        result.ClonedBlockDefs += c;
                    }
                    ApplyWholeBlockDefRecursive(childBtrId, db, tr, settings, targetLtId, cloneMap, undoBatch, result, modifiedEntityIds, depth + 1);
                    continue;
                }

                if (IsEntityProtected(sub, settings))
                {
                    result.SkippedProtectedEntities++;
                    continue;
                }

                ModifySingleEntity(sub, db, tr, settings, targetLtId, undoBatch, result, modifiedEntityIds);
            }
        }

        private static void ModifySingleEntity(
            Entity ent,
            Database db,
            Transaction tr,
            BlockStyleSettings settings,
            ObjectId targetLtId,
            BlockStyleUndoBatch undoBatch,
            BlockStyleApplyResult result,
            HashSet<ObjectId> modifiedEntityIds)
        {
            if (ent == null || ent.IsErased) return;
            if (modifiedEntityIds != null && !modifiedEntityIds.Add(ent.ObjectId)) return;

            ent.UpgradeOpen();

            // 记下撤销快照
            EntityStyleSnapshot snap = new EntityStyleSnapshot();
            snap.EntityId = ent.ObjectId;
            snap.OldColor = ent.Color;
            snap.OldLinetypeId = ent.LinetypeId;
            snap.OldLinetypeScale = ent.LinetypeScale;
            undoBatch.EntitySnapshots.Add(snap);

            if (settings.ModifyColor && settings.TargetColor != null)
            {
                ent.Color = settings.TargetColor;
            }
            if (settings.ModifyLinetype && !targetLtId.IsNull)
            {
                ent.LinetypeId = targetLtId;
            }
            if (settings.ModifyLinetypeScale && settings.TargetLinetypeScale > 0)
            {
                ent.LinetypeScale = settings.TargetLinetypeScale;
            }

            ent.RecordGraphicsModified(true);
            result.ModifiedEntities++;
            undoBatch.ModifiedCount++;
        }

        private static bool IsEntityProtected(Entity ent, BlockStyleSettings settings)
        {
            if (ent == null || settings == null) return false;

            if (settings.ProtectTextAndDimension)
            {
                if (ent is DBText || ent is MText || ent is Dimension || ent is Leader ||
                    ent is MLeader || ent is AttributeReference || ent is AttributeDefinition ||
                    ent is Table || ent is FeatureControlFrame)
                {
                    return true;
                }
            }

            if (settings.ProtectHatch && ent is Hatch)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 沿 [外层BlockRef -> ... -> 内层BlockRef] 链路按需克隆并映射到最终实体 ID（每层只克隆一次，兼容框选批改）
        /// </summary>
        private static ObjectId EnsureExclusiveEntityAlongChain(
            Database db,
            Transaction tr,
            List<ObjectId> chainFromRoot,
            ObjectId leafEntityId,
            Dictionary<ObjectId, ObjectId> clonedBtrByOriginalBrId,
            Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>> entityMapsPerBr,
            BlockStyleUndoBatch undoBatch,
            ref int clonedCount)
        {
            if (chainFromRoot == null || chainFromRoot.Count == 0) return leafEntityId;

            ObjectId currentLeafOrChild = leafEntityId;
            ObjectId activeContainerBrId = chainFromRoot[0];
            Dictionary<ObjectId, ObjectId> entityMap = null;

            for (int i = 0; i < chainFromRoot.Count; i++)
            {
                ObjectId curBrId = activeContainerBrId;
                BlockReference curBr = tr.GetObject(curBrId, OpenMode.ForRead) as BlockReference;
                if (curBr == null || curBr.IsErased) return ObjectId.Null;

                ObjectId clonedBtrId;
                if (!clonedBtrByOriginalBrId.TryGetValue(curBrId, out clonedBtrId))
                {
                    entityMap = new Dictionary<ObjectId, ObjectId>();
                    clonedBtrId = CloneBlockDefinitionIntoNew(db, tr, curBr.BlockTableRecord, entityMap);
                    if (clonedBtrId.IsNull) return ObjectId.Null;

                    clonedBtrByOriginalBrId[curBrId] = clonedBtrId;
                    entityMapsPerBr[curBrId] = entityMap;
                    clonedCount++;

                    undoBatch.BlockRebinds.Add(new BlockRefRebindSnapshot
                    {
                        BlockRefId = curBrId,
                        OldBlockTableRecordId = curBr.BlockTableRecord
                    });
                    curBr.UpgradeOpen();
                    curBr.BlockTableRecord = clonedBtrId;
                    curBr.RecordGraphicsModified(true);
                }
                else
                {
                    entityMapsPerBr.TryGetValue(curBrId, out entityMap);
                }

                if (i + 1 < chainFromRoot.Count)
                {
                    ObjectId origChildBrId = chainFromRoot[i + 1];
                    if (entityMap != null && entityMap.ContainsKey(origChildBrId))
                    {
                        activeContainerBrId = entityMap[origChildBrId];
                    }
                    else
                    {
                        return ObjectId.Null;
                    }
                }
                else
                {
                    if (entityMap != null && entityMap.ContainsKey(currentLeafOrChild))
                    {
                        return entityMap[currentLeafOrChild];
                    }
                }
            }

            return ObjectId.Null;
        }

        private static ObjectId CloneBranchAndMapLeafEntity(
            Database db,
            Transaction tr,
            List<ObjectId> chainFromRoot,
            ObjectId leafEntityId,
            BlockStyleUndoBatch undoBatch,
            ref int clonedCount)
        {
            Dictionary<ObjectId, ObjectId> cloneMap = new Dictionary<ObjectId, ObjectId>();
            Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>> entityMaps = new Dictionary<ObjectId, Dictionary<ObjectId, ObjectId>>();
            return EnsureExclusiveEntityAlongChain(db, tr, chainFromRoot, leafEntityId, cloneMap, entityMaps, undoBatch, ref clonedCount);
        }

        private static ObjectId EnsureExclusiveRootBlockDef(
            Database db,
            Transaction tr,
            ObjectId brId,
            Dictionary<ObjectId, ObjectId> cloneMap,
            BlockStyleUndoBatch undoBatch,
            ref int clonedCount)
        {
            ObjectId clonedBtrId;
            if (cloneMap.TryGetValue(brId, out clonedBtrId))
            {
                return clonedBtrId;
            }

            BlockReference br = tr.GetObject(brId, OpenMode.ForRead) as BlockReference;
            if (br == null || br.IsErased) return ObjectId.Null;

            Dictionary<ObjectId, ObjectId> dummyMap = new Dictionary<ObjectId, ObjectId>();
            clonedBtrId = CloneBlockDefinitionIntoNew(db, tr, br.BlockTableRecord, dummyMap);
            if (clonedBtrId.IsNull) return ObjectId.Null;

            cloneMap[brId] = clonedBtrId;
            clonedCount++;

            undoBatch.BlockRebinds.Add(new BlockRefRebindSnapshot
            {
                BlockRefId = brId,
                OldBlockTableRecordId = br.BlockTableRecord
            });

            br.UpgradeOpen();
            br.BlockTableRecord = clonedBtrId;
            br.RecordGraphicsModified(true);
            return clonedBtrId;
        }

        private static ObjectId CloneBlockDefinitionIntoNew(
            Database db,
            Transaction tr,
            ObjectId sourceBtrId,
            Dictionary<ObjectId, ObjectId> oldToNewEntityIds)
        {
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
            BlockTableRecord srcBtr = tr.GetObject(sourceBtrId, OpenMode.ForRead) as BlockTableRecord;
            if (srcBtr == null || srcBtr.IsErased) return ObjectId.Null;

            string baseName = srcBtr.Name ?? "XY_BLK";
            if (baseName.StartsWith("*")) baseName = "XY_BLK";
            int idx = 1;
            string newName = baseName + "_KYS_" + idx;
            while (bt.Has(newName))
            {
                idx++;
                newName = baseName + "_KYS_" + idx;
            }

            BlockTableRecord newBtr = new BlockTableRecord();
            newBtr.Name = newName;
            newBtr.Origin = srcBtr.Origin;
            newBtr.Units = srcBtr.Units;
            newBtr.Explodable = srcBtr.Explodable;
            newBtr.BlockScaling = srcBtr.BlockScaling;

            ObjectId newBtrId = bt.Add(newBtr);
            tr.AddNewlyCreatedDBObject(newBtr, true);

            foreach (ObjectId oldId in srcBtr)
            {
                Entity srcEnt = tr.GetObject(oldId, OpenMode.ForRead) as Entity;
                if (srcEnt == null || srcEnt.IsErased) continue;
                try
                {
                    Entity clonedEnt = srcEnt.Clone() as Entity;
                    if (clonedEnt != null)
                    {
                        ObjectId newEntId = newBtr.AppendEntity(clonedEnt);
                        tr.AddNewlyCreatedDBObject(clonedEnt, true);
                        oldToNewEntityIds[oldId] = newEntId;
                    }
                }
                catch { }
            }

            return newBtrId;
        }

        private static bool IsAnyContainerXref(ObjectId[] containers, Transaction tr)
        {
            if (containers == null) return false;
            foreach (ObjectId id in containers)
            {
                if (id.IsNull) continue;
                BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                if (br == null) continue;
                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (btr != null && (btr.IsFromExternalReference || btr.IsFromOverlayReference))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// GetContainers() 返回由内向外或由外向内因版本略有差异，利用 OwnerId 明确规范为 [最外层 -> ... -> 最内层]
        /// </summary>
        private static List<ObjectId> NormalizeContainerChain(ObjectId[] containers, Transaction tr)
        {
            List<ObjectId> list = new List<ObjectId>();
            if (containers == null || containers.Length == 0) return list;

            // 先过滤有效 BlockReference
            foreach (ObjectId id in containers)
            {
                if (!id.IsNull) list.Add(id);
            }
            if (list.Count <= 1) return list;

            // 检测第一个元素是否为最内层（即最后一个元素的 Owner 是 BlockTableRecord 模型/图纸空间）
            Entity first = tr.GetObject(list[0], OpenMode.ForRead) as Entity;
            Entity last = tr.GetObject(list[list.Count - 1], OpenMode.ForRead) as Entity;
            if (first != null && last != null)
            {
                BlockTableRecord lastOwner = tr.GetObject(last.OwnerId, OpenMode.ForRead) as BlockTableRecord;
                if (lastOwner != null && lastOwner.IsLayout)
                {
                    // last 是最外层，翻转成为 [最外层 -> ... -> 最内层]
                    list.Reverse();
                }
            }
            return list;
        }

        private static void RefreshAllReferencesForModifiedBlocks(
            Database db,
            Transaction tr,
            List<ObjectId> chainFromRoot,
            BlockEditScopeMode scope,
            HashSet<ObjectId> refreshIds)
        {
            if (chainFromRoot == null || chainFromRoot.Count == 0) return;
            foreach (ObjectId id in chainFromRoot) refreshIds.Add(id);

            if (scope == BlockEditScopeMode.LinkedAllSameName)
            {
                HashSet<ObjectId> btrIds = new HashSet<ObjectId>();
                foreach (ObjectId brId in chainFromRoot)
                {
                    BlockReference br = tr.GetObject(brId, OpenMode.ForRead) as BlockReference;
                    if (br != null && !br.BlockTableRecord.IsNull) btrIds.Add(br.BlockTableRecord);
                }
                CollectAllReferencingBlockRefs(db, tr, btrIds, refreshIds);
            }

            RefreshBlockRefsInTransaction(tr, refreshIds);
        }

        private static void CollectAllReferencingBlockRefs(
            Database db,
            Transaction tr,
            HashSet<ObjectId> btrIds,
            HashSet<ObjectId> collectRefIds)
        {
            foreach (ObjectId btrId in btrIds)
            {
                BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                if (btr == null) continue;
                try
                {
                    ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, true);
                    foreach (ObjectId refId in refIds) collectRefIds.Add(refId);
                }
                catch { }
            }
        }

        private static void RefreshBlockRefsInTransaction(Transaction tr, HashSet<ObjectId> refIds)
        {
            if (refIds == null) return;
            foreach (ObjectId id in refIds)
            {
                if (id.IsNull) continue;
                BlockReference br = tr.GetObject(id, OpenMode.ForWrite, false, true) as BlockReference;
                if (br != null && !br.IsErased)
                {
                    try { br.RecordGraphicsModified(true); } catch { }
                }
            }
        }

        private static HashSet<string> CollectHiddenLayerNames(Database db, Transaction tr)
        {
            HashSet<string> hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in lt)
            {
                LayerTableRecord ltr = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                if (ltr != null && (ltr.IsOff || ltr.IsFrozen || ltr.IsLocked))
                {
                    hidden.Add(ltr.Name);
                }
            }
            return hidden;
        }

        private static bool IsEntityHitByBox(
            Entity ent,
            Matrix3d worldXform,
            double minX, double maxX, double minY, double maxY,
            bool isWindowMode,
            Transaction tr,
            HashSet<string> hiddenLayers)
        {
            if (ent == null || ent.IsErased || !ent.Visible) return false;
            Extents3d? extOpt = TryGetTransformedExtents(ent, worldXform);
            if (!extOpt.HasValue) return false;
            Extents3d wb = extOpt.Value;
            const double tol = 1e-4;

            if (isWindowMode)
            {
                return wb.MinPoint.X >= minX - tol && wb.MaxPoint.X <= maxX + tol &&
                       wb.MinPoint.Y >= minY - tol && wb.MaxPoint.Y <= maxY + tol;
            }

            if (wb.MaxPoint.X < minX - tol || wb.MinPoint.X > maxX + tol ||
                wb.MaxPoint.Y < minY - tol || wb.MinPoint.Y > maxY + tol)
            {
                return false;
            }

            if (wb.MinPoint.X >= minX && wb.MaxPoint.X <= maxX &&
                wb.MinPoint.Y >= minY && wb.MaxPoint.Y <= maxY)
            {
                return true;
            }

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
                        string cLyr = cEnt.Layer ?? "0";
                        if (!string.Equals(cLyr, "0", StringComparison.OrdinalIgnoreCase) && hiddenLayers.Contains(cLyr)) continue;
                        if (IsEntityHitByBox(cEnt, subMat, minX, maxX, minY, maxY, false, tr, hiddenLayers)) return true;
                    }
                }
                return false;
            }

            return true;
        }

        private static Extents3d? TryGetTransformedExtents(Entity ent, Matrix3d xform)
        {
            try
            {
                Extents3d ext = ent.GeometricExtents;
                if (!xform.IsEqualTo(Matrix3d.Identity))
                {
                    ext.TransformBy(xform);
                }
                return ext;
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
            int c1 = ComputeOutCode(x1, y1, minX, maxX, minY, maxY);
            int c2 = ComputeOutCode(x2, y2, minX, maxX, minY, maxY);

            while (true)
            {
                if ((c1 | c2) == 0) return true;
                if ((c1 & c2) != 0) return false;

                int cOut = (c1 != 0) ? c1 : c2;
                double x = 0, y = 0;

                if ((cOut & 8) != 0)
                {
                    x = x1 + (x2 - x1) * (maxY - y1) / (y2 - y1);
                    y = maxY;
                }
                else if ((cOut & 4) != 0)
                {
                    x = x1 + (x2 - x1) * (minY - y1) / (y2 - y1);
                    y = minY;
                }
                else if ((cOut & 2) != 0)
                {
                    y = y1 + (y2 - y1) * (maxX - x1) / (x2 - x1);
                    x = maxX;
                }
                else if ((cOut & 1) != 0)
                {
                    y = y1 + (y2 - y1) * (minX - x1) / (x2 - x1);
                    x = minX;
                }

                if (cOut == c1)
                {
                    x1 = x; y1 = y;
                    c1 = ComputeOutCode(x1, y1, minX, maxX, minY, maxY);
                }
                else
                {
                    x2 = x; y2 = y;
                    c2 = ComputeOutCode(x2, y2, minX, maxX, minY, maxY);
                }
            }
        }

        private static int ComputeOutCode(double x, double y, double minX, double maxX, double minY, double maxY)
        {
            int code = 0;
            if (x < minX) code |= 1;
            else if (x > maxX) code |= 2;
            if (y < minY) code |= 4;
            else if (y > maxY) code |= 8;
            return code;
        }

        #endregion

        #region 智能内部线拓扑识别引擎（闭合边界环 + 开放轮廓链 + 凸包兜底 + 内部严格判定）

        private class BoundaryLoop2D
        {
            public List<Point2d> Polygon = new List<Point2d>();
            public double MinX;
            public double MaxX;
            public double MinY;
            public double MaxY;
            public double Area;
            public double Diag;
            public HashSet<ObjectId> SourceIds = new HashSet<ObjectId>();
        }

        private class OpenEdge2D
        {
            public Point2d A;
            public Point2d B;
            public List<Point2d> PathPts;
            public ObjectId SourceId;
        }

        private static void ApplyInteriorLinesToBtrRecursive(
            ObjectId btrId,
            Database db,
            Transaction tr,
            BlockStyleSettings settings,
            ObjectId targetLtId,
            Dictionary<ObjectId, ObjectId> cloneMap,
            BlockStyleUndoBatch undoBatch,
            BlockStyleApplyResult result,
            HashSet<ObjectId> modifiedEntityIds,
            int depth)
        {
            if (btrId.IsNull || depth > 8) return;
            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsErased) return;
            if (btr.IsFromExternalReference || btr.IsFromOverlayReference)
            {
                result.SkippedXrefEntities++;
                return;
            }

            List<BoundaryLoop2D> primaryOuterLoops;
            HashSet<ObjectId> protectedBoundaryIds;
            ExtractPrimaryOuterLoops(btr, tr, out primaryOuterLoops, out protectedBoundaryIds);

            List<Point2d> convexHull = null;
            double hullDiag = 0;
            if (primaryOuterLoops.Count == 0)
            {
                convexHull = BuildBtrConvexHull2D(btr, tr, out hullDiag);
            }

            List<ObjectId> childIds = new List<ObjectId>();
            foreach (ObjectId id in btr) childIds.Add(id);

            foreach (ObjectId id in childIds)
            {
                Entity sub = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (sub == null || sub.IsErased || !sub.Visible) continue;
                if (sub is AttributeDefinition || sub is Viewport) continue;

                // 跳过本身就是主外轮廓边界的图元
                if (protectedBoundaryIds.Contains(sub.ObjectId))
                {
                    continue;
                }

                BlockReference childBr = sub as BlockReference;
                if (childBr != null)
                {
                    // 仅当嵌套子块完整处于主外轮廓环内部时，才将其视为内部装饰子块并向内修改；
                    // 位于主轮廓外围的独立子块（如圆桌周围一圈椅子）保持原样绝不误伤！
                    if (primaryOuterLoops.Count > 0 && IsBlockRefInsideAnyLoop(childBr, primaryOuterLoops))
                    {
                        ObjectId childBtrId = childBr.BlockTableRecord;
                        if (settings.ScopeMode == BlockEditScopeMode.ExclusiveCloneCurrent)
                        {
                            int c = 0;
                            childBtrId = EnsureExclusiveRootBlockDef(db, tr, childBr.ObjectId, cloneMap, undoBatch, ref c);
                            result.ClonedBlockDefs += c;
                        }
                        ApplyWholeBlockDefRecursive(childBtrId, db, tr, settings, targetLtId, cloneMap, undoBatch, result, modifiedEntityIds, depth + 1);
                    }
                    continue;
                }

                if (!IsEntityInteriorClassified(sub, primaryOuterLoops, convexHull, hullDiag))
                {
                    continue;
                }

                if (IsEntityProtected(sub, settings))
                {
                    result.SkippedProtectedEntities++;
                    continue;
                }

                ModifySingleEntity(sub, db, tr, settings, targetLtId, undoBatch, result, modifiedEntityIds);
            }
        }

        private static void ExtractPrimaryOuterLoops(
            BlockTableRecord btr,
            Transaction tr,
            out List<BoundaryLoop2D> primaryOuterLoops,
            out HashSet<ObjectId> protectedBoundaryIds)
        {
            List<BoundaryLoop2D> allLoops = new List<BoundaryLoop2D>();
            List<OpenEdge2D> openEdges = new List<OpenEdge2D>();

            foreach (ObjectId id in btr)
            {
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased || !ent.Visible) continue;
                if (ent is AttributeDefinition || ent is Viewport || ent is BlockReference) continue;

                Circle cir = ent as Circle;
                if (cir != null && cir.Radius > 1e-4)
                {
                    List<Point2d> pts = SampleCurvePoints2D(cir, 32);
                    BoundaryLoop2D loop = CreateLoopFromPoints(pts, ent.ObjectId);
                    if (loop != null)
                    {
                        loop.Area = Math.PI * cir.Radius * cir.Radius;
                        allLoops.Add(loop);
                    }
                    continue;
                }

                Ellipse ell = ent as Ellipse;
                if (ell != null && ell.Closed)
                {
                    List<Point2d> pts = SampleCurvePoints2D(ell, 32);
                    BoundaryLoop2D loop = CreateLoopFromPoints(pts, ent.ObjectId);
                    if (loop != null) allLoops.Add(loop);
                    continue;
                }

                Polyline pl = ent as Polyline;
                if (pl != null)
                {
                    if (pl.NumberOfVertices >= 3 && (pl.Closed || pl.StartPoint.DistanceTo(pl.EndPoint) < 1e-2))
                    {
                        List<Point2d> pts = SamplePolylineLoop2D(pl);
                        BoundaryLoop2D loop = CreateLoopFromPoints(pts, ent.ObjectId);
                        if (loop != null) allLoops.Add(loop);
                    }
                    else if (pl.NumberOfVertices >= 2)
                    {
                        List<Point2d> pts = SamplePolylineLoop2D(pl);
                        if (pts.Count >= 2)
                        {
                            openEdges.Add(new OpenEdge2D
                            {
                                A = pts[0],
                                B = pts[pts.Count - 1],
                                PathPts = pts,
                                SourceId = ent.ObjectId
                            });
                        }
                    }
                    continue;
                }

                Line ln = ent as Line;
                if (ln != null && ln.Length > 1e-4)
                {
                    Point2d a = new Point2d(ln.StartPoint.X, ln.StartPoint.Y);
                    Point2d b = new Point2d(ln.EndPoint.X, ln.EndPoint.Y);
                    openEdges.Add(new OpenEdge2D { A = a, B = b, PathPts = new List<Point2d> { a, b }, SourceId = ent.ObjectId });
                    continue;
                }

                Arc arc = ent as Arc;
                if (arc != null)
                {
                    List<Point2d> pts = SampleCurvePoints2D(arc, 10);
                    if (pts.Count >= 2)
                    {
                        openEdges.Add(new OpenEdge2D { A = pts[0], B = pts[pts.Count - 1], PathPts = pts, SourceId = ent.ObjectId });
                    }
                }
            }

            // 对未直接闭合的独立线段/圆弧尝试端到端拼成闭合边界环
            if (openEdges.Count >= 3 && openEdges.Count <= 400)
            {
                ExtractClosedCyclesFromOpenEdges(openEdges, allLoops);
            }

            allLoops.Sort(delegate(BoundaryLoop2D x, BoundaryLoop2D y)
            {
                return y.Area.CompareTo(x.Area);
            });

            primaryOuterLoops = new List<BoundaryLoop2D>();
            protectedBoundaryIds = new HashSet<ObjectId>();

            foreach (BoundaryLoop2D loop in allLoops)
            {
                if (loop.Area < 1e-3 || loop.Polygon.Count < 3) continue;

                Point2d probe = GetPolygonProbePoint2D(loop.Polygon);
                bool insideLargerOuter = false;
                foreach (BoundaryLoop2D outer in primaryOuterLoops)
                {
                    if (loop.Area < outer.Area * 0.88 &&
                        IsPointInPolygon(probe, outer.Polygon) &&
                        DistanceToPolygonEdges(probe, outer.Polygon) > Math.Max(0.02, outer.Diag * 0.002))
                    {
                        insideLargerOuter = true;
                        break;
                    }
                }

                if (!insideLargerOuter)
                {
                    primaryOuterLoops.Add(loop);
                    foreach (ObjectId sid in loop.SourceIds)
                    {
                        protectedBoundaryIds.Add(sid);
                    }
                }
            }
        }

        private static void ExtractClosedCyclesFromOpenEdges(List<OpenEdge2D> edges, List<BoundaryLoop2D> outputLoops)
        {
            const double snapTol = 0.05;
            bool[] used = new bool[edges.Count];

            for (int startIdx = 0; startIdx < edges.Count; startIdx++)
            {
                if (used[startIdx]) continue;

                List<int> edgeIdxChain = new List<int>();
                List<Point2d> chainPts = new List<Point2d>();
                HashSet<ObjectId> cycleIds = new HashSet<ObjectId>();

                OpenEdge2D startEdge = edges[startIdx];
                Point2d anchor = startEdge.A;
                Point2d curEnd = startEdge.B;

                edgeIdxChain.Add(startIdx);
                cycleIds.Add(startEdge.SourceId);
                for (int k = 0; k < startEdge.PathPts.Count; k++) chainPts.Add(startEdge.PathPts[k]);

                bool closedFound = false;
                for (int step = 0; step < 120; step++)
                {
                    if (edgeIdxChain.Count >= 3 && curEnd.GetDistanceTo(anchor) <= snapTol)
                    {
                        closedFound = true;
                        break;
                    }

                    int nextIdx = -1;
                    bool nextReversed = false;
                    double bestDist = snapTol;

                    for (int j = 0; j < edges.Count; j++)
                    {
                        if (used[j] || edgeIdxChain.Contains(j)) continue;
                        double dA = curEnd.GetDistanceTo(edges[j].A);
                        double dB = curEnd.GetDistanceTo(edges[j].B);
                        if (dA <= bestDist)
                        {
                            bestDist = dA;
                            nextIdx = j;
                            nextReversed = false;
                        }
                        if (dB <= bestDist)
                        {
                            bestDist = dB;
                            nextIdx = j;
                            nextReversed = true;
                        }
                    }

                    if (nextIdx < 0) break;

                    edgeIdxChain.Add(nextIdx);
                    OpenEdge2D ne = edges[nextIdx];
                    cycleIds.Add(ne.SourceId);
                    if (!nextReversed)
                    {
                        for (int k = 1; k < ne.PathPts.Count; k++) chainPts.Add(ne.PathPts[k]);
                        curEnd = ne.B;
                    }
                    else
                    {
                        for (int k = ne.PathPts.Count - 2; k >= 0; k--) chainPts.Add(ne.PathPts[k]);
                        curEnd = ne.A;
                    }
                }

                if (closedFound && chainPts.Count >= 3)
                {
                    foreach (int idx in edgeIdxChain) used[idx] = true;
                    BoundaryLoop2D loop = CreateLoopFromPoints(chainPts, ObjectId.Null);
                    if (loop != null)
                    {
                        foreach (ObjectId sid in cycleIds) loop.SourceIds.Add(sid);
                        outputLoops.Add(loop);
                    }
                }
            }
        }

        private static bool IsEntityInteriorClassified(
            Entity ent,
            List<BoundaryLoop2D> outerLoops,
            List<Point2d> convexHull,
            double hullDiag)
        {
            if (ent == null) return false;

            // 收集实体采样点（中心点 + 曲线若干分点）
            Point2d midPt;
            List<Point2d> checkPts = SampleEntityCheckPoints2D(ent, out midPt);
            if (checkPts.Count == 0) return false;

            if (outerLoops != null && outerLoops.Count > 0)
            {
                foreach (BoundaryLoop2D loop in outerLoops)
                {
                    if (midPt.X < loop.MinX || midPt.X > loop.MaxX || midPt.Y < loop.MinY || midPt.Y > loop.MaxY)
                    {
                        continue;
                    }

                    double tol = Math.Max(0.05, loop.Diag * 0.0025);
                    if (!IsPointInPolygon(midPt, loop.Polygon)) continue;
                    if (DistanceToPolygonEdges(midPt, loop.Polygon) <= tol) continue;

                    // 要求两端点及采样点均不跑出外环太多（允许对角线/分隔线端点刚好搭在外轮廓上）
                    bool allInsideOrOnEdge = true;
                    double edgeSlack = tol * 3.0;
                    foreach (Point2d pt in checkPts)
                    {
                        if (!IsPointInPolygon(pt, loop.Polygon) && DistanceToPolygonEdges(pt, loop.Polygon) > edgeSlack)
                        {
                            allInsideOrOnEdge = false;
                            break;
                        }
                    }

                    if (allInsideOrOnEdge) return true;
                }
                return false;
            }

            // 无闭合环时的兜底：中点严格在整体凸包内部一定缩进距离内
            if (convexHull != null && convexHull.Count >= 3)
            {
                double insetTol = Math.Max(0.2, hullDiag * 0.025);
                if (IsPointInPolygon(midPt, convexHull) && DistanceToPolygonEdges(midPt, convexHull) > insetTol)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsBlockRefInsideAnyLoop(BlockReference br, List<BoundaryLoop2D> loops)
        {
            if (br == null || loops == null || loops.Count == 0) return false;
            Extents3d? extOpt = TryGetTransformedExtents(br, Matrix3d.Identity);
            if (!extOpt.HasValue) return false;
            Extents3d ext = extOpt.Value;
            Point2d center = new Point2d(0.5 * (ext.MinPoint.X + ext.MaxPoint.X), 0.5 * (ext.MinPoint.Y + ext.MaxPoint.Y));
            Point2d[] corners = new Point2d[]
            {
                new Point2d(ext.MinPoint.X, ext.MinPoint.Y),
                new Point2d(ext.MaxPoint.X, ext.MinPoint.Y),
                new Point2d(ext.MaxPoint.X, ext.MaxPoint.Y),
                new Point2d(ext.MinPoint.X, ext.MaxPoint.Y)
            };

            foreach (BoundaryLoop2D loop in loops)
            {
                double tol = Math.Max(0.05, loop.Diag * 0.0025);
                if (!IsPointInPolygon(center, loop.Polygon)) continue;
                if (DistanceToPolygonEdges(center, loop.Polygon) <= tol) continue;

                bool allCornersIn = true;
                foreach (Point2d c in corners)
                {
                    if (!IsPointInPolygon(c, loop.Polygon) && DistanceToPolygonEdges(c, loop.Polygon) > tol)
                    {
                        allCornersIn = false;
                        break;
                    }
                }
                if (allCornersIn) return true;
            }
            return false;
        }

        private static bool IsPointInsideAnyLoop(Point2d pt, List<BoundaryLoop2D> loops)
        {
            if (loops == null) return false;
            foreach (BoundaryLoop2D loop in loops)
            {
                if (pt.X < loop.MinX || pt.X > loop.MaxX || pt.Y < loop.MinY || pt.Y > loop.MaxY) continue;
                if (IsPointInPolygon(pt, loop.Polygon) &&
                    DistanceToPolygonEdges(pt, loop.Polygon) > Math.Max(0.02, loop.Diag * 0.0015))
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Point2d> SampleEntityCheckPoints2D(Entity ent, out Point2d midPt)
        {
            List<Point2d> pts = new List<Point2d>();
            midPt = Point2d.Origin;

            Curve cv = ent as Curve;
            if (cv != null)
            {
                try
                {
                    double t0 = cv.StartParam;
                    double t1 = cv.EndParam;
                    Point3d pMid = cv.GetPointAtParameter(t0 + 0.5 * (t1 - t0));
                    midPt = new Point2d(pMid.X, pMid.Y);

                    double[] fracs = new double[] { 0.0, 0.25, 0.5, 0.75, 1.0 };
                    foreach (double f in fracs)
                    {
                        Point3d p = cv.GetPointAtParameter(t0 + f * (t1 - t0));
                        pts.Add(new Point2d(p.X, p.Y));
                    }
                    return pts;
                }
                catch { }
            }

            Extents3d? extOpt = TryGetTransformedExtents(ent, Matrix3d.Identity);
            if (extOpt.HasValue)
            {
                Extents3d ext = extOpt.Value;
                midPt = new Point2d(0.5 * (ext.MinPoint.X + ext.MaxPoint.X), 0.5 * (ext.MinPoint.Y + ext.MaxPoint.Y));
                pts.Add(new Point2d(ext.MinPoint.X, ext.MinPoint.Y));
                pts.Add(new Point2d(ext.MaxPoint.X, ext.MaxPoint.Y));
                pts.Add(midPt);
            }
            return pts;
        }

        private static List<Point2d> SampleCurvePoints2D(Curve cv, int steps)
        {
            List<Point2d> pts = new List<Point2d>();
            try
            {
                double t0 = cv.StartParam;
                double t1 = cv.EndParam;
                for (int i = 0; i < steps; i++)
                {
                    double t = t0 + (t1 - t0) * (i / (double)steps);
                    Point3d p = cv.GetPointAtParameter(t);
                    pts.Add(new Point2d(p.X, p.Y));
                }
            }
            catch { }
            return pts;
        }

        private static List<Point2d> SamplePolylineLoop2D(Polyline pl)
        {
            List<Point2d> pts = new List<Point2d>();
            int segs = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
            for (int i = 0; i < segs; i++)
            {
                Point2d p = pl.GetPoint2dAt(i);
                pts.Add(p);
                if (pl.GetSegmentType(i) == SegmentType.Arc)
                {
                    for (int s = 1; s < 6; s++)
                    {
                        try
                        {
                            Point3d arcP = pl.GetPointAtParameter(i + s / 6.0);
                            pts.Add(new Point2d(arcP.X, arcP.Y));
                        }
                        catch { }
                    }
                }
            }
            if (!pl.Closed && pl.NumberOfVertices > 0)
            {
                pts.Add(pl.GetPoint2dAt(pl.NumberOfVertices - 1));
            }
            return pts;
        }

        private static BoundaryLoop2D CreateLoopFromPoints(List<Point2d> pts, ObjectId singleId)
        {
            if (pts == null || pts.Count < 3) return null;
            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            double areaSum = 0;

            for (int i = 0; i < pts.Count; i++)
            {
                Point2d a = pts[i];
                Point2d b = pts[(i + 1) % pts.Count];
                if (a.X < minX) minX = a.X;
                if (a.X > maxX) maxX = a.X;
                if (a.Y < minY) minY = a.Y;
                if (a.Y > maxY) maxY = a.Y;
                areaSum += (a.X * b.Y - b.X * a.Y);
            }

            BoundaryLoop2D loop = new BoundaryLoop2D();
            loop.Polygon = pts;
            loop.MinX = minX;
            loop.MaxX = maxX;
            loop.MinY = minY;
            loop.MaxY = maxY;
            loop.Area = Math.Abs(areaSum) * 0.5;
            loop.Diag = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY));
            if (!singleId.IsNull) loop.SourceIds.Add(singleId);
            return loop;
        }

        private static Point2d GetPolygonProbePoint2D(List<Point2d> poly)
        {
            if (poly == null || poly.Count == 0) return Point2d.Origin;
            double sx = 0, sy = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                sx += poly[i].X;
                sy += poly[i].Y;
            }
            Point2d centroid = new Point2d(sx / poly.Count, sy / poly.Count);
            if (IsPointInPolygon(centroid, poly)) return centroid;
            return poly[0];
        }

        private static bool IsPointInPolygon(Point2d pt, List<Point2d> poly)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y;
                double xj = poly[j].X, yj = poly[j].Y;
                if (((yi > pt.Y) != (yj > pt.Y)) &&
                    (pt.X < (xj - xi) * (pt.Y - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static double DistanceToPolygonEdges(Point2d pt, List<Point2d> poly)
        {
            double minD = double.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double d = PointToSegmentDist2D(pt, a, b);
                if (d < minD) minD = d;
            }
            return minD;
        }

        private static double PointToSegmentDist2D(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double len2 = dx * dx + dy * dy;
            if (len2 < 1e-12) return p.GetDistanceTo(a);
            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2;
            if (t < 0) t = 0;
            else if (t > 1) t = 1;
            double px = a.X + t * dx;
            double py = a.Y + t * dy;
            return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
        }

        private static List<Point2d> BuildBtrConvexHull2D(BlockTableRecord btr, Transaction tr, out double hullDiag)
        {
            List<Point2d> pts = new List<Point2d>();
            hullDiag = 0;
            foreach (ObjectId id in btr)
            {
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased || !ent.Visible || ent is AttributeDefinition) continue;
                Point2d dummy;
                List<Point2d> sample = SampleEntityCheckPoints2D(ent, out dummy);
                pts.AddRange(sample);
            }
            if (pts.Count < 3) return new List<Point2d>();

            List<Point2d> hull = ComputeConvexHull2D(pts);
            if (hull.Count >= 3)
            {
                BoundaryLoop2D tmp = CreateLoopFromPoints(hull, ObjectId.Null);
                if (tmp != null) hullDiag = tmp.Diag;
            }
            return hull;
        }

        private static List<Point2d> ComputeConvexHull2D(List<Point2d> input)
        {
            List<Point2d> pts = new List<Point2d>(input);
            pts.Sort(delegate(Point2d a, Point2d b)
            {
                int cx = a.X.CompareTo(b.X);
                return cx != 0 ? cx : a.Y.CompareTo(b.Y);
            });

            List<Point2d> hull = new List<Point2d>();
            for (int i = 0; i < pts.Count; i++)
            {
                while (hull.Count >= 2 && Cross2D(hull[hull.Count - 2], hull[hull.Count - 1], pts[i]) <= 0)
                {
                    hull.RemoveAt(hull.Count - 1);
                }
                hull.Add(pts[i]);
            }
            int t = hull.Count + 1;
            for (int i = pts.Count - 2; i >= 0; i--)
            {
                while (hull.Count >= t && Cross2D(hull[hull.Count - 2], hull[hull.Count - 1], pts[i]) <= 0)
                {
                    hull.RemoveAt(hull.Count - 1);
                }
                hull.Add(pts[i]);
            }
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        private static double Cross2D(Point2d o, Point2d a, Point2d b)
        {
            return (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        }

        private static Point2d GetEntityCenterOrMid2D(Entity ent)
        {
            Point2d mid;
            SampleEntityCheckPoints2D(ent, out mid);
            return mid;
        }

        private static double GetEntityDiag2D(Entity ent)
        {
            Extents3d? extOpt = TryGetTransformedExtents(ent, Matrix3d.Identity);
            if (!extOpt.HasValue) return 0;
            Extents3d ext = extOpt.Value;
            double dx = ext.MaxPoint.X - ext.MinPoint.X;
            double dy = ext.MaxPoint.Y - ext.MinPoint.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool AreAcadColorsEquivalent(AcadColor a, AcadColor b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (a.ColorMethod != b.ColorMethod) return false;
            if (a.IsByLayer || a.IsByBlock) return true;
            if (a.IsByAci) return a.ColorIndex == b.ColorIndex;
            return a.ColorValue == b.ColorValue;
        }

        #endregion
    }
}
