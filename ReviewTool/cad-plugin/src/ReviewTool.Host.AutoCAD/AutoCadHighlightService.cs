using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace ReviewTool.Host.AutoCAD;

/// <summary>
/// 基于 AutoCAD TransientManager 的零污染瞬态高亮与视口飞跃定位服务。
/// </summary>
public sealed class AutoCadHighlightService
{
    private readonly List<Drawable> _activeTransients = new();

    public void FocusAndHighlight(Document doc, IEnumerable<double[]> bboxes, string? targetLayout = null)
    {
        Clear();

        var boxList = bboxes.Where(b => b.Length == 4).ToList();
        if (boxList.Count == 0)
            return;

        if (!string.IsNullOrWhiteSpace(targetLayout))
        {
            try
            {
                var lm = LayoutManager.Current;
                if (!string.Equals(lm.CurrentLayout, targetLayout, StringComparison.OrdinalIgnoreCase))
                {
                    using var docLock = doc.LockDocument();
                    lm.CurrentLayout = targetLayout;
                }
                if (!string.Equals(targetLayout, "Model", StringComparison.OrdinalIgnoreCase))
                {
                    var cvport = Convert.ToInt32(Application.GetSystemVariable("CVPORT"));
                    if (cvport > 1)
                        doc.Editor.SwitchToPaperSpace();
                }
            }
            catch
            {
                // 布局切换失败时保留当前视口继续绘制，避免中断交互
            }
        }

        double minX = boxList.Min(b => b[0]);
        double minY = boxList.Min(b => b[1]);
        double maxX = boxList.Max(b => b[2]);
        double maxY = boxList.Max(b => b[3]);

        // 计算适当留白的视口窗口（兼顾 1:1 布局小字与模型大图）
        var spanX = Math.Max(maxX - minX, 30.0);
        var spanY = Math.Max(maxY - minY, 30.0);
        var pad = Math.Max(spanX, spanY) * 0.35;

        var cx = (minX + maxX) * 0.5;
        var cy = (minY + maxY) * 0.5;
        var ed = doc.Editor;
        using (var view = ed.GetCurrentView())
        {
            // ViewTableRecord.CenterPoint 为相对 Target 的 DCS 坐标，若图内存在非零 Target 或 UCS 偏转需消除偏移
            if (view.ViewDirection.IsParallelTo(Vector3d.ZAxis) && Math.Abs(view.ViewTwist) < 1e-4)
            {
                view.Target = Point3d.Origin;
                view.ViewDirection = Vector3d.ZAxis;
                view.CenterPoint = new Point2d(cx, cy);
            }
            else
            {
                var dcsMat = Matrix3d.Rotation(view.ViewTwist, Vector3d.ZAxis, Point3d.Origin)
                    * Matrix3d.WorldToPlane(new Plane(view.Target, view.ViewDirection));
                var dcsPt = new Point3d(cx, cy, 0.0).TransformBy(dcsMat);
                view.CenterPoint = new Point2d(dcsPt.X, dcsPt.Y);
            }
            view.Width = spanX + pad * 2;
            view.Height = spanY + pad * 2;
            ed.SetCurrentView(view);
        }

        // 绘制紧贴目标边界的红色高亮瞬态框，绝不写入图纸数据库
        var tm = TransientManager.CurrentTransientManager;
        var vpNums = new IntegerCollection();
        foreach (var b in boxList)
        {
            var boxSpan = Math.Max(b[2] - b[0], b[3] - b[1]);
            var margin = Math.Min(Math.Max(boxSpan * 0.015, 2.0), 15.0);
            var rect = new Polyline(4);
            rect.AddVertexAt(0, new Point2d(b[0] - margin, b[1] - margin), 0, 0, 0);
            rect.AddVertexAt(1, new Point2d(b[2] + margin, b[1] - margin), 0, 0, 0);
            rect.AddVertexAt(2, new Point2d(b[2] + margin, b[3] + margin), 0, 0, 0);
            rect.AddVertexAt(3, new Point2d(b[0] - margin, b[3] + margin), 0, 0, 0);
            rect.Closed = true;
            rect.ColorIndex = 1; // 红色

            tm.AddTransient(rect, TransientDrawingMode.DirectTopmost, 128, vpNums);
            _activeTransients.Add(rect);
        }
    }

    public void Clear()
    {
        if (_activeTransients.Count == 0)
            return;

        var tm = TransientManager.CurrentTransientManager;
        var vpNums = new IntegerCollection();
        foreach (var d in _activeTransients)
        {
            tm.EraseTransient(d, vpNums);
            d.Dispose();
        }
        _activeTransients.Clear();
    }
}
