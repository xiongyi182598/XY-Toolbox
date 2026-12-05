using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.Operators
{
    /// <summary>
    /// 3.3 变异户型拓扑匹配与约束求解算子：
    /// 提取房间面积(±15%)、长宽比、主方向及门窗洞口方位作为指纹；
    /// 匹配后按 CenterBetweenWalls(居中平移) / SnapToCorner(贴墙角0mm对齐) 重定位家具洁具（禁止非等比拉伸图块）；
    /// 未匹配或变异超限房间跳过并在外框生成红色云线标记。
    /// </summary>
    public static class TopologyMatchOperator
    {
        public const string LAYER_VARIANT_CLOUD = "XY_工作流_变异云线";

        public static TopologyMatchResult Execute(
            Database db,
            IEnumerable<ObjectId> templateRoomIds,
            IEnumerable<ObjectId> targetRoomIds)
        {
            TopologyMatchResult res = new TopologyMatchResult();
            if (db == null || templateRoomIds == null || targetRoomIds == null)
            {
                res.Message = "模板房间或目标房间轮廓集合为空。";
                return res;
            }

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    List<BlockReference> allModelBlocks = CollectFurnitureAndOpenings(db, tr);

                    List<RoomFingerprint> templates = new List<RoomFingerprint>();
                    foreach (ObjectId tid in templateRoomIds)
                    {
                        RoomFingerprint fp = ExtractRoomFingerprint(tr, tid, allModelBlocks, true);
                        if (fp != null) templates.Add(fp);
                    }

                    if (templates.Count == 0)
                    {
                        tr.Commit();
                        res.Message = "未能从选定模板轮廓中提取有效的封闭房间指纹（请确认轮廓为闭合多段线）。";
                        return res;
                    }

                    ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                    BlockTableRecord msBtr = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForWrite);

                    foreach (ObjectId tgtId in targetRoomIds)
                    {
                        RoomFingerprint tgtFp = ExtractRoomFingerprint(tr, tgtId, allModelBlocks, false);
                        if (tgtFp == null) continue;

                        RoomFingerprint bestTpl = FindBestMatchingTemplate(tgtFp, templates);
                        if (bestTpl == null)
                        {
                            res.UnmatchedVariantCount++;
                            ObjectId cloudId = AppendRedRevisionCloud(db, tr, msBtr, LAYER_VARIANT_CLOUD, tgtFp.Bounds);
                            AuditIssue issue = new AuditIssue
                            {
                                IssueType = "UnmatchedRoomVariant",
                                Severity = "Warning",
                                Layer = LAYER_VARIANT_CLOUD,
                                Description = string.Format("变异户型区域未匹配（面积 {0:0.0}㎡，洞口 {1} 个），已跳过并标红云线",
                                    tgtFp.Area / 1000000.0, tgtFp.OpeningCount),
                                EntityHandle = tgtId.Handle.ToString(),
                                CloudEntityId = cloudId
                            };
                            issue.SetBounds(tgtFp.Bounds);
                            res.VariantIssues.Add(issue);
                            continue;
                        }

                        res.MatchedRoomCount++;
                        int moved = ApplyConstraintsToTargetRoom(tr, bestTpl, tgtFp, allModelBlocks);
                        res.RepositionedBlockCount += moved;
                    }

                    tr.Commit();
                }
            }

            res.Success = true;
            res.Message = string.Format("拓扑匹配完成：成功匹配 {0} 个房间、重定位 {1} 个家具/洁具块，跳过变异区域 {2} 处。",
                res.MatchedRoomCount, res.RepositionedBlockCount, res.UnmatchedVariantCount);
            return res;
        }

        public static RoomFingerprint ExtractRoomFingerprint(
            Transaction tr,
            ObjectId roomCurveId,
            List<BlockReference> allBlocks,
            bool captureAnchors)
        {
            if (roomCurveId.IsNull || !roomCurveId.IsValid || roomCurveId.IsErased) return null;
            Curve curve = tr.GetObject(roomCurveId, OpenMode.ForRead, false) as Curve;
            if (curve == null || !curve.Closed) return null;

            Extents3d ext;
            double area;
            try
            {
                ext = curve.GeometricExtents;
                area = curve.Area;
            }
            catch
            {
                return null;
            }

            if (area < 1e-2) return null;

            double w = Math.Max(ext.MaxPoint.X - ext.MinPoint.X, 1.0);
            double h = Math.Max(ext.MaxPoint.Y - ext.MinPoint.Y, 1.0);
            double aspect = Math.Max(w, h) / Math.Max(Math.Min(w, h), 1.0);
            double majorAngle = (w >= h) ? 0.0 : Math.PI * 0.5;

            Point3d roomCenter = new Point3d(
                (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                0);

            int openings = 0;
            Vector2d primaryOpenDir = new Vector2d(1, 0);
            double bestOpenDist = double.MaxValue;

            List<AnchorConstraint> anchors = new List<AnchorConstraint>();
            Extents3d expandedExt = new Extents3d(
                new Point3d(ext.MinPoint.X - 250, ext.MinPoint.Y - 250, -1e6),
                new Point3d(ext.MaxPoint.X + 250, ext.MaxPoint.Y + 250, 1e6));

            if (allBlocks != null)
            {
                foreach (BlockReference br in allBlocks)
                {
                    if (br == null || br.IsErased) continue;
                    Point3d p = br.Position;

                    if (IsOpeningBlock(br))
                    {
                        if (IsPointInExtents2d(p, expandedExt))
                        {
                            openings++;
                            double d = p.DistanceTo(roomCenter);
                            if (d < bestOpenDist && d > 1e-3)
                            {
                                bestOpenDist = d;
                                Vector3d dv = (p - roomCenter).GetNormal();
                                primaryOpenDir = new Vector2d(dv.X, dv.Y);
                            }
                        }
                        continue;
                    }

                    if (captureAnchors && IsPointInExtents2d(p, ext) && !IsOpeningBlock(br))
                    {
                        double u = (p.X - ext.MinPoint.X) / w;
                        double v = (p.Y - ext.MinPoint.Y) / h;
                        AnchorConstraintMode mode = InferConstraintMode(u, v);

                        anchors.Add(new AnchorConstraint
                        {
                            BlockName = GetEffectiveBlockName(tr, br),
                            Layer = br.Layer ?? "",
                            NormU = u,
                            NormV = v,
                            LocalRotation = br.Rotation,
                            Mode = mode,
                            SourceEntityId = br.ObjectId
                        });
                    }
                }
            }

            return new RoomFingerprint
            {
                PolylineId = roomCurveId,
                RoomKey = roomCurveId.Handle.ToString(),
                Bounds = ext,
                Area = area,
                AspectRatio = aspect,
                MajorAxisAngle = majorAngle,
                OpeningCount = openings,
                PrimaryOpeningDir = primaryOpenDir,
                Anchors = anchors
            };
        }

        private static RoomFingerprint FindBestMatchingTemplate(RoomFingerprint tgt, List<RoomFingerprint> templates)
        {
            RoomFingerprint best = null;
            double bestScore = double.MaxValue;

            foreach (RoomFingerprint tpl in templates)
            {
                if (tpl.Area <= 1e-2) continue;
                double areaRatioDiff = Math.Abs(tgt.Area - tpl.Area) / tpl.Area;
                if (areaRatioDiff > 0.15) continue; // 面积容差 ±15%

                double aspectDiff = Math.Abs(tgt.AspectRatio - tpl.AspectRatio);
                if (aspectDiff > 0.45) continue;

                // 方向角一致性校验：防止面积接近但旋转 90° 的房间错位匹配
                double openDot = tgt.PrimaryOpeningDir.X * tpl.PrimaryOpeningDir.X +
                                 tgt.PrimaryOpeningDir.Y * tpl.PrimaryOpeningDir.Y;
                double dirPenalty = (tgt.OpeningCount > 0 && tpl.OpeningCount > 0) ? (1.0 - openDot) * 0.5 : 0.0;
                if (Math.Abs(tgt.MajorAxisAngle - tpl.MajorAxisAngle) > 0.25 && openDot < 0.2)
                {
                    continue;
                }

                double openDiff = Math.Abs(tgt.OpeningCount - tpl.OpeningCount) * 0.15;
                double score = areaRatioDiff + aspectDiff * 0.5 + openDiff + dirPenalty;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = tpl;
                }
            }

            return best;
        }

        private static int ApplyConstraintsToTargetRoom(
            Transaction tr,
            RoomFingerprint tpl,
            RoomFingerprint tgt,
            List<BlockReference> allBlocks)
        {
            int moved = 0;
            double tgtW = Math.Max(tgt.Bounds.MaxPoint.X - tgt.Bounds.MinPoint.X, 1.0);
            double tgtH = Math.Max(tgt.Bounds.MaxPoint.Y - tgt.Bounds.MinPoint.Y, 1.0);

            List<BlockReference> tgtRoomBlocks = new List<BlockReference>();
            foreach (BlockReference br in allBlocks)
            {
                if (br == null || br.IsErased || IsOpeningBlock(br)) continue;
                if (IsPointInExtents2d(br.Position, tgt.Bounds))
                {
                    tgtRoomBlocks.Add(br);
                }
            }

            HashSet<ObjectId> usedTargetIds = new HashSet<ObjectId>();

            foreach (AnchorConstraint anchor in tpl.Anchors)
            {
                BlockReference matchBr = null;
                foreach (BlockReference candidate in tgtRoomBlocks)
                {
                    if (usedTargetIds.Contains(candidate.ObjectId)) continue;
                    string cName = GetEffectiveBlockName(tr, candidate);
                    if (string.Equals(cName, anchor.BlockName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchBr = candidate;
                        break;
                    }
                }
                if (matchBr == null) continue;
                usedTargetIds.Add(matchBr.ObjectId);

                double u = anchor.NormU;
                double v = anchor.NormV;

                // 约束求解（仅平移对齐，绝对禁止对家具/洁具块做非等比拉伸变形）
                if (anchor.Mode == AnchorConstraintMode.CenterBetweenWalls)
                {
                    if (Math.Abs(u - 0.5) <= 0.15) u = 0.5;
                    if (Math.Abs(v - 0.5) <= 0.15) v = 0.5;
                }

                Point3d desiredPos = new Point3d(
                    tgt.Bounds.MinPoint.X + u * tgtW,
                    tgt.Bounds.MinPoint.Y + v * tgtH,
                    matchBr.Position.Z);

                if (anchor.Mode == AnchorConstraintMode.SnapToCorner)
                {
                    Vector3d snapShift = ComputeCornerSnapShift(matchBr, desiredPos, tgt.Bounds);
                    desiredPos = desiredPos + snapShift;
                }

                Vector3d delta = desiredPos - matchBr.Position;
                if (delta.Length > 1e-3)
                {
                    matchBr.UpgradeOpen();
                    matchBr.TransformBy(Matrix3d.Displacement(delta));
                    moved++;
                }
            }

            return moved;
        }

        private static Vector3d ComputeCornerSnapShift(BlockReference br, Point3d desiredPos, Extents3d roomExt)
        {
            try
            {
                Extents3d bExt = br.GeometricExtents;
                Point3d curPos = br.Position;
                Extents3d movedExt = new Extents3d(
                    bExt.MinPoint + (desiredPos - curPos),
                    bExt.MaxPoint + (desiredPos - curPos));

                double dx = 0;
                double dy = 0;
                double distLeft = Math.Abs(movedExt.MinPoint.X - roomExt.MinPoint.X);
                double distRight = Math.Abs(roomExt.MaxPoint.X - movedExt.MaxPoint.X);
                if (Math.Min(distLeft, distRight) < 300.0)
                {
                    dx = (distLeft <= distRight)
                        ? (roomExt.MinPoint.X - movedExt.MinPoint.X)
                        : (roomExt.MaxPoint.X - movedExt.MaxPoint.X);
                }

                double distBottom = Math.Abs(movedExt.MinPoint.Y - roomExt.MinPoint.Y);
                double distTop = Math.Abs(roomExt.MaxPoint.Y - movedExt.MaxPoint.Y);
                if (Math.Min(distBottom, distTop) < 300.0)
                {
                    dy = (distBottom <= distTop)
                        ? (roomExt.MinPoint.Y - movedExt.MinPoint.Y)
                        : (roomExt.MaxPoint.Y - movedExt.MaxPoint.Y);
                }

                return new Vector3d(dx, dy, 0);
            }
            catch
            {
                return new Vector3d(0, 0, 0);
            }
        }

        private static AnchorConstraintMode InferConstraintMode(double u, double v)
        {
            bool nearCornerX = (u <= 0.25 || u >= 0.75);
            bool nearCornerY = (v <= 0.25 || v >= 0.75);
            if (nearCornerX && nearCornerY) return AnchorConstraintMode.SnapToCorner;
            if ((u >= 0.35 && u <= 0.65) || (v >= 0.35 && v <= 0.65)) return AnchorConstraintMode.CenterBetweenWalls;
            return AnchorConstraintMode.KeepNormalized;
        }

        private static List<BlockReference> CollectFurnitureAndOpenings(Database db, Transaction tr)
        {
            List<BlockReference> list = new List<BlockReference>();
            ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(db);
            BlockTableRecord msBtr = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForRead);
            foreach (ObjectId id in msBtr)
            {
                BlockReference br = tr.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                if (br != null && !br.IsErased) list.Add(br);
            }
            return list;
        }

        private static bool IsOpeningBlock(BlockReference br)
        {
            string lyr = br.Layer ?? "";
            string name = br.Name ?? "";
            return lyr.IndexOf("DOOR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("WIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("门", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   lyr.IndexOf("窗", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("DorLib", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("WinLib", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetEffectiveBlockName(Transaction tr, BlockReference br)
        {
            if (br == null) return "";
            try
            {
                if (br.IsDynamicBlock && !br.DynamicBlockTableRecord.IsNull)
                {
                    BlockTableRecord btr = tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead, false) as BlockTableRecord;
                    if (btr != null) return btr.Name ?? br.Name;
                }
            }
            catch { }
            return br.Name ?? "";
        }

        private static bool IsPointInExtents2d(Point3d p, Extents3d ext)
        {
            return p.X >= ext.MinPoint.X && p.X <= ext.MaxPoint.X &&
                   p.Y >= ext.MinPoint.Y && p.Y <= ext.MaxPoint.Y;
        }

        public static ObjectId AppendRedRevisionCloud(
            Database db,
            Transaction tr,
            BlockTableRecord spaceBtr,
            string layerName,
            Extents3d bounds)
        {
            EnsureCloudLayer(db, tr, layerName);
            double minX = bounds.MinPoint.X - 150.0;
            double minY = bounds.MinPoint.Y - 150.0;
            double maxX = bounds.MaxPoint.X + 150.0;
            double maxY = bounds.MaxPoint.Y + 150.0;

            Polyline cloud = new Polyline();
            cloud.Layer = layerName;
            cloud.Color = Color.FromColorIndex(ColorMethod.ByAci, 1);
            cloud.Closed = true;

            List<Point2d> pts = new List<Point2d>();
            AddSegmentedEdge(pts, new Point2d(minX, minY), new Point2d(maxX, minY), 350.0);
            AddSegmentedEdge(pts, new Point2d(maxX, minY), new Point2d(maxX, maxY), 350.0);
            AddSegmentedEdge(pts, new Point2d(maxX, maxY), new Point2d(minX, maxY), 350.0);
            AddSegmentedEdge(pts, new Point2d(minX, maxY), new Point2d(minX, minY), 350.0);

            for (int i = 0; i < pts.Count; i++)
            {
                cloud.AddVertexAt(i, pts[i], 0.35, 0, 0);
            }

            ObjectId cid = spaceBtr.AppendEntity(cloud);
            tr.AddNewlyCreatedDBObject(cloud, true);
            return cid;
        }

        private static void AddSegmentedEdge(List<Point2d> pts, Point2d a, Point2d b, double stepLen)
        {
            double dist = a.GetDistanceTo(b);
            int n = Math.Max(2, (int)Math.Ceiling(dist / stepLen));
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / (double)n;
                pts.Add(new Point2d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
            }
        }

        private static void EnsureCloudLayer(Database db, Transaction tr, string layerName)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(layerName))
            {
                lt.UpgradeOpen();
                LayerTableRecord ltr = new LayerTableRecord();
                ltr.Name = layerName;
                ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 1);
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
        }
    }
}
