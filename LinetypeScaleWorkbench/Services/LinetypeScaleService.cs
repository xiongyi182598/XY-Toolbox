using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using XYToolbox.LinetypeScaleWorkbench.Models;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace XYToolbox.LinetypeScaleWorkbench.Services
{
    /// <summary>
    /// 虚线比例分析、实时预览、智能适配与批量同步核心服务
    /// 支持普通图元及“随层/随块继承虚线的 0 层/ByBlock 块内图元”
    /// </summary>
    public static class LinetypeScaleService
    {
        /// <summary>
        /// 获取当前图纸线型环境变量与视图高度
        /// </summary>
        public static DrawingLinetypeEnv GetEnvironment(Document doc)
        {
            DrawingLinetypeEnv env = new DrawingLinetypeEnv
            {
                Ltscale = 1.0,
                Psltscale = true,
                Msltscale = true,
                ViewHeight = 1000.0
            };

            if (doc == null) return env;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            try
            {
                env.Ltscale = db.Ltscale > 1e-6 ? db.Ltscale : 1.0;
                env.Psltscale = db.Psltscale;
                object mslt = AcadApp.GetSystemVariable("MSLTSCALE");
                if (mslt != null) env.Msltscale = (Convert.ToInt32(mslt) != 0);
            }
            catch { }

            try
            {
                object vs = AcadApp.GetSystemVariable("VIEWSIZE");
                if (vs != null)
                {
                    double vh = Convert.ToDouble(vs);
                    if (vh > 1e-6) env.ViewHeight = vh;
                }
            }
            catch { }

            try
            {
                using (ViewTableRecord vtr = ed.GetCurrentView())
                {
                    if (vtr != null && vtr.Height > 1e-6)
                    {
                        env.ViewHeight = vtr.Height;
                    }
                }
            }
            catch { }

            return env;
        }

        /// <summary>
        /// 切换 PSLTSCALE 或 MSLTSCALE
        /// </summary>
        public static void ToggleEnvFlag(Document doc, bool togglePsltscale, bool toggleMsltscale)
        {
            if (doc == null) return;
            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (togglePsltscale) db.Psltscale = !db.Psltscale;
                tr.Commit();
            }
            if (toggleMsltscale)
            {
                try
                {
                    int cur = Convert.ToInt32(AcadApp.GetSystemVariable("MSLTSCALE"));
                    AcadApp.SetSystemVariable("MSLTSCALE", cur == 0 ? 1 : 0);
                }
                catch { }
            }
            try { doc.Editor.Regen(); } catch { }
        }

        /// <summary>
        /// 解析图元的有效线型记录（穿透 ByLayer）
        /// </summary>
        public static bool TryResolveEffectiveLinetype(
            Entity ent,
            Database db,
            Transaction tr,
            out ObjectId effectiveLtId,
            out string ltName,
            out double patternLength)
        {
            effectiveLtId = ObjectId.Null;
            ltName = string.Empty;
            patternLength = 0.0;

            if (ent == null || db == null || tr == null) return false;

            ObjectId ltId = ent.LinetypeId;
            if (ltId == db.ByLayerLinetype || string.Equals(ent.Linetype, "ByLayer", StringComparison.OrdinalIgnoreCase))
            {
                if (!ent.LayerId.IsNull)
                {
                    LayerTableRecord ltr = tr.GetObject(ent.LayerId, OpenMode.ForRead) as LayerTableRecord;
                    if (ltr != null) ltId = ltr.LinetypeObjectId;
                }
            }
            else if (ltId == db.ByBlockLinetype || string.Equals(ent.Linetype, "ByBlock", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (ltId.IsNull || ltId == db.ContinuousLinetype) return false;

            LinetypeTableRecord ltRec = tr.GetObject(ltId, OpenMode.ForRead) as LinetypeTableRecord;
            if (ltRec == null) return false;

            effectiveLtId = ltId;
            ltName = ltRec.Name ?? string.Empty;
            patternLength = ltRec.PatternLength;

            if (string.Equals(ltName, "Continuous", StringComparison.OrdinalIgnoreCase)) return false;
            return patternLength > 1e-6;
        }

        /// <summary>
        /// 判断块内子图元是否继承外部块参照的线型（0层+ByLayer，或直接为ByBlock）
        /// </summary>
        private static bool IsInheritingParentLinetype(Entity subEnt, Database db)
        {
            if (subEnt == null || db == null) return false;

            bool isByBlock = subEnt.LinetypeId == db.ByBlockLinetype
                || string.Equals(subEnt.Linetype, "ByBlock", StringComparison.OrdinalIgnoreCase);
            if (isByBlock) return true;

            bool isZeroLayer = string.Equals(subEnt.Layer, "0", StringComparison.OrdinalIgnoreCase);
            bool isByLayer = subEnt.LinetypeId == db.ByLayerLinetype
                || string.Equals(subEnt.Linetype, "ByLayer", StringComparison.OrdinalIgnoreCase);
            return isZeroLayer && isByLayer;
        }

        /// <summary>
        /// 递归收集块定义内部所有继承外部块线型的子图元 ID（自动跳过外部参照与循环引用）
        /// </summary>
        private static void CollectInheritedSubEntityIds(
            ObjectId btrId,
            Database db,
            Transaction tr,
            List<ObjectId> result,
            HashSet<ObjectId> visitedBtrs)
        {
            if (btrId.IsNull || visitedBtrs.Contains(btrId)) return;
            visitedBtrs.Add(btrId);

            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsLayout || btr.IsFromExternalReference || btr.IsFromOverlayReference)
                return;

            foreach (ObjectId id in btr)
            {
                Entity subEnt = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (subEnt == null || subEnt.IsErased) continue;

                BlockReference nestedBref = subEnt as BlockReference;
                if (nestedBref != null)
                {
                    if (IsInheritingParentLinetype(nestedBref, db))
                    {
                        CollectInheritedSubEntityIds(nestedBref.BlockTableRecord, db, tr, result, visitedBtrs);
                    }
                    continue;
                }

                if (IsInheritingParentLinetype(subEnt, db))
                {
                    result.Add(id);
                }
            }
        }

        /// <summary>
        /// 读取图元（或随层虚线块内继承子图元）的当前线型比例
        /// </summary>
        private static double GetBlockInheritedSampleScale(BlockReference bref, Database db, Transaction tr, out int subCount)
        {
            List<ObjectId> subIds = new List<ObjectId>();
            CollectInheritedSubEntityIds(bref.BlockTableRecord, db, tr, subIds, new HashSet<ObjectId>());
            subCount = subIds.Count;
            if (subIds.Count == 0) return bref.LinetypeScale > 1e-9 ? bref.LinetypeScale : 1.0;

            foreach (ObjectId sid in subIds)
            {
                Entity subEnt = tr.GetObject(sid, OpenMode.ForRead) as Entity;
                if (subEnt != null && !subEnt.IsErased)
                {
                    return subEnt.LinetypeScale > 1e-9 ? subEnt.LinetypeScale : 1.0;
                }
            }
            return 1.0;
        }

        /// <summary>
        /// 修改单个图元（如果是随层虚线块参照，则更新其块内继承线型的子图元）
        /// </summary>
        private static int ApplyScaleToEntityOrInheritedBlock(
            Entity ent,
            double newScale,
            bool enablePlinegen,
            Database db,
            Transaction tr,
            HashSet<ObjectId> processedBtrs,
            out bool skippedDueToLock)
        {
            skippedDueToLock = false;
            BlockReference bref = ent as BlockReference;
            if (bref != null)
            {
                if (processedBtrs != null && processedBtrs.Contains(bref.BlockTableRecord))
                {
                    return 0;
                }
                if (processedBtrs != null) processedBtrs.Add(bref.BlockTableRecord);

                List<ObjectId> subIds = new List<ObjectId>();
                CollectInheritedSubEntityIds(bref.BlockTableRecord, db, tr, subIds, new HashSet<ObjectId>());
                int updatedSub = 0;
                foreach (ObjectId sid in subIds)
                {
                    Entity subEnt = tr.GetObject(sid, OpenMode.ForRead) as Entity;
                    if (subEnt == null || subEnt.IsErased) continue;
                    if (IsLayerLocked(subEnt, tr))
                    {
                        skippedDueToLock = true;
                        continue;
                    }
                    subEnt.UpgradeOpen();
                    subEnt.LinetypeScale = newScale;
                    if (enablePlinegen) ApplyPlinegenIfPossible(subEnt);
                    subEnt.RecordGraphicsModified(true);
                    updatedSub++;
                }

                if (updatedSub > 0)
                {
                    bref.UpgradeOpen();
                    bref.RecordGraphicsModified(true);
                }
                return updatedSub > 0 ? 1 : 0;
            }

            if (IsLayerLocked(ent, tr))
            {
                skippedDueToLock = true;
                return 0;
            }

            ent.UpgradeOpen();
            ent.LinetypeScale = newScale;
            if (enablePlinegen) ApplyPlinegenIfPossible(ent);
            ent.RecordGraphicsModified(true);
            return 1;
        }

        /// <summary>
        /// 扫描当前空间中所有在用的虚线类型（含随层虚线块），并按当前视图估算建议比例
        /// </summary>
        public static List<LinetypeGroupInfo> ScanCurrentSpaceLinetypes(Document doc, double densityRatio = 0.02)
        {
            List<LinetypeGroupInfo> result = new List<LinetypeGroupInfo>();
            if (doc == null) return result;

            DrawingLinetypeEnv env = GetEnvironment(doc);
            double targetVisualCycle = env.ViewHeight * Math.Max(0.002, densityRatio);

            Database db = doc.Database;
            Dictionary<ObjectId, LinetypeGroupInfo> map = new Dictionary<ObjectId, LinetypeGroupInfo>();

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (space != null)
                {
                    foreach (ObjectId id in space)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        ObjectId effLtId;
                        string ltName;
                        double patternLen;
                        if (!TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen))
                        {
                            continue;
                        }

                        double scale;
                        BlockReference bref = ent as BlockReference;
                        if (bref != null)
                        {
                            int subCount;
                            scale = GetBlockInheritedSampleScale(bref, db, tr, out subCount);
                            if (subCount == 0) continue; // 块内没有继承线型的图元，跳过
                        }
                        else
                        {
                            scale = ent.LinetypeScale > 1e-9 ? ent.LinetypeScale : 1.0;
                        }

                        LinetypeGroupInfo grp;
                        if (!map.TryGetValue(effLtId, out grp))
                        {
                            double suggested = RoundNice(targetVisualCycle / (env.Ltscale * patternLen));
                            grp = new LinetypeGroupInfo
                            {
                                LinetypeId = effLtId,
                                Name = ltName,
                                PatternLength = patternLen,
                                EntityCount = 0,
                                MinScale = scale,
                                MaxScale = scale,
                                SuggestedScale = suggested,
                                TargetScale = suggested
                            };
                            map[effLtId] = grp;
                        }

                        grp.EntityCount++;
                        if (scale < grp.MinScale) grp.MinScale = scale;
                        if (scale > grp.MaxScale) grp.MaxScale = scale;
                    }
                }
                tr.Commit();
            }

            result.AddRange(map.Values);
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// 获取指定样板线（或随层虚线图块）的详细信息
        /// </summary>
        public static SampleEntityInfo GetSampleInfo(Document doc, ObjectId entId)
        {
            if (doc == null || entId.IsNull) return null;
            Database db = doc.Database;

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) return null;

                ObjectId effLtId;
                string ltName;
                double patternLen;
                TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen);

                if (string.IsNullOrEmpty(ltName))
                {
                    ltName = ent.Linetype ?? "Continuous";
                }

                bool isBref = false;
                int subCount = 0;
                double currentScale = ent.LinetypeScale > 1e-9 ? ent.LinetypeScale : 1.0;

                BlockReference bref = ent as BlockReference;
                if (bref != null)
                {
                    isBref = true;
                    currentScale = GetBlockInheritedSampleScale(bref, db, tr, out subCount);
                }

                Polyline pl = ent as Polyline;
                SampleEntityInfo info = new SampleEntityInfo
                {
                    EntityId = entId,
                    EffectiveLinetypeId = effLtId,
                    EffectiveLinetypeName = ltName,
                    PatternLength = patternLen,
                    CurrentScale = currentScale,
                    IsPolyline = (pl != null),
                    Plinegen = (pl != null && pl.Plinegen),
                    LayerName = ent.Layer ?? "0",
                    IsBlockReference = isBref,
                    InheritedSubEntityCount = subCount
                };

                tr.Commit();
                return info;
            }
        }

        /// <summary>
        /// 实时更新样板线（或随层虚线块内继承图元）的线型比例
        /// </summary>
        public static bool UpdateSampleEntityScale(Document doc, ObjectId entId, double newScale, bool enablePlinegen)
        {
            if (doc == null || entId.IsNull || newScale <= 1e-9) return false;
            Database db = doc.Database;
            bool isBlock = false;
            int updated = 0;

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) return false;

                isBlock = ent is BlockReference;
                bool skipped;
                updated = ApplyScaleToEntityOrInheritedBlock(ent, newScale, enablePlinegen, db, tr, null, out skipped);
                tr.Commit();
            }

            try
            {
                if (isBlock) doc.Editor.Regen();
                else doc.Editor.UpdateScreen();
            }
            catch { }
            return updated > 0;
        }

        /// <summary>
        /// 按当前视图密度一键适配当前空间所有虚线（含随层虚线块）
        /// </summary>
        public static int AutoFitAllInCurrentSpace(Document doc, double densityRatio, bool enablePlinegen, out int skippedLocked)
        {
            skippedLocked = 0;
            if (doc == null) return 0;

            DrawingLinetypeEnv env = GetEnvironment(doc);
            double targetVisualCycle = env.ViewHeight * Math.Max(0.002, densityRatio);
            Database db = doc.Database;
            int updated = 0;
            HashSet<ObjectId> processedBtrs = new HashSet<ObjectId>();

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (space != null)
                {
                    foreach (ObjectId id in space)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        ObjectId effLtId;
                        string ltName;
                        double patternLen;
                        if (!TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen))
                            continue;

                        double newScale = RoundNice(targetVisualCycle / (env.Ltscale * patternLen));
                        bool locked;
                        int res = ApplyScaleToEntityOrInheritedBlock(ent, newScale, enablePlinegen, db, tr, processedBtrs, out locked);
                        if (locked) skippedLocked++;
                        updated += res;
                    }
                }
                tr.Commit();
            }

            try { doc.Editor.Regen(); } catch { }
            return updated;
        }

        /// <summary>
        /// 按表格指定比例批量应用到当前空间对应线型（含随层虚线块）
        /// </summary>
        public static int ApplyGroupScales(Document doc, Dictionary<ObjectId, double> targetScales, bool enablePlinegen, out int skippedLocked)
        {
            skippedLocked = 0;
            if (doc == null || targetScales == null || targetScales.Count == 0) return 0;

            Database db = doc.Database;
            int updated = 0;
            HashSet<ObjectId> processedBtrs = new HashSet<ObjectId>();

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (space != null)
                {
                    foreach (ObjectId id in space)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        ObjectId effLtId;
                        string ltName;
                        double patternLen;
                        if (!TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen))
                            continue;

                        double targetScale;
                        if (!targetScales.TryGetValue(effLtId, out targetScale) || targetScale <= 1e-9)
                            continue;

                        bool locked;
                        int res = ApplyScaleToEntityOrInheritedBlock(ent, targetScale, enablePlinegen, db, tr, processedBtrs, out locked);
                        if (locked) skippedLocked++;
                        updated += res;
                    }
                }
                tr.Commit();
            }

            try { doc.Editor.Regen(); } catch { }
            return updated;
        }

        /// <summary>
        /// 以样板线（或随层虚线块）为基准进行同步
        /// </summary>
        public static int SyncFromSample(
            Document doc,
            SampleEntityInfo sample,
            LinetypeSyncMode mode,
            ObjectId[] selectionIds,
            LinetypeScaleSettings settings,
            out int skippedLocked)
        {
            skippedLocked = 0;
            if (doc == null || sample == null || !sample.IsDashed) return 0;
            if (settings == null) settings = new LinetypeScaleSettings();

            Database db = doc.Database;
            int updated = 0;
            HashSet<ObjectId> processedBtrs = new HashSet<ObjectId>();

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                IEnumerable<ObjectId> targetIds = null;
                if (mode == LinetypeSyncMode.AllSameLinetypeInSpace)
                {
                    BlockTableRecord space = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                    if (space != null)
                    {
                        List<ObjectId> list = new List<ObjectId>();
                        foreach (ObjectId id in space) list.Add(id);
                        targetIds = list;
                    }
                }
                else
                {
                    targetIds = selectionIds;
                }

                if (targetIds != null)
                {
                    foreach (ObjectId id in targetIds)
                    {
                        if (id.IsNull) continue;
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        ObjectId effLtId;
                        string ltName;
                        double patternLen;
                        bool hasOwnDashedLt = TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen);

                        if (mode == LinetypeSyncMode.AllSameLinetypeInSpace || mode == LinetypeSyncMode.SelectionSameLinetype)
                        {
                            if (!hasOwnDashedLt || effLtId != sample.EffectiveLinetypeId) continue;

                            bool locked;
                            int res = ApplyScaleToEntityOrInheritedBlock(ent, sample.CurrentScale, settings.EnablePlinegen, db, tr, processedBtrs, out locked);
                            if (locked) skippedLocked++;
                            updated += res;
                        }
                        else if (mode == LinetypeSyncMode.SelectionAllDashed)
                        {
                            // 1) 如果图元自身（或随层块参照）是虚线，按视觉折算或直接比例修改
                            if (hasOwnDashedLt)
                            {
                                double targetScale = sample.CurrentScale;
                                if (effLtId != sample.EffectiveLinetypeId && settings.VisualConvertCrossLinetype && patternLen > 1e-6)
                                {
                                    targetScale = RoundNice(sample.CurrentScale * (sample.PatternLength / patternLen));
                                }

                                bool locked;
                                int res = ApplyScaleToEntityOrInheritedBlock(ent, targetScale, settings.EnablePlinegen, db, tr, processedBtrs, out locked);
                                if (locked) skippedLocked++;
                                updated += res;
                                continue;
                            }

                            // 2) 若外部块参照本身在实线层，但勾选了“穿透块内”，则修改块内自带固定虚线的图元
                            BlockReference bref = ent as BlockReference;
                            if (bref != null && settings.IncludeBlockDefinitions && !processedBtrs.Contains(bref.BlockTableRecord))
                            {
                                processedBtrs.Add(bref.BlockTableRecord);
                                updated += SyncBlockDefinitionInternal(bref.BlockTableRecord, db, tr, sample, settings, ref skippedLocked);
                            }
                        }
                    }
                }

                // 若“全图同线型”且勾选了穿透块定义（处理块内自带固定虚线图元）
                if (mode == LinetypeSyncMode.AllSameLinetypeInSpace && settings.IncludeBlockDefinitions)
                {
                    BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (bt != null)
                    {
                        foreach (ObjectId btrId in bt)
                        {
                            if (processedBtrs.Contains(btrId)) continue;
                            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                            if (btr == null || btr.IsLayout || btr.IsFromExternalReference || btr.IsFromOverlayReference)
                                continue;

                            updated += SyncBlockDefinitionSameLinetype(btr, db, tr, sample, settings, ref skippedLocked);
                        }
                    }
                }

                tr.Commit();
            }

            try { doc.Editor.Regen(); } catch { }
            return updated;
        }

        private static int SyncBlockDefinitionSameLinetype(
            BlockTableRecord btr,
            Database db,
            Transaction tr,
            SampleEntityInfo sample,
            LinetypeScaleSettings settings,
            ref int skippedLocked)
        {
            int count = 0;
            foreach (ObjectId id in btr)
            {
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;

                ObjectId effLtId;
                string ltName;
                double patternLen;
                if (!TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen))
                    continue;
                if (effLtId != sample.EffectiveLinetypeId) continue;
                if (IsLayerLocked(ent, tr)) { skippedLocked++; continue; }

                ent.UpgradeOpen();
                ent.LinetypeScale = sample.CurrentScale;
                if (settings.EnablePlinegen) ApplyPlinegenIfPossible(ent);
                ent.RecordGraphicsModified(true);
                count++;
            }
            return count;
        }

        private static int SyncBlockDefinitionInternal(
            ObjectId btrId,
            Database db,
            Transaction tr,
            SampleEntityInfo sample,
            LinetypeScaleSettings settings,
            ref int skippedLocked)
        {
            if (btrId.IsNull) return 0;
            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsLayout || btr.IsFromExternalReference || btr.IsFromOverlayReference)
                return 0;

            int count = 0;
            foreach (ObjectId id in btr)
            {
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;

                ObjectId effLtId;
                string ltName;
                double patternLen;
                if (!TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen))
                    continue;
                if (IsLayerLocked(ent, tr)) { skippedLocked++; continue; }

                double targetScale = sample.CurrentScale;
                if (effLtId != sample.EffectiveLinetypeId && settings.VisualConvertCrossLinetype && patternLen > 1e-6)
                {
                    targetScale = RoundNice(sample.CurrentScale * (sample.PatternLength / patternLen));
                }

                ent.UpgradeOpen();
                ent.LinetypeScale = targetScale;
                if (settings.EnablePlinegen) ApplyPlinegenIfPossible(ent);
                ent.RecordGraphicsModified(true);
                count++;
            }
            return count;
        }

        /// <summary>
        /// 在图纸中高亮选中指定有效线型的图元（含随层虚线块）
        /// </summary>
        public static int SelectEntitiesByLinetype(Document doc, ObjectId targetLtId)
        {
            if (doc == null || targetLtId.IsNull) return 0;
            Database db = doc.Database;
            List<ObjectId> matched = new List<ObjectId>();

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (space != null)
                {
                    foreach (ObjectId id in space)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        ObjectId effLtId;
                        string ltName;
                        double patternLen;
                        if (TryResolveEffectiveLinetype(ent, db, tr, out effLtId, out ltName, out patternLen)
                            && effLtId == targetLtId)
                        {
                            matched.Add(id);
                        }
                    }
                }
                tr.Commit();
            }

            try
            {
                doc.Editor.SetImpliedSelection(matched.ToArray());
                doc.Editor.UpdateScreen();
            }
            catch { }

            return matched.Count;
        }

        /// <summary>
        /// 解析嵌套拾取结果（自动识别普通图元、随层虚线普通块、以及外部参照内的虚线或随层块）
        /// </summary>
        public static SampleEntityInfo GetSampleFromNestedPick(Document doc, PromptNestedEntityResult pner)
        {
            if (doc == null || pner == null || pner.Status != PromptStatus.OK || pner.ObjectId.IsNull)
                return null;

            Database db = doc.Database;
            ObjectId[] containers = pner.GetContainers();

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // 1. 检查容器链中是否包含外部参照 (containers[0] 最内层 -> containers[n-1] 最外层)
                int xrefContainerIdx = -1;
                ObjectId xrefBtrId = ObjectId.Null;
                string xrefName = string.Empty;
                string xrefRawPath = string.Empty;

                if (containers != null && containers.Length > 0)
                {
                    for (int i = 0; i < containers.Length; i++)
                    {
                        BlockReference cRef = tr.GetObject(containers[i], OpenMode.ForRead) as BlockReference;
                        if (cRef == null) continue;
                        BlockTableRecord cBtr = tr.GetObject(cRef.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (cBtr != null && cBtr.IsFromExternalReference)
                        {
                            xrefContainerIdx = i;
                            xrefBtrId = cBtr.ObjectId;
                            xrefName = cBtr.Name ?? "";
                            xrefRawPath = cBtr.PathName ?? "";
                            break;
                        }
                    }
                }

                // 2. 非外部参照情况
                if (xrefContainerIdx < 0)
                {
                    // 如果没有容器，或容器是普通块，优先看最外层普通块是否是随层虚线块；若不是则取点中的子图元本身
                    if (containers != null && containers.Length > 0)
                    {
                        ObjectId outerId = containers[containers.Length - 1];
                        Entity outerEnt = tr.GetObject(outerId, OpenMode.ForRead) as Entity;
                        ObjectId oLtId; string oLtName; double oPat;
                        if (outerEnt != null && TryResolveEffectiveLinetype(outerEnt, db, tr, out oLtId, out oLtName, out oPat))
                        {
                            tr.Commit();
                            return GetSampleInfo(doc, outerId);
                        }
                    }
                    tr.Commit();
                    return GetSampleInfo(doc, pner.ObjectId);
                }

                // 3. 命中外部参照：确定外参内目标对象（若点中的是 0 层随层子线且内层容器块是虚线层，则提升为内层容器块）
                ObjectId targetIdInHost = pner.ObjectId;
                Entity targetEnt = tr.GetObject(targetIdInHost, OpenMode.ForRead) as Entity;
                if (targetEnt == null || targetEnt.IsErased) return null;

                ObjectId effLtId;
                string ltName;
                double patternLen;
                bool hasOwnLt = TryResolveEffectiveLinetype(targetEnt, db, tr, out effLtId, out ltName, out patternLen);

                if (!hasOwnLt && xrefContainerIdx > 0)
                {
                    // 向上查找外参内部的随层虚线容器块
                    for (int i = 0; i < xrefContainerIdx; i++)
                    {
                        Entity cEnt = tr.GetObject(containers[i], OpenMode.ForRead) as Entity;
                        if (cEnt != null && TryResolveEffectiveLinetype(cEnt, db, tr, out effLtId, out ltName, out patternLen))
                        {
                            targetIdInHost = containers[i];
                            targetEnt = cEnt;
                            hasOwnLt = true;
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(ltName)) ltName = targetEnt.Linetype ?? "Continuous";

                bool isBref = false;
                int subCount = 0;
                double currentScale = targetEnt.LinetypeScale > 1e-9 ? targetEnt.LinetypeScale : 1.0;
                BlockReference targetBref = targetEnt as BlockReference;
                if (targetBref != null)
                {
                    isBref = true;
                    currentScale = GetBlockInheritedSampleScale(targetBref, db, tr, out subCount);
                }

                Polyline pl = targetEnt as Polyline;
                string resolvedPath = ResolveXrefFullPath(doc, db, xrefRawPath);

                SampleEntityInfo info = new SampleEntityInfo
                {
                    EntityId = targetIdInHost,
                    EffectiveLinetypeId = effLtId,
                    EffectiveLinetypeName = ltName,
                    PatternLength = patternLen,
                    CurrentScale = currentScale,
                    IsPolyline = (pl != null),
                    Plinegen = (pl != null && pl.Plinegen),
                    LayerName = targetEnt.Layer ?? "0",
                    IsBlockReference = isBref,
                    InheritedSubEntityCount = subCount,
                    IsFromXref = true,
                    XrefBtrId = xrefBtrId,
                    XrefName = xrefName,
                    XrefFilePath = resolvedPath,
                    OriginHandleHex = targetEnt.Handle.ToString()
                };

                tr.Commit();
                return info;
            }
        }

        private static string ResolveXrefFullPath(Document doc, Database db, string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath)) return string.Empty;
            try
            {
                if (File.Exists(rawPath)) return Path.GetFullPath(rawPath);
            }
            catch { }

            try
            {
                string hostDir = Path.GetDirectoryName(doc != null ? doc.Name : db.Filename);
                if (!string.IsNullOrEmpty(hostDir))
                {
                    string combined = Path.GetFullPath(Path.Combine(hostDir, rawPath));
                    if (File.Exists(combined)) return combined;
                }
            }
            catch { }

            try
            {
                string found = HostApplicationServices.Current.FindFile(rawPath, db, FindFileHint.Default);
                if (!string.IsNullOrEmpty(found) && File.Exists(found)) return Path.GetFullPath(found);
            }
            catch { }

            return rawPath;
        }

        /// <summary>
        /// 将修改后的虚线比例写回外部参照源 DWG 文件并重载当前图纸外参
        /// </summary>
        public static int WriteBackXrefScale(
            Document hostDoc,
            SampleEntityInfo sample,
            bool syncAllSameLinetypeInXref,
            bool enablePlinegen,
            out string errorMsg)
        {
            errorMsg = string.Empty;
            if (hostDoc == null || sample == null || !sample.IsFromXref)
            {
                errorMsg = "当前样板不是外部参照图元。";
                return 0;
            }

            string xrefPath = sample.XrefFilePath;
            if (string.IsNullOrEmpty(xrefPath) || !File.Exists(xrefPath))
            {
                errorMsg = "找不到外部参照源文件：" + (xrefPath ?? "(空路径)");
                return 0;
            }

            // 检查是否已在当前 AutoCAD 中作为独立文档打开
            Document openedXrefDoc = null;
            try
            {
                string fullTarget = Path.GetFullPath(xrefPath);
                foreach (Document d in AcadApp.DocumentManager)
                {
                    if (!string.IsNullOrEmpty(d.Name) &&
                        string.Equals(Path.GetFullPath(d.Name), fullTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        openedXrefDoc = d;
                        break;
                    }
                }
            }
            catch { }

            int updated = 0;

            if (openedXrefDoc != null)
            {
                try
                {
                    using (openedXrefDoc.LockDocument())
                    {
                        updated = ApplyScaleInXrefDatabase(openedXrefDoc.Database, sample, syncAllSameLinetypeInXref, enablePlinegen);
                    }
                    openedXrefDoc.Database.SaveAs(xrefPath, DwgVersion.Current);
                }
                catch (System.Exception ex)
                {
                    errorMsg = "外参已打开，保存写回失败：" + ex.Message;
                    return 0;
                }
            }
            else
            {
                try
                {
                    FileAttributes attrs = File.GetAttributes(xrefPath);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        errorMsg = "外部参照文件为只读状态，无法写回：" + xrefPath;
                        return 0;
                    }
                }
                catch { }

                try
                {
                    using (Database xrefDb = new Database(false, true))
                    {
                        xrefDb.ReadDwgFile(xrefPath, FileOpenMode.OpenForReadAndAllShare, false, "");
                        xrefDb.CloseInput(true);
                        updated = ApplyScaleInXrefDatabase(xrefDb, sample, syncAllSameLinetypeInXref, enablePlinegen);
                        if (updated > 0)
                        {
                            xrefDb.SaveAs(xrefPath, DwgVersion.Current);
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    errorMsg = "静默写回外参文件失败（可能正被其他程序占用）：" + ex.Message;
                    return 0;
                }
            }

            // 在宿主图纸中重载外部参照
            try
            {
                if (!sample.XrefBtrId.IsNull)
                {
                    using (hostDoc.LockDocument())
                    {
                        hostDoc.Database.ReloadXrefs(new ObjectIdCollection(new ObjectId[] { sample.XrefBtrId }));
                    }
                    hostDoc.Editor.Regen();
                }
            }
            catch (System.Exception ex)
            {
                errorMsg = "源外参已保存，但宿主重载失败：" + ex.Message;
            }

            return updated;
        }

        private static int ApplyScaleInXrefDatabase(
            Database xrefDb,
            SampleEntityInfo sample,
            bool syncAllSameLinetypeInXref,
            bool enablePlinegen)
        {
            int updated = 0;
            HashSet<ObjectId> processedBtrs = new HashSet<ObjectId>();

            using (Transaction tr = xrefDb.TransactionManager.StartTransaction())
            {
                if (!syncAllSameLinetypeInXref)
                {
                    long hVal;
                    ObjectId targetId;
                    if (!string.IsNullOrEmpty(sample.OriginHandleHex) &&
                        long.TryParse(sample.OriginHandleHex, System.Globalization.NumberStyles.HexNumber, null, out hVal) &&
                        xrefDb.TryGetObjectId(new Handle(hVal), out targetId))
                    {
                        Entity ent = tr.GetObject(targetId, OpenMode.ForRead) as Entity;
                        if (ent != null && !ent.IsErased)
                        {
                            bool locked;
                            updated += ApplyScaleToEntityOrInheritedBlock(ent, sample.CurrentScale, enablePlinegen, xrefDb, tr, processedBtrs, out locked);
                        }
                    }
                }
                else
                {
                    ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(xrefDb);
                    BlockTableRecord ms = tr.GetObject(msId, OpenMode.ForRead) as BlockTableRecord;
                    if (ms != null)
                    {
                        foreach (ObjectId id in ms)
                        {
                            Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                            if (ent == null || ent.IsErased) continue;

                            ObjectId effLtId;
                            string ltName;
                            double patternLen;
                            if (!TryResolveEffectiveLinetype(ent, xrefDb, tr, out effLtId, out ltName, out patternLen))
                                continue;

                            if (!string.Equals(ltName, sample.EffectiveLinetypeName, StringComparison.OrdinalIgnoreCase))
                                continue;

                            bool locked;
                            updated += ApplyScaleToEntityOrInheritedBlock(ent, sample.CurrentScale, enablePlinegen, xrefDb, tr, processedBtrs, out locked);
                        }
                    }
                }

                tr.Commit();
            }

            return updated;
        }

        private static bool IsLayerLocked(Entity ent, Transaction tr)
        {
            if (ent == null || ent.LayerId.IsNull) return false;
            LayerTableRecord ltr = tr.GetObject(ent.LayerId, OpenMode.ForRead) as LayerTableRecord;
            return ltr != null && ltr.IsLocked;
        }

        private static void ApplyPlinegenIfPossible(Entity ent)
        {
            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                pl.Plinegen = true;
            }
        }

        public static double RoundNice(double val)
        {
            if (double.IsNaN(val) || double.IsInfinity(val) || val <= 1e-6) return 0.001;
            if (val >= 100.0) return Math.Round(val, 1);
            if (val >= 10.0) return Math.Round(val, 2);
            if (val >= 1.0) return Math.Round(val, 3);
            return Math.Round(val, 4);
        }
    }
}
