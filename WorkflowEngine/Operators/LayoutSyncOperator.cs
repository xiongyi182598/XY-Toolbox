using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.Operators
{
    /// <summary>
    /// 3.4 模型 <-> 布局空间同步算子：
    /// 利用 WCS -> DCS 变换同步 Layout Viewport ViewCenter 与异形裁剪边界 (NonRectClipEntityId)，
    /// 同步布局标注/引线、运行 DIMREGEN，并批量替换图签属性块中的户型名称与图号
    /// </summary>
    public static class LayoutSyncOperator
    {
        public static LayoutSyncResult Execute(Database db, Editor ed, LayoutSyncOptions opts)
        {
            LayoutSyncResult res = new LayoutSyncResult();
            if (db == null)
            {
                res.Message = "无效的数据库实例。";
                return res;
            }
            if (opts == null) opts = new LayoutSyncOptions();

            HashSet<string> targetLayoutSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (opts.TargetLayoutNames != null)
            {
                foreach (string ln in opts.TargetLayoutNames)
                {
                    if (!string.IsNullOrEmpty(ln)) targetLayoutSet.Add(ln.Trim());
                }
            }

            Matrix3d paperMirrorMat = opts.HasPaperSpaceMirrorAxis
                ? Matrix3d.Mirroring(new Line3d(opts.PaperMirrorPt1, opts.PaperMirrorPt2))
                : Matrix3d.Identity;

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);

                    foreach (DBDictionaryEntry entry in layoutDict)
                    {
                        if (string.Equals(entry.Key, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                        if (targetLayoutSet.Count > 0 && !targetLayoutSet.Contains(entry.Key)) continue;

                        Layout layout = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                        if (layout == null) continue;

                        BlockTableRecord psBtr = tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead) as BlockTableRecord;
                        if (psBtr == null) continue;

                        foreach (ObjectId entId in psBtr)
                        {
                            Entity ent = tr.GetObject(entId, OpenMode.ForRead, false) as Entity;
                            if (ent == null || ent.IsErased) continue;

                            // 1. 同步视口中心、比例及异形裁剪边界
                            Viewport vp = ent as Viewport;
                            if (vp != null && vp.Number > 1)
                            {
                                SyncViewportGeometry(tr, vp, paperMirrorMat, opts, res);
                                continue;
                            }

                            // 2. 批量替换图签属性块中的户型名称与图号
                            BlockReference br = ent as BlockReference;
                            if (br != null && opts.TitleBlockTagReplacements != null && opts.TitleBlockTagReplacements.Count > 0 &&
                                br.AttributeCollection != null && br.AttributeCollection.Count > 0)
                            {
                                foreach (ObjectId attId in br.AttributeCollection)
                                {
                                    AttributeReference att = tr.GetObject(attId, OpenMode.ForRead, false) as AttributeReference;
                                    if (att == null || att.IsErased || string.IsNullOrEmpty(att.Tag)) continue;
                                    string newVal;
                                    if (opts.TitleBlockTagReplacements.TryGetValue(att.Tag, out newVal))
                                    {
                                        att.UpgradeOpen();
                                        att.TextString = newVal ?? "";
                                        att.RecordGraphicsModified(true);
                                        res.UpdatedTitleAttrCount++;
                                    }
                                }
                                continue;
                            }

                            // 3. 同步镜像布局空间的尺寸标注与引线
                            if (opts.SyncPaperDimensionsAndLeaders && opts.HasPaperSpaceMirrorAxis &&
                                (ent is Dimension || ent is MLeader))
                            {
                                ent.UpgradeOpen();
                                ent.TransformBy(paperMirrorMat);
                                res.SyncedPaperAnnotationCount++;
                            }
                        }
                    }

                    tr.Commit();
                }

                // 仅在存在活跃前台 Editor 时执行 DIMREGEN（Side-Database 后台批处理自动跳过）
                if (opts.RunDimRegen && ed != null)
                {
                    try
                    {
                        ed.Command("_.DIMREGEN");
                        res.DimRegenExecuted = true;
                    }
                    catch { }
                }
            }

            res.Success = true;
            res.Message = string.Format("布局同步完成：更新视口 {0} 处、裁剪边界 {1} 处、图签属性 {2} 项。",
                res.UpdatedViewportCount, res.UpdatedClipBoundaryCount, res.UpdatedTitleAttrCount);
            return res;
        }

        private static void SyncViewportGeometry(
            Transaction tr,
            Viewport vp,
            Matrix3d paperMirrorMat,
            LayoutSyncOptions opts,
            LayoutSyncResult res)
        {
            bool wasLocked = vp.Locked;
            try
            {
                if (wasLocked)
                {
                    vp.UpgradeOpen();
                    vp.Locked = false;
                }

                if (opts.UpdateViewportViewCenter)
                {
                    Point3d wcsCenter;
                    if (opts.HasModelBounds)
                    {
                        wcsCenter = new Point3d(
                            (opts.NewModelBounds.MinPoint.X + opts.NewModelBounds.MaxPoint.X) * 0.5,
                            (opts.NewModelBounds.MinPoint.Y + opts.NewModelBounds.MaxPoint.Y) * 0.5,
                            0);
                    }
                    else if (opts.HasModelTransform)
                    {
                        Point3d oldWcs = DcsToWcs(vp, vp.ViewCenter);
                        wcsCenter = oldWcs.TransformBy(opts.ModelTransform);
                    }
                    else
                    {
                        wcsCenter = DcsToWcs(vp, vp.ViewCenter);
                    }

                    vp.UpgradeOpen();
                    vp.ViewCenter = WcsToDcs(vp, wcsCenter);

                    if (opts.FitViewportScaleToBounds && opts.HasModelBounds)
                    {
                        double bh = opts.NewModelBounds.MaxPoint.Y - opts.NewModelBounds.MinPoint.Y;
                        double bw = opts.NewModelBounds.MaxPoint.X - opts.NewModelBounds.MinPoint.X;
                        if (bh > 1e-3 && bw > 1e-3 && vp.Width > 1e-3 && vp.Height > 1e-3)
                        {
                            double aspectVp = vp.Width / vp.Height;
                            double needH = Math.Max(bh, bw / aspectVp) * 1.1;
                            vp.ViewHeight = needH;
                        }
                    }

                    res.UpdatedViewportCount++;
                }

                if (opts.SyncNonRectClipBoundary && opts.HasPaperSpaceMirrorAxis &&
                    vp.NonRectClipOn && !vp.NonRectClipEntityId.IsNull)
                {
                    Entity clipEnt = tr.GetObject(vp.NonRectClipEntityId, OpenMode.ForRead, false) as Entity;
                    if (clipEnt != null && !clipEnt.IsErased)
                    {
                        clipEnt.UpgradeOpen();
                        clipEnt.TransformBy(paperMirrorMat);
                        res.UpdatedClipBoundaryCount++;
                    }
                }
            }
            finally
            {
                if (wasLocked)
                {
                    try
                    {
                        vp.UpgradeOpen();
                        vp.Locked = true;
                    }
                    catch { }
                }
            }
        }

        private static Point3d DcsToWcs(Viewport vp, Point2d dcsPt)
        {
            if (vp.ViewDirection.IsEqualTo(Vector3d.ZAxis, new Tolerance(1e-6, 1e-6)) &&
                Math.Abs(vp.TwistAngle) < 1e-6)
            {
                return new Point3d(vp.ViewTarget.X + dcsPt.X, vp.ViewTarget.Y + dcsPt.Y, vp.ViewTarget.Z);
            }

            Matrix3d dcsToWcs =
                Matrix3d.Displacement(vp.ViewTarget - Point3d.Origin) *
                Matrix3d.PlaneToWorld(vp.ViewDirection) *
                Matrix3d.Rotation(-vp.TwistAngle, Vector3d.ZAxis, Point3d.Origin);
            return new Point3d(dcsPt.X, dcsPt.Y, 0).TransformBy(dcsToWcs);
        }

        private static Point2d WcsToDcs(Viewport vp, Point3d wcsPt)
        {
            if (vp.ViewDirection.IsEqualTo(Vector3d.ZAxis, new Tolerance(1e-6, 1e-6)) &&
                Math.Abs(vp.TwistAngle) < 1e-6)
            {
                return new Point2d(wcsPt.X - vp.ViewTarget.X, wcsPt.Y - vp.ViewTarget.Y);
            }

            Matrix3d dcsToWcs =
                Matrix3d.Displacement(vp.ViewTarget - Point3d.Origin) *
                Matrix3d.PlaneToWorld(vp.ViewDirection) *
                Matrix3d.Rotation(-vp.TwistAngle, Vector3d.ZAxis, Point3d.Origin);
            Point3d p = wcsPt.TransformBy(dcsToWcs.Inverse());
            return new Point2d(p.X, p.Y);
        }
    }
}
