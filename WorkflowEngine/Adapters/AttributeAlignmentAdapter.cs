using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AttributeWorkbench.Services;

namespace XY_Deepening_Toolbox.WorkflowEngine.Adapters
{
    /// <summary>
    /// 属性与文字几何对齐适配器（桥接现有 AttributeModifyService，并提供镜像真实视觉中心校准）
    /// </summary>
    public static class AttributeAlignmentAdapter
    {
        public static Point3d GetTextAnchor(DBText txt)
        {
            return AttributeModifyService.GetTextAnchor(txt);
        }

        public static void SetTextLocation(DBText txt, Point3d anchorPt)
        {
            AttributeModifyService.SetTextLocation(txt, anchorPt);
        }

        public static void SafeAdjustAlignment(DBText txt, Database db)
        {
            AttributeModifyService.SafeAdjustAlignment(txt, db);
        }

        /// <summary>
        /// 获取文字在 WCS 下的基准锚点及（真实包围盒中心 - 锚点）精确偏移向量
        /// </summary>
        public static void GetVisualCenterOffset(DBText txt, out Point3d anchor, out Vector3d anchorToCenter)
        {
            anchor = AttributeModifyService.GetTextAnchor(txt);
            anchorToCenter = new Vector3d(0, 0, 0);
            if (txt == null) return;

            try
            {
                if (!txt.IsErased && !string.IsNullOrEmpty(txt.TextString))
                {
                    Extents3d ext = txt.GeometricExtents;
                    double dx = ext.MaxPoint.X - ext.MinPoint.X;
                    double dy = ext.MaxPoint.Y - ext.MinPoint.Y;
                    if (dx >= 0 && dy >= 0 && (dx > 1e-4 || dy > 1e-4))
                    {
                        Point3d c = new Point3d(
                            (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                            (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                            anchor.Z);
                        anchorToCenter = c - anchor;
                        return;
                    }
                }
            }
            catch { }

            double h = txt.Height > 0.001 ? txt.Height : 200.0;
            double wf = txt.WidthFactor > 0.01 ? txt.WidthFactor : 0.7;
            string s = txt.TextString ?? "";
            double len = Math.Max(s.Length * h * wf * 0.65, h * 0.5);
            double rot = txt.Rotation;
            Vector3d dir = new Vector3d(Math.Cos(rot), Math.Sin(rot), 0);
            Vector3d up = new Vector3d(-Math.Sin(rot), Math.Cos(rot), 0);
            anchorToCenter = (len * 0.5) * dir + (h * 0.5) * up;
        }

        /// <summary>
        /// 规范化文字角度至人眼易读象限 (-90° ~ +90°]，防止镜像或倒立反字
        /// </summary>
        public static double NormalizeReadableAngle(double rot)
        {
            while (rot < 0) rot += Math.PI * 2.0;
            while (rot >= Math.PI * 2.0) rot -= Math.PI * 2.0;
            if (rot > Math.PI * 0.5 + 0.001 && rot <= Math.PI * 1.5 + 0.001)
            {
                rot -= Math.PI;
                if (rot < 0) rot += Math.PI * 2.0;
            }
            return rot;
        }
    }
}
