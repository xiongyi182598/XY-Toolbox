using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Adapters;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.Operators
{
    /// <summary>
    /// 3.6 冲突审图算子：
    /// 检测家具/洁具与结构柱、门开启扇弧线碰撞，以及开关是否落在门扇开启背后；
    /// 自动绘制红色云线标红，并在存在活跃界面与 AI 配置时可选补充 VLM 局部建议。
    /// </summary>
    public static class RuleAuditOperator
    {
        public const string LAYER_AUDIT_CLOUD = "XY_工作流_审图云线";

        public static RuleAuditResult Execute(
            Database db,
            Document activeDocOrNull,
            IEnumerable<ObjectId> scopeIds,
            bool requestVlmSuggestions)
        {
            RuleAuditResult res = new RuleAuditResult();
            if (db == null)
            {
                res.Message = "无效的数据库实例。";
                return res;
            }

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                    BlockTableRecord msBtr = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForWrite);

                    HashSet<ObjectId> scopeSet = null;
                    if (scopeIds != null)
                    {
                        scopeSet = new HashSet<ObjectId>();
                        foreach (ObjectId sid in scopeIds)
                        {
                            if (!sid.IsNull && sid.IsValid && !sid.IsErased) scopeSet.Add(sid);
                        }
                        if (scopeSet.Count == 0) scopeSet = null;
                    }

                    List<Entity> columns = new List<Entity>();
                    List<BlockReference> furnitures = new List<BlockReference>();
                    List<BlockReference> switches = new List<BlockReference>();
                    List<Arc> doorSwings = new List<Arc>();

                    foreach (ObjectId id in msBtr)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        if (string.Equals(ent.Layer, LAYER_AUDIT_CLOUD, StringComparison.OrdinalIgnoreCase)) continue;

                        if (IsColumnEntity(ent))
                        {
                            columns.Add(ent);
                        }
                        else if (ent is Arc && IsDoorLayerOrArc(ent))
                        {
                            doorSwings.Add((Arc)ent);
                        }
                        else if (ent is BlockReference)
                        {
                            BlockReference br = (BlockReference)ent;
                            if (IsDoorBlock(br))
                            {
                                CollectDoorSwingArcsFromBlock(tr, br, doorSwings);
                            }
                            else if (IsSwitchBlock(br))
                            {
                                if (scopeSet == null || scopeSet.Contains(id)) switches.Add(br);
                            }
                            else if (IsFurnitureOrSanitary(br))
                            {
                                if (scopeSet == null || scopeSet.Contains(id)) furnitures.Add(br);
                            }
                        }
                    }

                    // 1. 检测家具/洁具与结构柱几何碰撞
                    foreach (BlockReference furn in furnitures)
                    {
                        Extents3d fExt;
                        try { fExt = furn.GeometricExtents; }
                        catch { continue; }

                        foreach (Entity col in columns)
                        {
                            Extents3d cExt;
                            try { cExt = col.GeometricExtents; }
                            catch { continue; }

                            if (!ExtentsOverlap2d(fExt, cExt, -5.0)) continue;
                            if (HasRealIntersection(furn, col))
                            {
                                res.ColumnCollisionCount++;
                                ObjectId cloudId = TopologyMatchOperator.AppendRedRevisionCloud(db, tr, msBtr, LAYER_AUDIT_CLOUD, fExt);
                                AuditIssue issue = new AuditIssue
                                {
                                    IssueType = "ColumnCollision",
                                    Severity = "Error",
                                    Layer = LAYER_AUDIT_CLOUD,
                                    Description = string.Format("家具/洁具 [{0}] 与结构柱碰撞", furn.Name),
                                    EntityHandle = furn.Handle.ToString(),
                                    CloudEntityId = cloudId
                                };
                                issue.SetBounds(fExt);
                                res.Issues.Add(issue);
                                break;
                            }
                        }

                        // 2. 检测家具/洁具与门开启扇弧线碰撞
                        foreach (Arc swing in doorSwings)
                        {
                            Extents3d sExt;
                            try { sExt = swing.GeometricExtents; }
                            catch { continue; }

                            if (!ExtentsOverlap2d(fExt, sExt, -5.0)) continue;
                            if (HasRealIntersection(furn, swing))
                            {
                                res.DoorSwingCollisionCount++;
                                ObjectId cloudId = TopologyMatchOperator.AppendRedRevisionCloud(db, tr, msBtr, LAYER_AUDIT_CLOUD, fExt);
                                AuditIssue issue = new AuditIssue
                                {
                                    IssueType = "DoorSwingCollision",
                                    Severity = "Warning",
                                    Layer = LAYER_AUDIT_CLOUD,
                                    Description = string.Format("家具/洁具 [{0}] 与门开启扇发生碰撞", furn.Name),
                                    EntityHandle = furn.Handle.ToString(),
                                    CloudEntityId = cloudId
                                };
                                issue.SetBounds(fExt);
                                res.Issues.Add(issue);
                                break;
                            }
                        }
                    }

                    // 3. 检测开关是否落在门开启扇背后扇区内
                    foreach (BlockReference sw in switches)
                    {
                        Point3d swPt = sw.Position;
                        foreach (Arc swing in doorSwings)
                        {
                            if (IsPointInsideDoorSwingSector(swPt, swing))
                            {
                                res.SwitchBehindDoorCount++;
                                Extents3d swExt;
                                try { swExt = sw.GeometricExtents; }
                                catch { swExt = new Extents3d(swPt - new Vector3d(150, 150, 0), swPt + new Vector3d(150, 150, 0)); }

                                ObjectId cloudId = TopologyMatchOperator.AppendRedRevisionCloud(db, tr, msBtr, LAYER_AUDIT_CLOUD, swExt);
                                AuditIssue issue = new AuditIssue
                                {
                                    IssueType = "SwitchBehindDoor",
                                    Severity = "Error",
                                    Layer = LAYER_AUDIT_CLOUD,
                                    Description = string.Format("开关 [{0}] 落在门开启扇背后，建议移至门锁侧", sw.Name),
                                    EntityHandle = sw.Handle.ToString(),
                                    CloudEntityId = cloudId
                                };
                                issue.SetBounds(swExt);
                                res.Issues.Add(issue);
                                break;
                            }
                        }
                    }

                    tr.Commit();
                }

                // 仅在活跃前景会话且用户开启 AI 时补充 VLM 局部建议（绝不阻塞或失败中断审图结果）
                if (requestVlmSuggestions && activeDocOrNull != null && res.Issues.Count > 0 && AiGatewayAdapter.IsConfigured())
                {
                    try
                    {
                        byte[] png = AiGatewayAdapter.CaptureActiveViewPng(activeDocOrNull, 1024);
                        string err;
                        string summary = string.Format("共发现 {0} 处冲突，首条：{1}", res.Issues.Count, res.Issues[0].Description);
                        string advice = AiGatewayAdapter.RequestVlmCollisionAdvice(png, summary, out err);
                        if (!string.IsNullOrEmpty(advice))
                        {
                            res.Issues[0].VlmSuggestion = advice;
                        }
                    }
                    catch { }
                }
            }

            res.Success = true;
            res.Message = string.Format("冲突审图完成：柱碰撞 {0} 处、门扇碰撞 {1} 处、门后开关 {2} 处。",
                res.ColumnCollisionCount, res.DoorSwingCollisionCount, res.SwitchBehindDoorCount);
            return res;
        }

        private static bool HasRealIntersection(Entity a, Entity b)
        {
            try
            {
                Point3dCollection pts = new Point3dCollection();
                a.IntersectWith(b, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero);
                return pts.Count > 0;
            }
            catch
            {
                return true;
            }
        }

        private static void CollectDoorSwingArcsFromBlock(Transaction tr, BlockReference br, List<Arc> doorSwings)
        {
            try
            {
                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead, false) as BlockTableRecord;
                if (btr == null || btr.IsFromExternalReference) return;
                Matrix3d mat = br.BlockTransform;
                foreach (ObjectId cid in btr)
                {
                    Arc a = tr.GetObject(cid, OpenMode.ForRead, false) as Arc;
                    if (a == null || a.Radius < 300.0 || a.Radius > 2000.0) continue;
                    Arc clone = a.Clone() as Arc;
                    if (clone != null)
                    {
                        try
                        {
                            clone.TransformBy(mat);
                            doorSwings.Add(clone);
                        }
                        catch { clone.Dispose(); }
                    }
                }
            }
            catch { }
        }

        private static bool IsPointInsideDoorSwingSector(Point3d pt, Arc swing)
        {
            if (swing == null) return false;
            double dist = new Point2d(pt.X, pt.Y).GetDistanceTo(new Point2d(swing.Center.X, swing.Center.Y));
            if (dist > swing.Radius + 80.0 || dist < 100.0) return false;

            double ang = Math.Atan2(pt.Y - swing.Center.Y, pt.X - swing.Center.X);
            return IsAngleBetween(ang, swing.StartAngle, swing.EndAngle);
        }

        private static bool IsAngleBetween(double angle, double start, double end)
        {
            double twoPi = Math.PI * 2.0;
            angle = ((angle % twoPi) + twoPi) % twoPi;
            start = ((start % twoPi) + twoPi) % twoPi;
            end = ((end % twoPi) + twoPi) % twoPi;
            if (start <= end) return angle >= start && angle <= end;
            return angle >= start || angle <= end;
        }

        private static bool ExtentsOverlap2d(Extents3d a, Extents3d b, double tol)
        {
            return a.MaxPoint.X + tol >= b.MinPoint.X && b.MaxPoint.X + tol >= a.MinPoint.X &&
                   a.MaxPoint.Y + tol >= b.MinPoint.Y && b.MaxPoint.Y + tol >= a.MinPoint.Y;
        }

        private static bool IsColumnEntity(Entity ent)
        {
            string lyr = ent.Layer ?? "";
            return lyr.IndexOf("COL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("柱", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsDoorLayerOrArc(Entity ent)
        {
            string lyr = ent.Layer ?? "";
            return lyr.IndexOf("DOOR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("门", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsDoorBlock(BlockReference br)
        {
            string lyr = br.Layer ?? "";
            string name = br.Name ?? "";
            return lyr.IndexOf("DOOR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("门", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("DorLib", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsSwitchBlock(BlockReference br)
        {
            string lyr = br.Layer ?? "";
            string name = br.Name ?? "";
            return lyr.IndexOf("SWITCH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("开关", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("开关", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("SWITCH", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsFurnitureOrSanitary(BlockReference br)
        {
            string lyr = br.Layer ?? "";
            return lyr.IndexOf("FURN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("SAN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("家具", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("洁具", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("布置", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("I-JJ", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
