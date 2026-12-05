using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Adapters;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.Operators
{
    /// <summary>
    /// 3.2 镜像户型与智能防反字算子：
    /// 支持全局轴线镜像与封闭房间局部原地镜像；
    /// 自动执行 DBText/MText 防反字与对齐反转、静态块属性视觉中心对称重映射、动态块 Flip 翻转、MLeader 防穿字、Hatch 铺装角补偿
    /// </summary>
    public static class SmartMirrorOperator
    {
        private class AttrCenterSnapshot
        {
            public ObjectId AttrId;
            public Point3d PreCenter;
        }

        public static SmartMirrorResult ExecuteGlobalMirror(
            Database db,
            Point3d axisPt1,
            Point3d axisPt2,
            IEnumerable<ObjectId> targetEntityIds,
            SmartMirrorOptions opts)
        {
            SmartMirrorResult res = new SmartMirrorResult();
            if (db == null || targetEntityIds == null)
            {
                res.Message = "无效的数据库或目标图元集合。";
                return res;
            }
            if (axisPt1.DistanceTo(axisPt2) < 1e-6)
            {
                res.Message = "镜像轴线两点重合，无法构造镜像变换。";
                return res;
            }
            if (opts == null) opts = new SmartMirrorOptions();

            Matrix3d mirrorMat = Matrix3d.Mirroring(new Line3d(axisPt1, axisPt2));
            Vector3d axisVec = (axisPt2 - axisPt1).GetNormal();
            double axisAngle = Math.Atan2(axisVec.Y, axisVec.X);

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ApplyMirrorToIds(db, tr, mirrorMat, axisAngle, targetEntityIds, opts, res);
                    tr.Commit();
                }
            }

            res.Success = true;
            res.Message = string.Format("已完成智能镜像：共变换 {0} 个图元（防反字 {1} / 块属性 {2} / 动态块 {3} / 填充补偿 {4}）。",
                res.TransformedEntityCount, res.TextAntiMirrorCount, res.StaticBlockAttrFixedCount,
                res.DynamicBlockFlipCount, res.HatchCompensatedCount);
            return res;
        }

        /// <summary>
        /// 按封闭房间多段线局部原地镜像（依据房间包围盒中心构造水平/垂直镜像轴）
        /// </summary>
        public static SmartMirrorResult ExecuteLocalRoomMirrors(
            Database db,
            IEnumerable<ObjectId> roomPolylineIds,
            IEnumerable<ObjectId> candidateEntityIds,
            bool horizontalMirror,
            SmartMirrorOptions opts)
        {
            SmartMirrorResult res = new SmartMirrorResult();
            if (db == null || roomPolylineIds == null || candidateEntityIds == null)
            {
                res.Message = "无效的房间轮廓或图元集合。";
                return res;
            }
            if (opts == null) opts = new SmartMirrorOptions();

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    List<ObjectId> pool = new List<ObjectId>();
                    foreach (ObjectId id in candidateEntityIds)
                    {
                        if (!id.IsNull && id.IsValid && !id.IsErased) pool.Add(id);
                    }
                    HashSet<ObjectId> movedSet = new HashSet<ObjectId>();

                    foreach (ObjectId roomId in roomPolylineIds)
                    {
                        Curve roomCurve = tr.GetObject(roomId, OpenMode.ForRead, false) as Curve;
                        if (roomCurve == null) continue;

                        Extents3d roomExt;
                        try { roomExt = roomCurve.GeometricExtents; }
                        catch { continue; }

                        Point3d center = new Point3d(
                            (roomExt.MinPoint.X + roomExt.MaxPoint.X) * 0.5,
                            (roomExt.MinPoint.Y + roomExt.MaxPoint.Y) * 0.5,
                            0);

                        Point3d p1 = horizontalMirror ? center : new Point3d(roomExt.MinPoint.X, center.Y, 0);
                        Point3d p2 = horizontalMirror ? new Point3d(center.X, roomExt.MaxPoint.Y, 0) : new Point3d(roomExt.MaxPoint.X, center.Y, 0);
                        if (p1.DistanceTo(p2) < 1e-6) p2 = p1 + (horizontalMirror ? Vector3d.YAxis : Vector3d.XAxis);

                        List<ObjectId> roomEntities = new List<ObjectId>();
                        foreach (ObjectId cid in pool)
                        {
                            if (movedSet.Contains(cid)) continue;
                            Entity ent = tr.GetObject(cid, OpenMode.ForRead, false) as Entity;
                            if (ent == null || ent.IsErased || cid == roomId) continue;
                            try
                            {
                                Extents3d eExt = ent.GeometricExtents;
                                Point3d eCenter = new Point3d(
                                    (eExt.MinPoint.X + eExt.MaxPoint.X) * 0.5,
                                    (eExt.MinPoint.Y + eExt.MaxPoint.Y) * 0.5,
                                    0);
                                if (IsPointInsideBounds2d(eCenter, roomExt))
                                {
                                    roomEntities.Add(cid);
                                    movedSet.Add(cid);
                                }
                            }
                            catch { }
                        }

                        if (roomEntities.Count > 0)
                        {
                            Matrix3d m = Matrix3d.Mirroring(new Line3d(p1, p2));
                            Vector3d av = (p2 - p1).GetNormal();
                            ApplyMirrorToIds(db, tr, m, Math.Atan2(av.Y, av.X), roomEntities, opts, res);
                        }
                    }

                    tr.Commit();
                }
            }

            res.Success = true;
            res.Message = string.Format("局部房间镜像完成：共处理 {0} 个图元。", res.TransformedEntityCount);
            return res;
        }

        private static void ApplyMirrorToIds(
            Database db,
            Transaction tr,
            Matrix3d mirrorMat,
            double axisAngle,
            IEnumerable<ObjectId> targetIds,
            SmartMirrorOptions opts,
            SmartMirrorResult res)
        {
            foreach (ObjectId id in targetIds)
            {
                if (id.IsNull || !id.IsValid || id.IsErased) continue;
                Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                if (ent == null || ent.IsErased) continue;

                // 1. 动态块安全翻转（严禁使用负缩放矩阵）
                BlockReference br = ent as BlockReference;
                if (br != null && opts.FlipDynamicBlocks && br.IsDynamicBlock && HasFlipProperty(br))
                {
                    br.UpgradeOpen();
                    br.Position = br.Position.TransformBy(mirrorMat);
                    ToggleDynamicFlipProperty(br);
                    res.DynamicBlockFlipCount++;
                    res.TransformedEntityCount++;
                    continue;
                }

                // 2. 静态块（如天正导出门窗块）：镜像前先采样所有属性真实 WCS 视觉中心
                List<AttrCenterSnapshot> preAttrCenters = null;
                if (br != null && opts.FixStaticBlockAttributes && br.AttributeCollection != null && br.AttributeCollection.Count > 0)
                {
                    preAttrCenters = new List<AttrCenterSnapshot>();
                    foreach (ObjectId attId in br.AttributeCollection)
                    {
                        AttributeReference att = tr.GetObject(attId, OpenMode.ForRead, false) as AttributeReference;
                        if (att == null || att.IsErased) continue;
                        Point3d a;
                        Vector3d off;
                        AttributeAlignmentAdapter.GetVisualCenterOffset(att, out a, out off);
                        preAttrCenters.Add(new AttrCenterSnapshot { AttrId = attId, PreCenter = a + off });
                    }
                }

                // 3. DBText 镜像前记录真实视觉中心
                DBText dbTxt = ent as DBText;
                Point3d preTextCenter = Point3d.Origin;
                bool hasPreTextCenter = false;
                if (dbTxt != null && opts.FixMirrorText)
                {
                    Point3d a;
                    Vector3d off;
                    AttributeAlignmentAdapter.GetVisualCenterOffset(dbTxt, out a, out off);
                    preTextCenter = a + off;
                    hasPreTextCenter = true;
                }

                // 4. Hatch 记录原填充角度
                Hatch hatch = ent as Hatch;
                double origHatchAngle = 0;
                bool compensateHatch = (hatch != null && opts.CompensateHatchAngle && ShouldCompensateHatch(hatch, opts));
                if (compensateHatch)
                {
                    origHatchAngle = hatch.PatternAngle;
                }

                // 执行几何镜像变换
                ent.UpgradeOpen();
                ent.TransformBy(mirrorMat);
                res.TransformedEntityCount++;

                // 5. 后置修复：静态块属性文字视觉中心对称重映射
                if (preAttrCenters != null)
                {
                    foreach (AttrCenterSnapshot snap in preAttrCenters)
                    {
                        AttributeReference att = tr.GetObject(snap.AttrId, OpenMode.ForWrite, false) as AttributeReference;
                        if (att == null || att.IsErased) continue;

                        Point3d targetWcsCenter = snap.PreCenter.TransformBy(mirrorMat);
                        try { att.IsMirroredInX = false; } catch { }
                        att.Rotation = AttributeAlignmentAdapter.NormalizeReadableAngle(att.Rotation);

                        Point3d curAnchor;
                        Vector3d curOffset;
                        AttributeAlignmentAdapter.GetVisualCenterOffset(att, out curAnchor, out curOffset);
                        AttributeAlignmentAdapter.SetTextLocation(att, targetWcsCenter - curOffset);
                        att.RecordGraphicsModified(true);
                        res.StaticBlockAttrFixedCount++;
                    }
                }

                // 6. 后置修复：DBText 防反字 + 反转左右对齐 + 中心锁死
                if (dbTxt != null && opts.FixMirrorText)
                {
                    try { dbTxt.IsMirroredInX = false; } catch { }
                    FlipDbTextHorizontalAlignment(dbTxt);
                    dbTxt.Rotation = AttributeAlignmentAdapter.NormalizeReadableAngle(dbTxt.Rotation);

                    if (hasPreTextCenter)
                    {
                        Point3d targetCenter = preTextCenter.TransformBy(mirrorMat);
                        Point3d curAnchor;
                        Vector3d curOffset;
                        AttributeAlignmentAdapter.GetVisualCenterOffset(dbTxt, out curAnchor, out curOffset);
                        AttributeAlignmentAdapter.SetTextLocation(dbTxt, targetCenter - curOffset);
                    }
                    else
                    {
                        AttributeAlignmentAdapter.SafeAdjustAlignment(dbTxt, db);
                    }
                    res.TextAntiMirrorCount++;
                }

                // 7. 后置修复：MText 防反字 + 反转左右 Attachment
                MText mTxt = ent as MText;
                if (mTxt != null && opts.FixMirrorText)
                {
                    mTxt.Attachment = FlipMTextAttachment(mTxt.Attachment);
                    mTxt.Rotation = AttributeAlignmentAdapter.NormalizeReadableAngle(mTxt.Rotation);
                    res.TextAntiMirrorCount++;
                }

                // 8. 后置修复：MLeader 着陆方向与文字角度防穿字
                MLeader ml = ent as MLeader;
                if (ml != null && opts.FixMLeaders)
                {
                    try
                    {
                        if (ml.ContentType == ContentType.MTextContent)
                        {
                            MText mt = ml.MText;
                            if (mt != null)
                            {
                                mt.Rotation = AttributeAlignmentAdapter.NormalizeReadableAngle(mt.Rotation);
                                ml.MText = mt;
                            }
                        }
                        res.MLeaderFixedCount++;
                    }
                    catch { }
                }

                // 9. 后置修复：铺装填充角度补偿 (180° - 原角度)
                if (compensateHatch && hatch != null)
                {
                    try
                    {
                        double compAngle = (Math.PI - origHatchAngle) % (Math.PI * 2.0);
                        if (compAngle < 0) compAngle += Math.PI * 2.0;
                        hatch.PatternAngle = compAngle;
                        hatch.EvaluateHatch(true);
                        res.HatchCompensatedCount++;
                    }
                    catch { }
                }
            }
        }

        private static bool HasFlipProperty(BlockReference br)
        {
            try
            {
                foreach (DynamicBlockReferenceProperty prop in br.DynamicBlockReferencePropertyCollection)
                {
                    if (prop != null && !prop.ReadOnly && prop.PropertyName != null &&
                        (prop.PropertyName.IndexOf("Flip", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         prop.PropertyName.IndexOf("翻转", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void ToggleDynamicFlipProperty(BlockReference br)
        {
            try
            {
                foreach (DynamicBlockReferenceProperty prop in br.DynamicBlockReferencePropertyCollection)
                {
                    if (prop == null || prop.ReadOnly || prop.PropertyName == null) continue;
                    if (prop.PropertyName.IndexOf("Flip", StringComparison.OrdinalIgnoreCase) < 0 &&
                        prop.PropertyName.IndexOf("翻转", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    object[] allowed = prop.GetAllowedValues();
                    if (allowed != null && allowed.Length >= 2)
                    {
                        object nextVal = Equals(prop.Value, allowed[0]) ? allowed[1] : allowed[0];
                        prop.Value = nextVal;
                        break;
                    }
                    if (prop.Value is short)
                    {
                        short v = (short)prop.Value;
                        prop.Value = (short)(v == 0 ? 1 : 0);
                        break;
                    }
                    if (prop.Value is int)
                    {
                        int v = (int)prop.Value;
                        prop.Value = (v == 0 ? 1 : 0);
                        break;
                    }
                }
            }
            catch { }
        }

        private static void FlipDbTextHorizontalAlignment(DBText txt)
        {
            if (txt == null) return;
            if (txt.HorizontalMode == TextHorizontalMode.TextLeft)
            {
                txt.HorizontalMode = TextHorizontalMode.TextRight;
            }
            else if (txt.HorizontalMode == TextHorizontalMode.TextRight)
            {
                txt.HorizontalMode = TextHorizontalMode.TextLeft;
            }
        }

        private static AttachmentPoint FlipMTextAttachment(AttachmentPoint ap)
        {
            switch (ap)
            {
                case AttachmentPoint.TopLeft: return AttachmentPoint.TopRight;
                case AttachmentPoint.TopRight: return AttachmentPoint.TopLeft;
                case AttachmentPoint.MiddleLeft: return AttachmentPoint.MiddleRight;
                case AttachmentPoint.MiddleRight: return AttachmentPoint.MiddleLeft;
                case AttachmentPoint.BottomLeft: return AttachmentPoint.BottomRight;
                case AttachmentPoint.BottomRight: return AttachmentPoint.BottomLeft;
                default: return ap;
            }
        }

        private static bool ShouldCompensateHatch(Hatch hatch, SmartMirrorOptions opts)
        {
            if (hatch == null || hatch.IsSolidFill) return false;
            if (opts.CompensateAllNonSolidHatches) return true;
            if (opts.HatchCompensationLayerKeywords == null) return false;
            string lyr = hatch.Layer ?? "";
            foreach (string kw in opts.HatchCompensationLayerKeywords)
            {
                if (!string.IsNullOrEmpty(kw) && lyr.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPointInsideBounds2d(Point3d pt, Extents3d ext)
        {
            return pt.X >= ext.MinPoint.X && pt.X <= ext.MaxPoint.X &&
                   pt.Y >= ext.MinPoint.Y && pt.Y <= ext.MaxPoint.Y;
        }
    }
}
