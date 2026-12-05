using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Adapters;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.Operators
{
    /// <summary>
    /// 3.1 底图一键转 Xref 算子：
    /// 筛选建筑/结构图层 -> 解除关联标注 -> WblockCloneObjects 导出独立底图(拍平Z+Purge) ->
    /// 删除原图元并以 Overlay 挂载至底层 -> 同步所有 Layout 视口冻结图层 (XrefName|LayerName)
    /// </summary>
    public static class XrefConvertOperator
    {
        public static XrefConvertResult Execute(Database db, Editor ed, XrefConvertOptions opts)
        {
            XrefConvertResult res = new XrefConvertResult();
            if (db == null)
            {
                res.Message = "无效的 CAD 数据库实例。";
                return res;
            }
            if (opts == null) opts = new XrefConvertOptions();

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                HashSet<string> targetLayers = LayerMappingAdapter.SelectArchitectureLayers(
                    db, opts.ExplicitLayerNames, opts.ArchConceptKeywords);

                if (targetLayers.Count == 0)
                {
                    res.Message = "未匹配到可剥离的建筑/结构底图图层。";
                    return res;
                }

                string exportPath = BuildExportXrefPath(db, opts.CustomXrefFilePrefix);
                string xrefName = Path.GetFileNameWithoutExtension(exportPath);
                res.ExportedDwgPath = exportPath;
                res.XrefBlockName = xrefName;

                ObjectIdCollection cloneIds = new ObjectIdCollection();
                HashSet<ObjectId> strippedSet = new HashSet<ObjectId>();
                HashSet<string> exportedLayerSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<ObjectId> remainingDimIds = new List<ObjectId>();

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                    BlockTableRecord msBtr = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForRead);

                    foreach (ObjectId id in msBtr)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;

                        if (targetLayers.Contains(ent.Layer))
                        {
                            if (IsUnexplodedCustomEntity(ent))
                            {
                                res.SkippedCustomEntityCount++;
                                if (opts.SkipUnexplodedCustomEntities) continue;
                            }

                            cloneIds.Add(id);
                            strippedSet.Add(id);
                            exportedLayerSet.Add(ent.Layer);
                        }
                        else if (ent is Dimension)
                        {
                            remainingDimIds.Add(id);
                        }
                    }

                    if (cloneIds.Count == 0)
                    {
                        tr.Commit();
                        res.Message = res.SkippedCustomEntityCount > 0
                            ? string.Format("匹配的图层中仅发现 {0} 个未分解天正/自定义实体，已跳过导出。", res.SkippedCustomEntityCount)
                            : "目标建筑/结构图层中没有任何可导出的模型空间图元。";
                        return res;
                    }

                    // 1. 剥离前解除保留标注的关联反应器，防止删底图后出现黄色感叹号或标注跳回原点
                    if (opts.DisassociateDimensions && remainingDimIds.Count > 0)
                    {
                        foreach (ObjectId dimId in remainingDimIds)
                        {
                            Dimension dim = tr.GetObject(dimId, OpenMode.ForRead, false) as Dimension;
                            if (dim == null) continue;
                            try
                            {
                                ObjectIdCollection reactors = dim.GetPersistentReactorIds();
                                if (reactors != null && reactors.Count > 0)
                                {
                                    Point3d savedTextPos = dim.TextPosition;
                                    bool detached = false;
                                    dim.UpgradeOpen();
                                    foreach (ObjectId rid in reactors)
                                    {
                                        try
                                        {
                                            DBObject robj = tr.GetObject(rid, OpenMode.ForRead, false);
                                            if (robj != null && robj.GetRXClass().Name.IndexOf("Assoc", StringComparison.OrdinalIgnoreCase) >= 0)
                                            {
                                                robj.UpgradeOpen();
                                                robj.Erase(true);
                                                detached = true;
                                            }
                                        }
                                        catch { }
                                    }
                                    if (detached)
                                    {
                                        try { dim.TextPosition = savedTextPos; } catch { }
                                        res.DisassociatedDimCount++;
                                    }
                                }
                            }
                            catch { }
                        }
                    }

                    // 2. 使用 WblockCloneObjects 克隆至独立外部数据库（拍平 Z 轴 + Purge 清理 + 保存）
                    using (Database exportDb = new Database(true, true))
                    {
                        try { exportDb.Insunits = db.Insunits; } catch { }
                        using (Transaction exTr = exportDb.TransactionManager.StartTransaction())
                        {
                            ObjectId exMsId = SymbolUtilityServices.GetBlockModelSpaceId(exportDb);
                            IdMapping idMap = new IdMapping();
                            db.WblockCloneObjects(cloneIds, exMsId, idMap, DuplicateRecordCloning.Ignore, false);

                            if (opts.FlattenZ)
                            {
                                BlockTableRecord exMs = (BlockTableRecord)exTr.GetObject(exMsId, OpenMode.ForRead);
                                foreach (ObjectId cid in exMs)
                                {
                                    Entity cEnt = exTr.GetObject(cid, OpenMode.ForRead, false) as Entity;
                                    if (cEnt != null && FlattenEntityZ(cEnt))
                                    {
                                        res.FlattenedEntityCount++;
                                    }
                                }
                            }

                            if (opts.PurgeExportedDwg)
                            {
                                PurgeDatabase(exportDb, exTr);
                            }

                            exTr.Commit();
                        }

                        if (File.Exists(exportPath))
                        {
                            try { File.Delete(exportPath); } catch { }
                        }
                        exportDb.SaveAs(exportPath, DwgVersion.Current);
                    }

                    // 3. 删除原图对应图元
                    foreach (ObjectId sid in strippedSet)
                    {
                        Entity ent = tr.GetObject(sid, OpenMode.ForWrite, false) as Entity;
                        if (ent != null && !ent.IsErased)
                        {
                            ent.Erase(true);
                            res.ExportedEntityCount++;
                        }
                    }

                    // 4. 以 Overlay 模式在 (0,0,0) 挂载并置于绘图顺序最底层
                    ObjectId xrefBtrId = opts.OverlayMode
                        ? db.OverlayXref(exportPath, xrefName)
                        : db.AttachXref(exportPath, xrefName);

                    BlockTableRecord curMs = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForWrite);
                    BlockReference xrefRef = new BlockReference(Point3d.Origin, xrefBtrId);
                    xrefRef.Layer = "0";
                    curMs.AppendEntity(xrefRef);
                    tr.AddNewlyCreatedDBObject(xrefRef, true);

                    if (opts.SendToBack)
                    {
                        try
                        {
                            DrawOrderTable dot = (DrawOrderTable)tr.GetObject(curMs.DrawOrderTableId, OpenMode.ForWrite);
                            ObjectIdCollection moveIds = new ObjectIdCollection();
                            moveIds.Add(xrefRef.ObjectId);
                            dot.MoveToBottom(moveIds);
                        }
                        catch { }
                    }

                    // 5. 遍历所有 Layout 视口，将原冻结的建筑图层映射追加为 XrefName|LayerName
                    if (opts.SyncViewportFrozenLayers)
                    {
                        res.UpdatedViewportFrozenCount = SyncViewportFrozenXrefLayers(db, tr, xrefName, exportedLayerSet);
                    }

                    tr.Commit();
                }

                res.ExportedLayerNames.AddRange(exportedLayerSet);
                res.Success = true;
                res.Message = string.Format("已剥离 {0} 个底图图元至 {1}（Overlay 挂载，同步 {2} 处视口冻结图层）。",
                    res.ExportedEntityCount, Path.GetFileName(exportPath), res.UpdatedViewportFrozenCount);
                if (ed != null)
                {
                    ed.WriteMessage("\n[XY翻图工作流·Xref] " + res.Message + "\n");
                }
            }

            return res;
        }

        private static string BuildExportXrefPath(Database db, string prefix)
        {
            string dir = "";
            string origName = "BaseDrawing";
            if (db != null && !string.IsNullOrEmpty(db.Filename))
            {
                dir = Path.GetDirectoryName(db.Filename);
                origName = Path.GetFileNameWithoutExtension(db.Filename);
            }
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                dir = Environment.CurrentDirectory;
            }
            string safePrefix = string.IsNullOrEmpty(prefix) ? "Xref_Base_" : prefix;
            return Path.Combine(dir, safePrefix + origName + ".dwg");
        }

        private static bool IsUnexplodedCustomEntity(Entity ent)
        {
            if (ent == null) return false;
            if (ent is ProxyEntity) return true;
            try
            {
                string rxName = ent.GetRXClass().Name ?? "";
                if (rxName.StartsWith("TDb", StringComparison.OrdinalIgnoreCase) ||
                    rxName.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool FlattenEntityZ(Entity ent)
        {
            if (ent == null) return false;
            bool changed = false;
            try
            {
                if (ent is Line)
                {
                    Line ln = (Line)ent;
                    if (Math.Abs(ln.StartPoint.Z) > 1e-6 || Math.Abs(ln.EndPoint.Z) > 1e-6)
                    {
                        ln.UpgradeOpen();
                        ln.StartPoint = new Point3d(ln.StartPoint.X, ln.StartPoint.Y, 0);
                        ln.EndPoint = new Point3d(ln.EndPoint.X, ln.EndPoint.Y, 0);
                        changed = true;
                    }
                }
                else if (ent is Polyline)
                {
                    Polyline pl = (Polyline)ent;
                    if (Math.Abs(pl.Elevation) > 1e-6)
                    {
                        pl.UpgradeOpen();
                        pl.Elevation = 0;
                        changed = true;
                    }
                }
                else if (ent is Circle)
                {
                    Circle cir = (Circle)ent;
                    if (Math.Abs(cir.Center.Z) > 1e-6)
                    {
                        cir.UpgradeOpen();
                        cir.Center = new Point3d(cir.Center.X, cir.Center.Y, 0);
                        changed = true;
                    }
                }
                else if (ent is Arc)
                {
                    Arc arc = (Arc)ent;
                    if (Math.Abs(arc.Center.Z) > 1e-6)
                    {
                        arc.UpgradeOpen();
                        arc.Center = new Point3d(arc.Center.X, arc.Center.Y, 0);
                        changed = true;
                    }
                }
                else if (ent is DBText)
                {
                    DBText txt = (DBText)ent;
                    if (Math.Abs(txt.Position.Z) > 1e-6)
                    {
                        txt.UpgradeOpen();
                        txt.Position = new Point3d(txt.Position.X, txt.Position.Y, 0);
                        changed = true;
                    }
                }
                else if (ent is MText)
                {
                    MText mt = (MText)ent;
                    if (Math.Abs(mt.Location.Z) > 1e-6)
                    {
                        mt.UpgradeOpen();
                        mt.Location = new Point3d(mt.Location.X, mt.Location.Y, 0);
                        changed = true;
                    }
                }
                else if (ent is BlockReference)
                {
                    BlockReference br = (BlockReference)ent;
                    if (Math.Abs(br.Position.Z) > 1e-6)
                    {
                        br.UpgradeOpen();
                        br.Position = new Point3d(br.Position.X, br.Position.Y, 0);
                        changed = true;
                    }
                }
            }
            catch { }
            return changed;
        }

        private static void PurgeDatabase(Database db, Transaction tr)
        {
            for (int round = 0; round < 3; round++)
            {
                ObjectIdCollection ids = new ObjectIdCollection();
                CollectPurgeCandidates(tr, db.BlockTableId, ids);
                CollectPurgeCandidates(tr, db.LayerTableId, ids);
                CollectPurgeCandidates(tr, db.LinetypeTableId, ids);
                CollectPurgeCandidates(tr, db.TextStyleTableId, ids);
                if (ids.Count == 0) break;

                db.Purge(ids);
                if (ids.Count == 0) break;

                foreach (ObjectId pid in ids)
                {
                    try
                    {
                        DBObject obj = tr.GetObject(pid, OpenMode.ForWrite, false);
                        if (obj != null && !obj.IsErased) obj.Erase(true);
                    }
                    catch { }
                }
            }
        }

        private static void CollectPurgeCandidates(Transaction tr, ObjectId tableId, ObjectIdCollection ids)
        {
            SymbolTable tbl = tr.GetObject(tableId, OpenMode.ForRead, false) as SymbolTable;
            if (tbl == null) return;
            foreach (ObjectId id in tbl)
            {
                SymbolTableRecord rec = tr.GetObject(id, OpenMode.ForRead, false) as SymbolTableRecord;
                if (rec == null || rec.IsErased) continue;
                string n = rec.Name ?? "";
                if (string.Equals(n, "0", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Defpoints", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Standard", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Continuous", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("*", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                ids.Add(id);
            }
        }

        private static int SyncViewportFrozenXrefLayers(
            Database db,
            Transaction tr,
            string xrefName,
            HashSet<string> exportedLayers)
        {
            int updatedCount = 0;
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            DBDictionary layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);

            foreach (DBDictionaryEntry entry in layoutDict)
            {
                if (string.Equals(entry.Key, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                Layout layout = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                if (layout == null) continue;

                BlockTableRecord psBtr = tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead) as BlockTableRecord;
                if (psBtr == null) continue;

                foreach (ObjectId entId in psBtr)
                {
                    Viewport vp = tr.GetObject(entId, OpenMode.ForRead, false) as Viewport;
                    if (vp == null || vp.Number <= 1) continue;

                    ObjectIdCollection frozenIds = vp.GetFrozenLayers();
                    if (frozenIds == null || frozenIds.Count == 0) continue;

                    ObjectIdCollection xrefFreezeIds = new ObjectIdCollection();
                    foreach (ObjectId lid in frozenIds)
                    {
                        LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead, false) as LayerTableRecord;
                        if (ltr == null || string.IsNullOrEmpty(ltr.Name)) continue;
                        if (!exportedLayers.Contains(ltr.Name)) continue;

                        string xrefLayerName = xrefName + "|" + ltr.Name;
                        if (lt.Has(xrefLayerName))
                        {
                            ObjectId xLid = lt[xrefLayerName];
                            if (!frozenIds.Contains(xLid) && !xrefFreezeIds.Contains(xLid))
                            {
                                xrefFreezeIds.Add(xLid);
                            }
                        }
                    }

                    if (xrefFreezeIds.Count > 0)
                    {
                        vp.UpgradeOpen();
                        vp.FreezeLayersInViewport(xrefFreezeIds.GetEnumerator());
                        updatedCount += xrefFreezeIds.Count;
                    }
                }
            }
            return updatedCount;
        }
    }
}
