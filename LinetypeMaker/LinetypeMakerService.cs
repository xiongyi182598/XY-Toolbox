using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WinColor = System.Drawing.Color;
using WinFont = System.Drawing.Font;

[assembly: ExtensionApplication(typeof(XY_LinetypeMaker.LinetypeMakerApp))]
[assembly: CommandClass(typeof(XY_LinetypeMaker.LinetypeMakerCommands))]

namespace XY_LinetypeMaker
{
    // =========================================================================
    // 1. 插件入口：自动挂载侧边栏按钮 + 自动同步预设线型到每张图纸
    // =========================================================================
    public class LinetypeMakerApp : IExtensionApplication
    {
        private static Timer _hookTimer;

        public void Initialize()
        {
            try
            {
                TryHookSidebar();
                _hookTimer = new Timer();
                _hookTimer.Interval = 1800;
                _hookTimer.Tick += delegate { TryHookSidebar(); };
                _hookTimer.Start();

                DocumentCollection dm = AcadApp.DocumentManager;
                if (dm != null)
                {
                    dm.DocumentCreated += OnDocumentCreated;
                    dm.DocumentActivated += OnDocumentActivated;
                    if (dm.MdiActiveDocument != null)
                    {
                        SyncPresetsToDocumentSafe(dm.MdiActiveDocument);
                    }
                }
            }
            catch { }
        }

        public void Terminate()
        {
            try
            {
                if (_hookTimer != null)
                {
                    _hookTimer.Stop();
                    _hookTimer.Dispose();
                    _hookTimer = null;
                }
                DocumentCollection dm = AcadApp.DocumentManager;
                if (dm != null)
                {
                    dm.DocumentCreated -= OnDocumentCreated;
                    dm.DocumentActivated -= OnDocumentActivated;
                }
            }
            catch { }
        }

        private static void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            if (e != null && e.Document != null)
            {
                SyncPresetsToDocumentSafe(e.Document);
            }
        }

        private static void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            if (e != null && e.Document != null)
            {
                SyncPresetsToDocumentSafe(e.Document);
            }
        }

        private static void SyncPresetsToDocumentSafe(Document doc)
        {
            try
            {
                LinetypeDeploymentService.EnsureAutoPresetsLoaded(doc, false);
            }
            catch { }
        }

        /// <summary>
        /// 通过反射将“制作线型<xlt>”注入 XY工具箱 面板的“辅助工具”分组中
        /// </summary>
        public static void TryHookSidebar()
        {
            try
            {
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                Type commandsType = null;
                foreach (Assembly asm in loaded)
                {
                    Type t = asm.GetType("XY_Deepening_Toolbox.Commands", false);
                    if (t != null)
                    {
                        commandsType = t;
                        break;
                    }
                }
                if (commandsType == null) return;

                FieldInfo ctrlField = commandsType.GetField("_control", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (ctrlField == null) return;

                Control ctrl = ctrlField.GetValue(null) as Control;
                if (ctrl == null || ctrl.IsDisposed) return;

                Action injectAction = delegate
                {
                    try
                    {
                        if (ctrl.IsDisposed) return;

                        Type ctrlType = ctrl.GetType();
                        FieldInfo fSections = ctrlType.GetField("_sections", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        MethodInfo mCreate = ctrlType.GetMethod("CreateCategorySection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        MethodInfo mAdd = ctrlType.GetMethod("AddItemRowToSection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        MethodInfo mReg = ctrlType.GetMethod("RegisterSection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        MethodInfo mRelayout = ctrlType.GetMethod("RelayoutSections", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        MethodInfo mSend = ctrlType.GetMethod("SendCadCommand", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        MethodInfo mUpdateStyle = ctrlType.GetMethod("UpdateSectionHeaderStyle", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

                        if (mAdd == null || mRelayout == null) return;

                        object targetSec = null;
                        bool alreadyExists = false;
                        if (fSections != null)
                        {
                            IList secList = fSections.GetValue(ctrl) as IList;
                            if (secList != null)
                            {
                                foreach (object secObj in secList)
                                {
                                    if (secObj == null) continue;
                                    string secTitle = GetStringMember(secObj, "Title");
                                    Panel pnlC = GetMemberValue(secObj, "ContentPanel") as Panel;
                                    if (pnlC != null)
                                    {
                                        foreach (Control row in pnlC.Controls)
                                        {
                                            if ((row.Tag as string) == "XY_XLT_ROW")
                                            {
                                                alreadyExists = true;
                                                break;
                                            }
                                        }
                                    }
                                    if (alreadyExists) break;
                                    if (secTitle == "辅助工具")
                                    {
                                        targetSec = secObj;
                                    }
                                }
                            }
                        }

                        if (alreadyExists) return;

                        Action actXlt = delegate
                        {
                            if (mSend != null) mSend.Invoke(ctrl, new object[] { "XLT " });
                            else
                            {
                                Document d = AcadApp.DocumentManager.MdiActiveDocument;
                                if (d != null) d.SendStringToExecute("XLT ", true, false, false);
                            }
                        };

                        string desc = "制作线型 (XLT / MAKELT)\n拾取任意波浪/弧线/折线图形或文字一键制作复杂线型，支持实时预览、自动编译SHX并加入新建图纸预设";

                        if (targetSec != null)
                        {
                            // 插入到现有的“辅助工具”分组
                            mAdd.Invoke(ctrl, new object[] { targetSec, "〰️", "制作线型", "XLT", desc, actXlt });

                            int newH = GetIntMember(targetSec, "ContentHeight");
                            Panel pnlC = GetMemberValue(targetSec, "ContentPanel") as Panel;
                            if (pnlC != null)
                            {
                                if (pnlC.Controls.Count > 0)
                                {
                                    pnlC.Controls[pnlC.Controls.Count - 1].Tag = "XY_XLT_ROW";
                                }
                                if (newH > 0) pnlC.Height = newH;
                                pnlC.Visible = true;
                            }
                            SetMemberValue(targetSec, "IsExpanded", true);
                            if (mUpdateStyle != null)
                            {
                                mUpdateStyle.Invoke(ctrl, new object[] { targetSec });
                            }
                            mRelayout.Invoke(ctrl, null);
                        }
                        else if (mCreate != null && mReg != null)
                        {
                            // 兜底：若未找到“辅助工具”，则创建“线型工具”分组
                            object secLt = mCreate.Invoke(ctrl, new object[] { "线型工具", 1, true });
                            if (secLt != null)
                            {
                                mAdd.Invoke(ctrl, new object[] { secLt, "〰️", "制作线型", "XLT", desc, actXlt });
                                Panel pnlC = GetMemberValue(secLt, "ContentPanel") as Panel;
                                if (pnlC != null && pnlC.Controls.Count > 0)
                                {
                                    pnlC.Controls[pnlC.Controls.Count - 1].Tag = "XY_XLT_ROW";
                                }
                                mReg.Invoke(ctrl, new object[] { secLt });
                                mRelayout.Invoke(ctrl, null);
                            }
                        }
                    }
                    catch { }
                };

                if (ctrl.InvokeRequired) ctrl.BeginInvoke(injectAction);
                else injectAction();
            }
            catch { }
        }

        private static object GetMemberValue(object obj, string name)
        {
            Type t = obj.GetType();
            PropertyInfo p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (p != null) return p.GetValue(obj, null);
            FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f != null) return f.GetValue(obj);
            return null;
        }

        private static void SetMemberValue(object obj, string name, object val)
        {
            Type t = obj.GetType();
            PropertyInfo p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (p != null && p.CanWrite) { p.SetValue(obj, val, null); return; }
            FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f != null) f.SetValue(obj, val);
        }

        private static string GetStringMember(object obj, string name)
        {
            object v = GetMemberValue(obj, name);
            return v != null ? v.ToString() : "";
        }

        private static int GetIntMember(object obj, string name)
        {
            object v = GetMemberValue(obj, name);
            if (v is int) return (int)v;
            return 0;
        }
    }

    // =========================================================================
    // 2. CAD 命令入口
    // =========================================================================
    public class LinetypeMakerCommands
    {
        [CommandMethod("XLT")]
        public void CmdOpenLinetypeMaker()
        {
            ShowLinetypeMaker();
        }

        [CommandMethod("XYLT")]
        public void CmdOpenLinetypeMakerAlias1()
        {
            ShowLinetypeMaker();
        }

        [CommandMethod("MAKELT")]
        public void CmdOpenLinetypeMakerAlias2()
        {
            ShowLinetypeMaker();
        }

        [CommandMethod("ZXLX")]
        public void CmdOpenLinetypeMakerAlias3()
        {
            ShowLinetypeMaker();
        }

        [CommandMethod("XY_LT_SYNC")]
        public void CmdSyncPresetLinetypes()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            int loaded = LinetypeDeploymentService.EnsureAutoPresetsLoaded(doc, true);
            doc.Editor.WriteMessage("\n[XY线型工坊] 已同步预设线型到当前图纸（本次新加载 {0} 项）。\n", loaded);
        }

        public static void ShowLinetypeMaker()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            LinetypeMakerApp.TryHookSidebar();
            using (LinetypeMakerForm dlg = new LinetypeMakerForm(doc))
            {
                AcadApp.ShowModalDialog(dlg);
            }
        }
    }

    // =========================================================================
    // 3. 几何与线型数据模型
    // =========================================================================
    public class StrokeSegment
    {
        public double X0 { get; set; }
        public double Y0 { get; set; }
        public double X1 { get; set; }
        public double Y1 { get; set; }
        /// <summary>
        /// AutoCAD 凸度 tan(theta/4): 0=直线, -1=向上半圆(CW), +1=向下半圆(CCW)
        /// </summary>
        public double Bulge { get; set; }

        public StrokeSegment() { }

        public StrokeSegment(double x0, double y0, double x1, double y1, double bulge)
        {
            X0 = x0;
            Y0 = y0;
            X1 = x1;
            Y1 = y1;
            Bulge = bulge;
        }

        public StrokeSegment Clone()
        {
            return new StrokeSegment(X0, Y0, X1, Y1, Bulge);
        }
    }

    public class PatternGeometry
    {
        public List<StrokeSegment> Segments { get; set; }
        public double BaseSpanX { get; set; }
        public double MinX { get; set; }
        public double MaxX { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public string SourceLabel { get; set; }

        public PatternGeometry()
        {
            Segments = new List<StrokeSegment>();
            BaseSpanX = 6.0;
        }

        public PatternGeometry Clone()
        {
            PatternGeometry copy = new PatternGeometry();
            copy.BaseSpanX = BaseSpanX;
            copy.MinX = MinX;
            copy.MaxX = MaxX;
            copy.MinY = MinY;
            copy.MaxY = MaxY;
            copy.SourceLabel = SourceLabel;
            foreach (StrokeSegment seg in Segments)
            {
                copy.Segments.Add(seg.Clone());
            }
            return copy;
        }

        public void RecalcBounds()
        {
            if (Segments.Count == 0)
            {
                MinX = 0; MaxX = BaseSpanX; MinY = 0; MaxY = 0;
                return;
            }
            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (StrokeSegment s in Segments)
            {
                UpdatePointBounds(s.X0, s.Y0, ref minX, ref maxX, ref minY, ref maxY);
                UpdatePointBounds(s.X1, s.Y1, ref minX, ref maxX, ref minY, ref maxY);
                if (Math.Abs(s.Bulge) > 1e-4)
                {
                    // 采样圆弧中点纳入纵向包络估计
                    Point2d mid = LinetypeGeometryHelper.EvaluateBulgePoint(s.X0, s.Y0, s.X1, s.Y1, s.Bulge, 0.5);
                    UpdatePointBounds(mid.X, mid.Y, ref minX, ref maxX, ref minY, ref maxY);
                    Point2d q1 = LinetypeGeometryHelper.EvaluateBulgePoint(s.X0, s.Y0, s.X1, s.Y1, s.Bulge, 0.25);
                    UpdatePointBounds(q1.X, q1.Y, ref minX, ref maxX, ref minY, ref maxY);
                    Point2d q3 = LinetypeGeometryHelper.EvaluateBulgePoint(s.X0, s.Y0, s.X1, s.Y1, s.Bulge, 0.75);
                    UpdatePointBounds(q3.X, q3.Y, ref minX, ref maxX, ref minY, ref maxY);
                }
            }
            MinX = minX;
            MaxX = maxX;
            MinY = minY;
            MaxY = maxY;
        }

        private static void UpdatePointBounds(double x, double y, ref double minX, ref double maxX, ref double minY, ref double maxY)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
    }

    public class CustomLinetypePreset
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Mode { get; set; } // "Shape" or "Text"
        public string LinDefinition { get; set; }
        public string ShxFileName { get; set; }
        public string ShapeName { get; set; }
        public int ShapeNumber { get; set; }
        public string ShpSource { get; set; }
        public bool AutoLoadOnOpen { get; set; }
        public string CreatedAt { get; set; }
    }

    // =========================================================================
    // 4. 几何工具、CAD 拾取提取与内置模板
    // =========================================================================
    public static class LinetypeGeometryHelper
    {
        public static Point2d EvaluateBulgePoint(double x0, double y0, double x1, double y1, double bulge, double t)
        {
            if (Math.Abs(bulge) < 1e-6)
            {
                return new Point2d(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
            }
            double dx = x1 - x0;
            double dy = y1 - y0;
            double c = Math.Sqrt(dx * dx + dy * dy);
            if (c < 1e-9) return new Point2d(x0, y0);

            double theta = 4.0 * Math.Atan(bulge);
            double r = c / (2.0 * Math.Sin(Math.Abs(theta) * 0.5));
            double midX = (x0 + x1) * 0.5;
            double midY = (y0 + y1) * 0.5;

            // 单位法向（左旋90度）
            double nx = -dy / c;
            double ny = dx / c;
            // 当 bulge < 0 (CW) 圆弧在右侧(nx, ny 正方向), 圆心在 -n 方向
            double dCenter = r * Math.Cos(theta * 0.5);
            double sign = bulge > 0 ? 1.0 : -1.0;
            double cx = midX + nx * dCenter * sign;
            double cy = midY + ny * dCenter * sign;

            double a0 = Math.Atan2(y0 - cy, x0 - cx);
            double ang = a0 + theta * t;
            return new Point2d(cx + r * Math.Cos(ang), cy + r * Math.Sin(ang));
        }

        /// <summary>
        /// 使用严格圆弧几何公式 -2*s/c，根据 (起点, 弧中点, 终点) 反算准确 bulge
        /// </summary>
        public static double ComputeBulgeFrom3Points(Point2d a, Point2d mid, Point2d b)
        {
            double vx = b.X - a.X;
            double vy = b.Y - a.Y;
            double c = Math.Sqrt(vx * vx + vy * vy);
            if (c < 1e-8) return 0.0;

            double nx = -vy / c;
            double ny = vx / c;
            double s = (mid.X - a.X) * nx + (mid.Y - a.Y) * ny;
            double bulge = -2.0 * s / c;
            if (Math.Abs(bulge) < 1e-4) return 0.0;
            return bulge;
        }

        public static List<StrokeSegment> SplitLargeArcIfNeeded(Point2d a, Point2d b, double bulge)
        {
            List<StrokeSegment> res = new List<StrokeSegment>();
            if (Math.Abs(bulge) <= 0.9999)
            {
                res.Add(new StrokeSegment(a.X, a.Y, b.X, b.Y, bulge));
                return res;
            }
            // 将超过180度的圆弧从中点拆分，确保每段凸度在 [-1, 1] 内
            Point2d mid = EvaluateBulgePoint(a.X, a.Y, b.X, b.Y, bulge, 0.5);
            Point2d q1 = EvaluateBulgePoint(a.X, a.Y, b.X, b.Y, bulge, 0.25);
            Point2d q3 = EvaluateBulgePoint(a.X, a.Y, b.X, b.Y, bulge, 0.75);
            double b1 = ComputeBulgeFrom3Points(a, q1, mid);
            double b2 = ComputeBulgeFrom3Points(mid, q3, b);
            res.Add(new StrokeSegment(a.X, a.Y, mid.X, mid.Y, b1));
            res.Add(new StrokeSegment(mid.X, mid.Y, b.X, b.Y, b2));
            return res;
        }

        /// <summary>
        /// 获取内置图案模板（包括对称波浪、平缓波浪、一大一小反弧波浪、锯齿、保温绵、双折断）
        /// </summary>
        public static PatternGeometry CreateBuiltInTemplate(string templateKey)
        {
            PatternGeometry g = new PatternGeometry();
            switch (templateKey)
            {
                case "WAVE_SYM":
                    g.SourceLabel = "内置模板: 对称波浪线";
                    g.BaseSpanX = 4.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 2, 0, -1.0));
                    g.Segments.Add(new StrokeSegment(2, 0, 4, 0, 1.0));
                    break;
                case "WAVE_FLAT":
                    g.SourceLabel = "内置模板: 平缓波浪线";
                    g.BaseSpanX = 4.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 2, 0, -0.5));
                    g.Segments.Add(new StrokeSegment(2, 0, 4, 0, 0.5));
                    break;
                case "WAVE_ASYM":
                    g.SourceLabel = "内置模板: 大小反弧波浪 (一大一小)";
                    g.BaseSpanX = 6.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 4, 0, -1.0));
                    g.Segments.Add(new StrokeSegment(4, 0, 6, 0, 1.0));
                    break;
                case "ZIGZAG_SYM":
                    g.SourceLabel = "内置模板: 连续锯齿";
                    g.BaseSpanX = 4.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 1, 1, 0));
                    g.Segments.Add(new StrokeSegment(1, 1, 3, -1, 0));
                    g.Segments.Add(new StrokeSegment(3, -1, 4, 0, 0));
                    break;
                case "BATTING":
                    g.SourceLabel = "内置模板: 保温棉绵线";
                    g.BaseSpanX = 4.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 0.6, 1.5, 0));
                    g.Segments.Add(new StrokeSegment(0.6, 1.5, 1.4, 1.5, -1.0));
                    g.Segments.Add(new StrokeSegment(1.4, 1.5, 2.6, -1.5, 0));
                    g.Segments.Add(new StrokeSegment(2.6, -1.5, 3.4, -1.5, 1.0));
                    g.Segments.Add(new StrokeSegment(3.4, -1.5, 4.0, 0, 0));
                    break;
                case "BREAK_MARK":
                    g.SourceLabel = "内置模板: 折断符号";
                    g.BaseSpanX = 4.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 1.2, 0, 0));
                    g.Segments.Add(new StrokeSegment(1.2, 0, 1.6, 1.6, 0));
                    g.Segments.Add(new StrokeSegment(1.6, 1.6, 2.4, -1.6, 0));
                    g.Segments.Add(new StrokeSegment(2.4, -1.6, 2.8, 0, 0));
                    g.Segments.Add(new StrokeSegment(2.8, 0, 4.0, 0, 0));
                    break;
                default:
                    g.SourceLabel = "内置模板: 大小反弧波浪";
                    g.BaseSpanX = 6.0;
                    g.Segments.Add(new StrokeSegment(0, 0, 4, 0, -1.0));
                    g.Segments.Add(new StrokeSegment(4, 0, 6, 0, 1.0));
                    break;
            }
            g.RecalcBounds();
            return g;
        }
    }

    public static class CadPatternExtractor
    {
        private class RawCurveSeg
        {
            public Point3d A;
            public Point3d Mid;
            public Point3d B;
            public bool IsArc;
        }

        public static PatternGeometry PickFromDrawing(Document doc, Form ownerForm, bool snapBaselineEnds, out string errorMsg)
        {
            errorMsg = "";
            Editor ed = doc.Editor;

            using (ed.StartUserInteraction(ownerForm))
            {
                PromptSelectionOptions selOpts = new PromptSelectionOptions();
                selOpts.MessageForAdding = "\n选择要制作线型的图形 (支持直线/圆弧/多段线/圆/椭圆/样条/图块): ";
                PromptSelectionResult selRes = ed.GetSelection(selOpts);
                if (selRes.Status != PromptStatus.OK || selRes.Value == null || selRes.Value.Count == 0)
                {
                    errorMsg = "已取消拾取图形。";
                    return null;
                }

                List<RawCurveSeg> rawSegs = new List<RawCurveSeg>();
                List<Point3d> openEndpoints = new List<Point3d>();

                using (Transaction tr = doc.TransactionManager.StartTransaction())
                {
                    foreach (SelectedObject so in selRes.Value)
                    {
                        if (so == null || so.ObjectId.IsNull) continue;
                        Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                        if (ent != null)
                        {
                            CollectEntitySegments(ent, rawSegs, openEndpoints, 0);
                        }
                    }
                    tr.Commit();
                }

                if (rawSegs.Count == 0)
                {
                    errorMsg = "未从所选对象中提取到有效的线/弧图元。";
                    return null;
                }

                // 计算默认起终点（用于回车自动识别）
                Point3d autoStart, autoEnd;
                ComputeDefaultSpanPoints(rawSegs, openEndpoints, out autoStart, out autoEnd);

                Point3d pStart = autoStart;
                Point3d pEnd = autoEnd;

                PromptPointOptions ppo1 = new PromptPointOptions("\n指定图案左基准起点 [直接回车=自动识别首尾端点]: ");
                ppo1.AllowNone = true;
                PromptPointResult ppr1 = ed.GetPoint(ppo1);
                if (ppr1.Status == PromptStatus.Cancel)
                {
                    errorMsg = "已取消指定基准点。";
                    return null;
                }
                if (ppr1.Status == PromptStatus.OK)
                {
                    pStart = ppr1.Value;
                    PromptPointOptions ppo2 = new PromptPointOptions("\n指定图案右基准终点 (决定单周期宽度与水平轴向): ");
                    ppo2.AllowNone = false;
                    ppo2.UseBasePoint = true;
                    ppo2.BasePoint = pStart;
                    ppo2.UseDashedLine = true;
                    PromptPointResult ppr2 = ed.GetPoint(ppo2);
                    if (ppr2.Status != PromptStatus.OK)
                    {
                        errorMsg = "已取消指定终点。";
                        return null;
                    }
                    pEnd = ppr2.Value;
                }

                double spanLen = Math.Sqrt(Math.Pow(pEnd.X - pStart.X, 2) + Math.Pow(pEnd.Y - pStart.Y, 2));
                if (spanLen < 1e-6)
                {
                    errorMsg = "基准起点与终点重合，无法确定线型方向与周期宽度。";
                    return null;
                }

                double ux = (pEnd.X - pStart.X) / spanLen;
                double uy = (pEnd.Y - pStart.Y) / spanLen;
                double vx = -uy;
                double vy = ux;

                PatternGeometry geom = new PatternGeometry();
                geom.BaseSpanX = spanLen;
                geom.SourceLabel = string.Format("图面拾取 ({0} 个图元段, 原始跨度 {1:F2})", rawSegs.Count, spanLen);

                foreach (RawCurveSeg r in rawSegs)
                {
                    Point2d a = Project2D(r.A, pStart, ux, uy, vx, vy);
                    Point2d b = Project2D(r.B, pStart, ux, uy, vx, vy);
                    if (!r.IsArc)
                    {
                        if (a.GetDistanceTo(b) > 1e-6)
                        {
                            geom.Segments.Add(new StrokeSegment(a.X, a.Y, b.X, b.Y, 0.0));
                        }
                    }
                    else
                    {
                        Point2d m = Project2D(r.Mid, pStart, ux, uy, vx, vy);
                        double bulge = LinetypeGeometryHelper.ComputeBulgeFrom3Points(a, m, b);
                        if (Math.Abs(bulge) > 1.0)
                        {
                            // 若单弧超过180度则由中点拆两段
                            Point2d q1 = LinetypeGeometryHelper.EvaluateBulgePoint(a.X, a.Y, b.X, b.Y, bulge, 0.25);
                            Point2d q3 = LinetypeGeometryHelper.EvaluateBulgePoint(a.X, a.Y, b.X, b.Y, bulge, 0.75);
                            double b1 = LinetypeGeometryHelper.ComputeBulgeFrom3Points(a, q1, m);
                            double b2 = LinetypeGeometryHelper.ComputeBulgeFrom3Points(m, q3, b);
                            geom.Segments.Add(new StrokeSegment(a.X, a.Y, m.X, m.Y, b1));
                            geom.Segments.Add(new StrokeSegment(m.X, m.Y, b.X, b.Y, b2));
                        }
                        else
                        {
                            geom.Segments.Add(new StrokeSegment(a.X, a.Y, b.X, b.Y, bulge));
                        }
                    }
                }

                if (snapBaselineEnds)
                {
                    SnapEndpointsToBaseline(geom);
                }

                geom.RecalcBounds();
                return geom;
            }
        }

        private static void SnapEndpointsToBaseline(PatternGeometry geom)
        {
            if (geom.Segments.Count == 0) return;
            double tol = Math.Max(0.02 * geom.BaseSpanX, 1e-4);
            foreach (StrokeSegment s in geom.Segments)
            {
                if (Math.Abs(s.X0) <= tol && Math.Abs(s.Y0) <= tol) { s.X0 = 0; s.Y0 = 0; }
                if (Math.Abs(s.X1) <= tol && Math.Abs(s.Y1) <= tol) { s.X1 = 0; s.Y1 = 0; }
                if (Math.Abs(s.X0 - geom.BaseSpanX) <= tol && Math.Abs(s.Y0) <= tol) { s.X0 = geom.BaseSpanX; s.Y0 = 0; }
                if (Math.Abs(s.X1 - geom.BaseSpanX) <= tol && Math.Abs(s.Y1) <= tol) { s.X1 = geom.BaseSpanX; s.Y1 = 0; }
            }
        }

        private static Point2d Project2D(Point3d p, Point3d origin, double ux, double uy, double vx, double vy)
        {
            double dx = p.X - origin.X;
            double dy = p.Y - origin.Y;
            return new Point2d(dx * ux + dy * uy, dx * vx + dy * vy);
        }

        private static void ComputeDefaultSpanPoints(List<RawCurveSeg> segs, List<Point3d> openEndpoints, out Point3d pStart, out Point3d pEnd)
        {
            if (openEndpoints.Count >= 2)
            {
                Point3d minPt = openEndpoints[0];
                Point3d maxPt = openEndpoints[0];
                foreach (Point3d pt in openEndpoints)
                {
                    if (pt.X < minPt.X - 1e-6 || (Math.Abs(pt.X - minPt.X) <= 1e-6 && pt.Y < minPt.Y)) minPt = pt;
                    if (pt.X > maxPt.X + 1e-6 || (Math.Abs(pt.X - maxPt.X) <= 1e-6 && pt.Y > maxPt.Y)) maxPt = pt;
                }
                if (Math.Abs(maxPt.X - minPt.X) > 1e-4)
                {
                    pStart = minPt;
                    pEnd = maxPt;
                    return;
                }
            }

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (RawCurveSeg r in segs)
            {
                UpdateBounds3D(r.A, ref minX, ref maxX, ref minY, ref maxY);
                UpdateBounds3D(r.Mid, ref minX, ref maxX, ref minY, ref maxY);
                UpdateBounds3D(r.B, ref minX, ref maxX, ref minY, ref maxY);
            }
            double midY = (minY + maxY) * 0.5;
            pStart = new Point3d(minX, midY, 0);
            pEnd = new Point3d(maxX, midY, 0);
        }

        private static void UpdateBounds3D(Point3d p, ref double minX, ref double maxX, ref double minY, ref double maxY)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }

        private static void CollectEntitySegments(Entity ent, List<RawCurveSeg> segs, List<Point3d> openEnds, int depth)
        {
            if (ent == null || depth > 8) return;

            Line line = ent as Line;
            if (line != null)
            {
                segs.Add(new RawCurveSeg { A = line.StartPoint, Mid = line.StartPoint, B = line.EndPoint, IsArc = false });
                openEnds.Add(line.StartPoint);
                openEnds.Add(line.EndPoint);
                return;
            }

            Arc arc = ent as Arc;
            if (arc != null)
            {
                double midParam = (arc.StartParam + arc.EndParam) * 0.5;
                Point3d p0 = arc.StartPoint;
                Point3d pMid = arc.GetPointAtParameter(midParam);
                Point3d p1 = arc.EndPoint;
                double sweep = arc.EndAngle - arc.StartAngle;
                if (sweep < 0) sweep += Math.PI * 2.0;

                if (sweep > Math.PI + 1e-4)
                {
                    // 超过180度的圆弧拆成两段
                    double q1Param = arc.StartParam + (arc.EndParam - arc.StartParam) * 0.25;
                    double q3Param = arc.StartParam + (arc.EndParam - arc.StartParam) * 0.75;
                    segs.Add(new RawCurveSeg { A = p0, Mid = arc.GetPointAtParameter(q1Param), B = pMid, IsArc = true });
                    segs.Add(new RawCurveSeg { A = pMid, Mid = arc.GetPointAtParameter(q3Param), B = p1, IsArc = true });
                }
                else
                {
                    segs.Add(new RawCurveSeg { A = p0, Mid = pMid, B = p1, IsArc = true });
                }
                openEnds.Add(p0);
                openEnds.Add(p1);
                return;
            }

            Circle circle = ent as Circle;
            if (circle != null)
            {
                Point3d p0 = circle.GetPointAtParameter(0);
                Point3d p90 = circle.GetPointAtParameter(Math.PI * 0.5);
                Point3d p180 = circle.GetPointAtParameter(Math.PI);
                Point3d p270 = circle.GetPointAtParameter(Math.PI * 1.5);
                segs.Add(new RawCurveSeg { A = p0, Mid = p90, B = p180, IsArc = true });
                segs.Add(new RawCurveSeg { A = p180, Mid = p270, B = p0, IsArc = true });
                return;
            }

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                for (int i = 0; i < segCount; i++)
                {
                    SegmentType st = pl.GetSegmentType(i);
                    if (st == SegmentType.Line)
                    {
                        LineSegment3d ls = pl.GetLineSegmentAt(i);
                        segs.Add(new RawCurveSeg { A = ls.StartPoint, Mid = ls.StartPoint, B = ls.EndPoint, IsArc = false });
                    }
                    else if (st == SegmentType.Arc)
                    {
                        CircularArc3d ca = pl.GetArcSegmentAt(i);
                        double bulge = pl.GetBulgeAt(i);
                        Point3d a = ca.StartPoint;
                        Point3d b = ca.EndPoint;
                        Point3d mid = pl.GetPointAtParameter(i + 0.5);
                        if (Math.Abs(bulge) > 1.0001)
                        {
                            Point3d q1 = pl.GetPointAtParameter(i + 0.25);
                            Point3d q3 = pl.GetPointAtParameter(i + 0.75);
                            segs.Add(new RawCurveSeg { A = a, Mid = q1, B = mid, IsArc = true });
                            segs.Add(new RawCurveSeg { A = mid, Mid = q3, B = b, IsArc = true });
                        }
                        else
                        {
                            segs.Add(new RawCurveSeg { A = a, Mid = mid, B = b, IsArc = true });
                        }
                    }
                }
                if (!pl.Closed && pl.NumberOfVertices >= 2)
                {
                    openEnds.Add(pl.StartPoint);
                    openEnds.Add(pl.EndPoint);
                }
                return;
            }

            Curve curve = ent as Curve;
            if (curve != null)
            {
                try
                {
                    double t0 = curve.StartParam;
                    double t1 = curve.EndParam;
                    int steps = (ent is Ellipse || ent is Spline) ? 32 : 24;
                    Point3d prev = curve.GetPointAtParameter(t0);
                    for (int i = 1; i <= steps; i++)
                    {
                        double t = t0 + (t1 - t0) * i / (double)steps;
                        Point3d cur = curve.GetPointAtParameter(t);
                        segs.Add(new RawCurveSeg { A = prev, Mid = prev, B = cur, IsArc = false });
                        prev = cur;
                    }
                    if (!curve.Closed)
                    {
                        openEnds.Add(curve.StartPoint);
                        openEnds.Add(curve.EndPoint);
                    }
                }
                catch { }
                return;
            }

            BlockReference blk = ent as BlockReference;
            if (blk != null)
            {
                using (DBObjectCollection exploded = new DBObjectCollection())
                {
                    try
                    {
                        blk.Explode(exploded);
                        foreach (DBObject obj in exploded)
                        {
                            Entity sub = obj as Entity;
                            if (sub != null) CollectEntitySegments(sub, segs, openEnds, depth + 1);
                            obj.Dispose();
                        }
                    }
                    catch { }
                }
            }
        }
    }

    // =========================================================================
    // 5. SHX 二进制直编器 & .LIN 规则生成器
    // =========================================================================
    public class CompiledShapeOutput
    {
        public string ShapeName { get; set; }
        public int ShapeNumber { get; set; }
        public double ShapeGridScale { get; set; } // Grid units = localUnits * ShapeGridScale
        public double ShapeUnitSpanX { get; set; }
        public byte[] ShxBytes { get; set; }
        public string ShpText { get; set; }
    }

    public static class ShxBinaryCompiler
    {
        public static CompiledShapeOutput CompileShape(PatternGeometry geom, string shapeName, int shapeNumber)
        {
            string cleanShapeName = SanitizeAsciiName(shapeName, "XYSHAPE");
            if (cleanShapeName.Length > 14) cleanShapeName = cleanShapeName.Substring(0, 14);

            PatternGeometry g = geom.Clone();
            g.RecalcBounds();

            double spanX = Math.Max(g.BaseSpanX, 1e-4);
            double extentX = Math.Max(Math.Abs(g.MinX), Math.Abs(g.MaxX));
            double extentY = Math.Max(Math.Abs(g.MinY), Math.Abs(g.MaxY));
            double maxExtent = Math.Max(spanX, Math.Max(extentX, extentY * 2.0));
            if (maxExtent < 1e-4) maxExtent = 1.0;

            // 将最远坐标映射到整数 [-96, +96]，严格保证不超出 signed byte [-127, +127]
            double gridScale = 96.0 / maxExtent;
            if (spanX * gridScale < 4.0) gridScale = 4.0 / spanX;

            // 展开超长直线为分段，使单步移动绝对不超 110
            List<StrokeSegment> ordered = OrderAndSubdivideStrokes(g.Segments, gridScale);

            List<byte> opcodes = new List<byte>();
            List<string> shpTokens = new List<string>();

            int curX = 0;
            int curY = 0;

            foreach (StrokeSegment seg in ordered)
            {
                int x0 = (int)Math.Round(seg.X0 * gridScale);
                int y0 = (int)Math.Round(seg.Y0 * gridScale);
                int x1 = (int)Math.Round(seg.X1 * gridScale);
                int y1 = (int)Math.Round(seg.Y1 * gridScale);

                // 如果需要提笔跳跃到下一起点
                if (x0 != curX || y0 != curY)
                {
                    opcodes.Add(0x02); // Pen Up
                    shpTokens.Add("002");
                    EmitVectorMoves(x0 - curX, y0 - curY, opcodes, shpTokens);
                    opcodes.Add(0x01); // Pen Down
                    shpTokens.Add("001");
                    curX = x0;
                    curY = y0;
                }

                int dx = x1 - curX;
                int dy = y1 - curY;

                if (dx == 0 && dy == 0 && Math.Abs(seg.Bulge) < 1e-3)
                {
                    continue;
                }

                if (Math.Abs(seg.Bulge) < 0.008)
                {
                    EmitVectorMoves(dx, dy, opcodes, shpTokens);
                }
                else
                {
                    // 圆弧可能 dx/dy 需要进一步拆分
                    if (Math.Abs(dx) > 120 || Math.Abs(dy) > 120)
                    {
                        Point2d p0 = new Point2d(seg.X0, seg.Y0);
                        Point2d p1 = new Point2d(seg.X1, seg.Y1);
                        Point2d pm = LinetypeGeometryHelper.EvaluateBulgePoint(p0.X, p0.Y, p1.X, p1.Y, seg.Bulge, 0.5);
                        Point2d q1 = LinetypeGeometryHelper.EvaluateBulgePoint(p0.X, p0.Y, p1.X, p1.Y, seg.Bulge, 0.25);
                        Point2d q3 = LinetypeGeometryHelper.EvaluateBulgePoint(p0.X, p0.Y, p1.X, p1.Y, seg.Bulge, 0.75);
                        double b1 = LinetypeGeometryHelper.ComputeBulgeFrom3Points(p0, q1, pm);
                        double b2 = LinetypeGeometryHelper.ComputeBulgeFrom3Points(pm, q3, p1);
                        int mx = (int)Math.Round(pm.X * gridScale);
                        int my = (int)Math.Round(pm.Y * gridScale);
                        EmitSingleArc(mx - curX, my - curY, b1, opcodes, shpTokens);
                        EmitSingleArc(x1 - mx, y1 - my, b2, opcodes, shpTokens);
                    }
                    else
                    {
                        EmitSingleArc(dx, dy, seg.Bulge, opcodes, shpTokens);
                    }
                }

                curX = x1;
                curY = y1;
            }

            // 结束字节 0x00
            opcodes.Add(0x00);
            shpTokens.Add("0");

            // 组装 .SHP 文本
            StringBuilder shpSb = new StringBuilder();
            shpSb.AppendLine(";; Generated by XY Toolbox LinetypeMaker");
            shpSb.AppendFormat("*{0},{1},{2}\r\n", shapeNumber, opcodes.Count, cleanShapeName);
            shpSb.AppendLine(string.Join(",", shpTokens.ToArray()));
            shpSb.AppendLine();

            // 组装二进制 .SHX
            // 格式经 ltypeshp.shx / gdt.shx 验证：
            // "AutoCAD-86 shapes 1.0\r\n\x1A" + uint16 first + uint16 last + uint16 count
            // + [uint16 num, uint16 recLen] + [Name + \0 + opcodes] + "EOF"
            byte[] nameBytes = Encoding.ASCII.GetBytes(cleanShapeName);
            ushort recordLen = (ushort)(nameBytes.Length + 1 + opcodes.Count);

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                byte[] magic = Encoding.ASCII.GetBytes("AutoCAD-86 shapes 1.0\r\n");
                bw.Write(magic);
                bw.Write((byte)0x1A);

                bw.Write((ushort)shapeNumber);
                bw.Write((ushort)shapeNumber);
                bw.Write((ushort)1);

                bw.Write((ushort)shapeNumber);
                bw.Write(recordLen);

                bw.Write(nameBytes);
                bw.Write((byte)0x00);
                bw.Write(opcodes.ToArray());

                bw.Write(Encoding.ASCII.GetBytes("EOF"));
                bw.Flush();

                CompiledShapeOutput outObj = new CompiledShapeOutput();
                outObj.ShapeName = cleanShapeName;
                outObj.ShapeNumber = shapeNumber;
                outObj.ShapeGridScale = gridScale;
                outObj.ShapeUnitSpanX = spanX * gridScale;
                outObj.ShxBytes = ms.ToArray();
                outObj.ShpText = shpSb.ToString();
                return outObj;
            }
        }

        private static void EmitSingleArc(int dx, int dy, double bulge, List<byte> opcodes, List<string> shpTokens)
        {
            int cDx = ClampSByte127(dx);
            int cDy = ClampSByte127(dy);
            int bInt = (int)Math.Round(127.0 * bulge);
            if (bInt == 0)
            {
                EmitVectorMoves(cDx, cDy, opcodes, shpTokens);
                return;
            }
            if (bInt > 127) bInt = 127;
            if (bInt < -127) bInt = -127;

            opcodes.Add(0x0C);
            opcodes.Add((byte)(sbyte)cDx);
            opcodes.Add((byte)(sbyte)cDy);
            opcodes.Add((byte)(sbyte)bInt);
            shpTokens.Add(string.Format(CultureInfo.InvariantCulture, "00C,({0},{1},{2})", cDx, cDy, bInt));
        }

        private static void EmitVectorMoves(int dx, int dy, List<byte> opcodes, List<string> shpTokens)
        {
            int remX = dx;
            int remY = dy;
            while (remX != 0 || remY != 0)
            {
                int stepX = Math.Abs(remX) > 120 ? Math.Sign(remX) * 120 : remX;
                int stepY = Math.Abs(remY) > 120 ? Math.Sign(remY) * 120 : remY;
                opcodes.Add(0x08);
                opcodes.Add((byte)(sbyte)stepX);
                opcodes.Add((byte)(sbyte)stepY);
                shpTokens.Add(string.Format(CultureInfo.InvariantCulture, "008,({0},{1})", stepX, stepY));
                remX -= stepX;
                remY -= stepY;
            }
        }

        private static int ClampSByte127(int v)
        {
            if (v > 127) return 127;
            if (v < -127) return -127;
            return v;
        }

        private static List<StrokeSegment> OrderAndSubdivideStrokes(List<StrokeSegment> input, double gridScale)
        {
            List<StrokeSegment> pool = new List<StrokeSegment>();
            foreach (StrokeSegment s in input)
            {
                if (Math.Abs(s.Bulge) < 0.008)
                {
                    pool.Add(s.Clone());
                }
                else if (Math.Abs(s.Bulge) > 1.0)
                {
                    pool.AddRange(LinetypeGeometryHelper.SplitLargeArcIfNeeded(new Point2d(s.X0, s.Y0), new Point2d(s.X1, s.Y1), s.Bulge));
                }
                else
                {
                    pool.Add(s.Clone());
                }
            }

            // 贪心按连笔顺序排列，尽量减少 PenUp 跳跃
            List<StrokeSegment> ordered = new List<StrokeSegment>();
            double cx = 0, cy = 0;
            while (pool.Count > 0)
            {
                int bestIdx = 0;
                double bestDist = double.MaxValue;
                bool bestRev = false;

                for (int i = 0; i < pool.Count; i++)
                {
                    StrokeSegment cand = pool[i];
                    double d0 = DistSq(cx, cy, cand.X0, cand.Y0);
                    if (d0 < bestDist)
                    {
                        bestDist = d0;
                        bestIdx = i;
                        bestRev = false;
                    }
                    double d1 = DistSq(cx, cy, cand.X1, cand.Y1);
                    if (d1 < bestDist)
                    {
                        bestDist = d1;
                        bestIdx = i;
                        bestRev = true;
                    }
                }

                StrokeSegment chosen = pool[bestIdx];
                pool.RemoveAt(bestIdx);
                if (bestRev)
                {
                    chosen = new StrokeSegment(chosen.X1, chosen.Y1, chosen.X0, chosen.Y0, -chosen.Bulge);
                }
                ordered.Add(chosen);
                cx = chosen.X1;
                cy = chosen.Y1;
            }
            return ordered;
        }

        private static double DistSq(double x0, double y0, double x1, double y1)
        {
            double dx = x1 - x0;
            double dy = y1 - y0;
            return dx * dx + dy * dy;
        }

        public static string BuildShapeLinFormula(string shapeName, string shxFileName, double shapeGridSpanX, double targetWidth, double dashLen, double gapPad)
        {
            double s = targetWidth / Math.Max(shapeGridSpanX, 1e-6);
            double halfTotalGap = gapPad + targetWidth * 0.5;
            double xOffset = -(targetWidth * 0.5);

            string leadDash = dashLen > 0.01
                ? dashLen.ToString("0.####", CultureInfo.InvariantCulture)
                : ".00254";

            return string.Format(
                CultureInfo.InvariantCulture,
                "A,{0},-{1:0.####},[{2},{3},x={4:0.####},s={5:0.######}],-{1:0.####}",
                leadDash,
                halfTotalGap,
                shapeName,
                shxFileName,
                xOffset,
                s
            );
        }

        public static string BuildTextLinFormula(string label, string textStyle, double dashLen, double textHeight, double gapPad)
        {
            double estWidth = EstimateTextWidthUnits(label, textHeight);
            double halfGap = gapPad + estWidth * 0.5;
            double xOff = -(estWidth * 0.5);
            double yOff = -(textHeight * 0.5);
            string safeLabel = (label ?? "TEXT").Replace("\"", "'");
            string safeStyle = string.IsNullOrWhiteSpace(textStyle) ? "Standard" : textStyle.Trim();
            string leadDash = dashLen > 0.01 ? dashLen.ToString("0.####", CultureInfo.InvariantCulture) : "12.0";

            return string.Format(
                CultureInfo.InvariantCulture,
                "A,{0},-{1:0.####},[\"{2}\",{3},s={4:0.####},x={5:0.####},y={6:0.####}],-{1:0.####}",
                leadDash,
                halfGap,
                safeLabel,
                safeStyle,
                textHeight,
                xOff,
                yOff
            );
        }

        public static double EstimateTextWidthUnits(string text, double textHeight)
        {
            if (string.IsNullOrEmpty(text)) return textHeight;
            double units = 0;
            foreach (char ch in text)
            {
                if (ch > 127) units += 1.05 * textHeight; // 中文字符接近等宽正方
                else if (ch == ' ') units += 0.35 * textHeight;
                else units += 0.65 * textHeight;
            }
            return Math.Max(units, textHeight * 0.5);
        }

        public static string SanitizeAsciiName(string input, string fallback)
        {
            string s = (input ?? "").Trim().ToUpperInvariant();
            s = Regex.Replace(s, @"[^A-Z0-9_\-]", "_");
            s = s.Trim('_');
            if (string.IsNullOrEmpty(s)) s = fallback;
            return s;
        }
    }

    // =========================================================================
    // 6. 文件部署、线型库写入与自动预设加载服务
    // =========================================================================
    public static class LinetypeDeploymentService
    {
        public static string BaseDir
        {
            get
            {
                string dllDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                return dllDir ?? @"D:\RuanJian\XY工具箱_纯净独立绿色版\LinetypeMaker";
            }
        }

        public static string PresetDbPath { get { return Path.Combine(BaseDir, "custom_linetypes.json"); } }
        public static string ShxArchiveDir { get { return Path.Combine(BaseDir, "shx"); } }
        public static string LinArchiveDir { get { return Path.Combine(BaseDir, "lin"); } }

        public static List<CustomLinetypePreset> LoadPresetDb()
        {
            try
            {
                if (!File.Exists(PresetDbPath)) return new List<CustomLinetypePreset>();
                string json = File.ReadAllText(PresetDbPath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 32 * 1024 * 1024;
                List<CustomLinetypePreset> list = ser.Deserialize<List<CustomLinetypePreset>>(json);
                return list ?? new List<CustomLinetypePreset>();
            }
            catch
            {
                return new List<CustomLinetypePreset>();
            }
        }

        public static void SavePresetDb(List<CustomLinetypePreset> list)
        {
            Directory.CreateDirectory(BaseDir);
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 32 * 1024 * 1024;
            string json = ser.Serialize(list);
            File.WriteAllText(PresetDbPath, json, new UTF8Encoding(false));
        }

        public static void UpsertPreset(CustomLinetypePreset item)
        {
            List<CustomLinetypePreset> list = LoadPresetDb();
            int idx = list.FindIndex(x => string.Equals(x.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) list[idx] = item;
            else list.Add(item);
            SavePresetDb(list);
        }

        public static void DeletePreset(string name)
        {
            List<CustomLinetypePreset> list = LoadPresetDb();
            list.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            SavePresetDb(list);
        }

        public static List<string> DiscoverSupportDirectories()
        {
            HashSet<string> dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                dynamic prefs = AcadApp.Preferences;
                string sup = prefs.Files.SupportPath as string;
                if (!string.IsNullOrEmpty(sup))
                {
                    foreach (string part in sup.Split(';'))
                    {
                        string p = (part ?? "").Trim();
                        if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) dirs.Add(p);
                    }
                }
            }
            catch { }

            try
            {
                string foundIso = HostApplicationServices.Current.FindFile("acadiso.lin", null, FindFileHint.Default);
                if (!string.IsNullOrEmpty(foundIso))
                {
                    string d = Path.GetDirectoryName(foundIso);
                    if (Directory.Exists(d)) dirs.Add(d);
                }
            }
            catch { }

            string userSup = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Autodesk\AutoCAD 2024\R24.3\chs\Support");
            if (Directory.Exists(userSup)) dirs.Add(userSup);

            if (Directory.Exists(@"D:\《海龙软件》\Sys")) dirs.Add(@"D:\《海龙软件》\Sys");

            string toolboxRoot = Path.GetDirectoryName(BaseDir);
            if (!string.IsNullOrEmpty(toolboxRoot) && Directory.Exists(toolboxRoot)) dirs.Add(toolboxRoot);

            return new List<string>(dirs);
        }

        public static List<string> DiscoverActiveLinFiles()
        {
            HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string fIso = HostApplicationServices.Current.FindFile("acadiso.lin", null, FindFileHint.Default);
                if (!string.IsNullOrEmpty(fIso) && File.Exists(fIso)) files.Add(fIso);
            }
            catch { }
            try
            {
                string fAcad = HostApplicationServices.Current.FindFile("acad.lin", null, FindFileHint.Default);
                if (!string.IsNullOrEmpty(fAcad) && File.Exists(fAcad)) files.Add(fAcad);
            }
            catch { }

            foreach (string dir in DiscoverSupportDirectories())
            {
                string iso = Path.Combine(dir, "acadiso.lin");
                string acad = Path.Combine(dir, "acad.lin");
                if (File.Exists(iso)) files.Add(iso);
                if (File.Exists(acad)) files.Add(acad);
            }
            return new List<string>(files);
        }

        /// <summary>
        /// 写入解锁版本的新 .shx 文件，避免同会话内 CAD 已缓存锁死旧 .shx 导致无法即时重载
        /// </summary>
        public static string WriteShxWithUnlockedName(string baseFileNoExt, byte[] shxBytes, string shpText)
        {
            List<string> supDirs = DiscoverSupportDirectories();
            Directory.CreateDirectory(ShxArchiveDir);

            string chosenFileName = baseFileNoExt + ".shx";
            for (int v = 1; v <= 20; v++)
            {
                string candidate = v == 1
                    ? (baseFileNoExt + ".shx")
                    : string.Format("{0}_v{1}.shx", baseFileNoExt, v);

                bool allWritable = true;
                foreach (string d in supDirs)
                {
                    string target = Path.Combine(d, candidate);
                    if (File.Exists(target) && IsFileLocked(target))
                    {
                        allWritable = false;
                        break;
                    }
                }
                if (allWritable)
                {
                    chosenFileName = candidate;
                    break;
                }
            }

            // 存档 .shp 和 .shx 到工具箱子目录
            try
            {
                string shpName = Path.GetFileNameWithoutExtension(chosenFileName) + ".shp";
                File.WriteAllText(Path.Combine(ShxArchiveDir, shpName), shpText, Encoding.ASCII);
                File.WriteAllBytes(Path.Combine(ShxArchiveDir, chosenFileName), shxBytes);
            }
            catch { }

            // 同步写入全部可写的 CAD 支持目录
            foreach (string d in supDirs)
            {
                try
                {
                    File.WriteAllBytes(Path.Combine(d, chosenFileName), shxBytes);
                }
                catch { }
            }

            return chosenFileName;
        }

        private static bool IsFileLocked(string path)
        {
            try
            {
                using (FileStream fs = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    return false;
                }
            }
            catch
            {
                return true;
            }
        }

        public static void WriteStandaloneLinAndAppendSystemLibs(string ltName, string desc, string formula, bool writeSystemLinLibs, out string standaloneLinPath)
        {
            Directory.CreateDirectory(LinArchiveDir);
            standaloneLinPath = Path.Combine(LinArchiveDir, ltName + ".lin");
            string singleEntry = string.Format("*{0},{1}\r\n{2}\r\n", ltName, desc, formula);
            File.WriteAllText(standaloneLinPath, ";; Generated by XY Toolbox LinetypeMaker\r\n" + singleEntry, Encoding.Default);

            if (!writeSystemLinLibs) return;

            foreach (string linFile in DiscoverActiveLinFiles())
            {
                try
                {
                    UpsertLinEntryInFile(linFile, ltName, desc, formula);
                }
                catch { }
            }
        }

        private static void UpsertLinEntryInFile(string linFilePath, string ltName, string desc, string formula)
        {
            string bakPath = linFilePath + ".bak_before_xlt";
            if (!File.Exists(bakPath))
            {
                try { File.Copy(linFilePath, bakPath, false); } catch { }
            }

            Encoding enc = Encoding.Default;
            string[] lines = File.ReadAllLines(linFilePath, enc);
            List<string> newLines = new List<string>();
            bool replaced = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("*"))
                {
                    int comma = line.IndexOf(',');
                    string existingName = comma > 1 ? line.Substring(1, comma - 1).Trim() : line.Substring(1).Trim();
                    if (string.Equals(existingName, ltName, StringComparison.OrdinalIgnoreCase))
                    {
                        newLines.Add(string.Format("*{0},{1}", ltName, desc));
                        newLines.Add(formula);
                        replaced = true;
                        // 跳过旧定义紧随其后的 A,... 行
                        if (i + 1 < lines.Length && !lines[i + 1].TrimStart().StartsWith("*") && !lines[i + 1].TrimStart().StartsWith(";"))
                        {
                            i++;
                        }
                        continue;
                    }
                }
                newLines.Add(line);
            }

            if (!replaced)
            {
                if (newLines.Count > 0 && !string.IsNullOrWhiteSpace(newLines[newLines.Count - 1]))
                {
                    newLines.Add("");
                }
                newLines.Add(string.Format("*{0},{1}", ltName, desc));
                newLines.Add(formula);
            }

            if (newLines.Count > 0 && !string.IsNullOrWhiteSpace(newLines[newLines.Count - 1]))
            {
                newLines.Add("");
            }

            File.WriteAllLines(linFilePath, newLines.ToArray(), enc);
        }

        public static bool LoadLinetypeIntoDocument(Document doc, string ltName, string linFilePath, bool overwriteIfUnused, out string msg)
        {
            msg = "";
            if (doc == null) { msg = "无活动文档"; return false; }

            Database db = doc.Database;
            try
            {
                using (doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    LinetypeTable ltTable = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                    if (ltTable.Has(ltName))
                    {
                        if (!overwriteIfUnused)
                        {
                            tr.Commit();
                            return true;
                        }
                        ObjectId oldId = ltTable[ltName];
                        ObjectIdCollection ids = new ObjectIdCollection();
                        ids.Add(oldId);
                        db.Purge(ids);
                        if (ids.Count > 0)
                        {
                            DBObject oldRec = tr.GetObject(oldId, OpenMode.ForWrite);
                            oldRec.Erase();
                        }
                        else
                        {
                            msg = string.Format("当前图纸已有图形正在使用线型 \"{0}\"，文件已保存，新图纸打开将使用新版。", ltName);
                            tr.Commit();
                            return true;
                        }
                    }
                    tr.Commit();
                }

                using (doc.LockDocument())
                {
                    db.LoadLineTypeFile(ltName, linFilePath);
                }
                return true;
            }
            catch (System.Exception ex)
            {
                msg = ex.Message;
                return false;
            }
        }

        public static int EnsureAutoPresetsLoaded(Document doc, bool forceOverwriteUnused)
        {
            if (doc == null || doc.IsDisposed) return 0;
            List<CustomLinetypePreset> presets = LoadPresetDb();
            if (presets.Count == 0) return 0;

            int loaded = 0;
            Database db = doc.Database;
            HashSet<string> existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LinetypeTable ltTable = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                foreach (CustomLinetypePreset p in presets)
                {
                    if (!string.IsNullOrEmpty(p.Name) && ltTable.Has(p.Name))
                    {
                        existingNames.Add(p.Name);
                    }
                }
                tr.Commit();
            }

            foreach (CustomLinetypePreset p in presets)
            {
                if (!p.AutoLoadOnOpen) continue;
                if (!forceOverwriteUnused && existingNames.Contains(p.Name)) continue;

                string linFile = Path.Combine(LinArchiveDir, p.Name + ".lin");
                if (!File.Exists(linFile))
                {
                    Directory.CreateDirectory(LinArchiveDir);
                    File.WriteAllText(linFile, string.Format("*{0},{1}\r\n{2}\r\n", p.Name, p.Description ?? p.Name, p.LinDefinition), Encoding.Default);
                }

                // 确保该预设关联的 .shx 也在 Support 中
                if (p.Mode == "Shape" && !string.IsNullOrEmpty(p.ShxFileName))
                {
                    string archivedShx = Path.Combine(ShxArchiveDir, p.ShxFileName);
                    if (File.Exists(archivedShx))
                    {
                        byte[] bytes = File.ReadAllBytes(archivedShx);
                        foreach (string d in DiscoverSupportDirectories())
                        {
                            string dest = Path.Combine(d, p.ShxFileName);
                            if (!File.Exists(dest))
                            {
                                try { File.WriteAllBytes(dest, bytes); } catch { }
                            }
                        }
                    }
                }

                string unused;
                if (LoadLinetypeIntoDocument(doc, p.Name, linFile, forceOverwriteUnused, out unused))
                {
                    loaded++;
                }
            }
            return loaded;
        }
    }

    // =========================================================================
    // 7. 实时 GDI+ 双视口预览控件（直线效果 + 圆环转弯效果）
    // =========================================================================
    public class LinetypePreviewPanel : Panel
    {
        public bool IsTextMode { get; set; }
        public PatternGeometry Pattern { get; set; }
        public double TargetWidth { get; set; }
        public double DashLength { get; set; }
        public double GapPad { get; set; }
        public string TextLabel { get; set; }
        public double TextHeight { get; set; }
        public double PreviewZoom { get; set; }

        public LinetypePreviewPanel()
        {
            DoubleBuffered = true;
            BackColor = WinColor.FromArgb(13, 16, 23);
            TargetWidth = 12.0;
            DashLength = 0.0;
            GapPad = 0.0;
            TextLabel = "给水";
            TextHeight = 2.5;
            PreviewZoom = 1.0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            int w = Width;
            int h = Height;

            // 外框与参考暗网格
            using (Pen gridPen = new Pen(WinColor.FromArgb(24, 29, 39)))
            {
                for (int x = 24; x < w; x += 24) g.DrawLine(gridPen, x, 0, x, h);
                for (int y = 24; y < h; y += 24) g.DrawLine(gridPen, 0, y, w, y);
            }
            using (Pen borderPen = new Pen(WinColor.FromArgb(46, 54, 70)))
            {
                g.DrawRectangle(borderPen, 0, 0, w - 1, h - 1);
            }

            // 分隔上下两区：上方直线应用效果，下方圆环应用效果
            int splitX = (int)(w * 0.62);
            using (Pen sepPen = new Pen(WinColor.FromArgb(35, 42, 54)))
            {
                g.DrawLine(sepPen, splitX, 8, splitX, h - 8);
            }

            using (WinFont lblFont = new WinFont("Microsoft YaHei UI", 8F))
            using (Brush lblBrush = new SolidBrush(WinColor.FromArgb(130, 145, 170)))
            {
                g.DrawString("直线连续效果预览", lblFont, lblBrush, 10, 6);
                g.DrawString("圆弧 / 闭合环预览", lblFont, lblBrush, splitX + 10, 6);
            }

            // 计算每周期在屏幕上的像素尺度
            double worldPeriod = GetWorldPeriod();
            double pxPerUnit = 3.2 * PreviewZoom;
            if (worldPeriod * pxPerUnit < 10) pxPerUnit = 10.0 / Math.Max(worldPeriod, 0.1);
            if (worldPeriod * pxPerUnit > 140) pxPerUnit = 140.0 / Math.Max(worldPeriod, 0.1);

            // 绘制左侧直线连续预览
            g.SetClip(new Rectangle(6, 22, splitX - 12, h - 28));
            DrawLinearPreview(g, 16, splitX - 16, h * 0.54f, pxPerUnit);
            g.ResetClip();

            // 绘制右侧圆形转弯预览
            g.SetClip(new Rectangle(splitX + 6, 22, w - splitX - 12, h - 28));
            float cx = splitX + (w - splitX) * 0.5f;
            float cy = h * 0.54f;
            float radius = Math.Min((w - splitX) * 0.34f, h * 0.34f);
            DrawCircularPreview(g, cx, cy, radius, pxPerUnit);
            g.ResetClip();
        }

        private double GetWorldPeriod()
        {
            if (IsTextMode)
            {
                double estW = ShxBinaryCompiler.EstimateTextWidthUnits(TextLabel, TextHeight);
                double dash = DashLength > 0.01 ? DashLength : 12.0;
                return dash + estW + GapPad * 2.0;
            }
            double d = DashLength > 0.01 ? DashLength : 0.0;
            return d + Math.Max(TargetWidth, 0.2) + GapPad * 2.0;
        }

        private void DrawLinearPreview(Graphics g, float xStart, float xEnd, float yCenter, double pxPerUnit)
        {
            double periodPx = GetWorldPeriod() * pxPerUnit;
            if (periodPx < 4) return;

            using (Pen linePen = new Pen(WinColor.FromArgb(230, 236, 245), 1.4F))
            using (Pen centerLine = new Pen(WinColor.FromArgb(30, 59, 130, 246), 1F))
            {
                centerLine.DashStyle = DashStyle.Dot;
                g.DrawLine(centerLine, xStart, yCenter, xEnd, yCenter);

                double curX = xStart;
                int guard = 0;
                while (curX < xEnd && guard++ < 150)
                {
                    if (IsTextMode)
                    {
                        double dash = (DashLength > 0.01 ? DashLength : 12.0) * pxPerUnit;
                        double estW = ShxBinaryCompiler.EstimateTextWidthUnits(TextLabel, TextHeight) * pxPerUnit;
                        double gap = GapPad * pxPerUnit;

                        float dEnd = (float)Math.Min(curX + dash, xEnd);
                        if (dEnd > curX) g.DrawLine(linePen, (float)curX, yCenter, dEnd, yCenter);

                        double txCenter = curX + dash + gap + estW * 0.5;
                        if (txCenter > xStart && txCenter < xEnd - 4)
                        {
                            float fontSize = (float)Math.Max(6.5, Math.Min(18.0, TextHeight * pxPerUnit * 0.85));
                            using (WinFont f = new WinFont("Microsoft YaHei UI", fontSize))
                            using (Brush br = new SolidBrush(WinColor.FromArgb(230, 236, 245)))
                            using (StringFormat sf = new StringFormat())
                            {
                                sf.Alignment = StringAlignment.Center;
                                sf.LineAlignment = StringAlignment.Center;
                                g.DrawString(TextLabel ?? "", f, br, (float)txCenter, yCenter, sf);
                            }
                        }
                        curX += dash + gap * 2 + estW;
                    }
                    else
                    {
                        double dash = (DashLength > 0.01 ? DashLength : 0.0) * pxPerUnit;
                        double patW = Math.Max(TargetWidth, 0.2) * pxPerUnit;
                        double gap = GapPad * pxPerUnit;

                        if (dash > 0.5)
                        {
                            float dEnd = (float)Math.Min(curX + dash, xEnd);
                            g.DrawLine(linePen, (float)curX, yCenter, dEnd, yCenter);
                        }

                        double patOriginX = curX + dash + gap;
                        if (Pattern != null && Pattern.Segments.Count > 0 && patOriginX < xEnd)
                        {
                            DrawPatternTransformed(g, linePen, Pattern, patOriginX, yCenter, 0.0, patW / Math.Max(Pattern.BaseSpanX, 1e-6));
                        }
                        curX += dash + gap * 2 + patW;
                    }
                }
            }
        }

        private void DrawCircularPreview(Graphics g, float cx, float cy, float radius, double pxPerUnit)
        {
            double circum = 2.0 * Math.PI * radius;
            double periodPx = GetWorldPeriod() * pxPerUnit * 0.85;
            int count = Math.Max(6, Math.Min(64, (int)Math.Round(circum / Math.Max(periodPx, 8.0))));
            double unitPeriodArc = circum / count;
            double scale = unitPeriodArc / Math.Max(GetWorldPeriod(), 1e-4);

            using (Pen linePen = new Pen(WinColor.FromArgb(96, 165, 250), 1.35F))
            {
                for (int i = 0; i < count; i++)
                {
                    double aStart = -Math.PI * 0.5 + i * (2.0 * Math.PI / count);
                    if (IsTextMode)
                    {
                        double dash = (DashLength > 0.01 ? DashLength : 12.0) * scale;
                        double estW = ShxBinaryCompiler.EstimateTextWidthUnits(TextLabel, TextHeight) * scale;
                        double gap = GapPad * scale;
                        double total = dash + gap * 2 + estW;
                        double sweepDash = (dash / total) * (2.0 * Math.PI / count);

                        DrawCircleArcPx(g, linePen, cx, cy, radius, aStart, sweepDash);
                        double midAng = aStart + sweepDash + ((gap + estW * 0.5) / total) * (2.0 * Math.PI / count);
                        float tx = (float)(cx + radius * Math.Cos(midAng));
                        float ty = (float)(cy + radius * Math.Sin(midAng));

                        GraphicsState st = g.Save();
                        g.TranslateTransform(tx, ty);
                        g.RotateTransform((float)(midAng * 180.0 / Math.PI + 90.0));
                        using (WinFont f = new WinFont("Microsoft YaHei UI", 6.5F))
                        using (Brush br = new SolidBrush(WinColor.FromArgb(147, 197, 253)))
                        using (StringFormat sf = new StringFormat())
                        {
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            g.DrawString(TextLabel ?? "", f, br, 0, 0, sf);
                        }
                        g.Restore(st);
                    }
                    else
                    {
                        double d = DashLength > 0.01 ? DashLength : 0.0;
                        double pW = Math.Max(TargetWidth, 0.2);
                        double total = d + GapPad * 2 + pW;
                        double segAng = (2.0 * Math.PI / count);
                        if (d > 0.01)
                        {
                            DrawCircleArcPx(g, linePen, cx, cy, radius, aStart, (d / total) * segAng);
                        }
                        double pAng = aStart + ((d + GapPad) / total) * segAng;
                        double pWidthPx = (pW / total) * unitPeriodArc;
                        if (Pattern != null && Pattern.Segments.Count > 0)
                        {
                            double tanAng = pAng + Math.PI * 0.5;
                            float px = (float)(cx + radius * Math.Cos(pAng));
                            float py = (float)(cy + radius * Math.Sin(pAng));
                            DrawPatternTransformed(g, linePen, Pattern, px, py, tanAng, pWidthPx / Math.Max(Pattern.BaseSpanX, 1e-6));
                        }
                    }
                }
            }
        }

        private static void DrawCircleArcPx(Graphics g, Pen pen, float cx, float cy, float r, double aStartRad, double sweepRad)
        {
            if (sweepRad <= 1e-4) return;
            float degStart = (float)(aStartRad * 180.0 / Math.PI);
            float degSweep = (float)(sweepRad * 180.0 / Math.PI);
            g.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, degStart, degSweep);
        }

        private static void DrawPatternTransformed(Graphics g, Pen pen, PatternGeometry pat, double ox, double oy, double rotRad, double scale)
        {
            double cos = Math.Cos(rotRad);
            double sin = Math.Sin(rotRad);

            foreach (StrokeSegment seg in pat.Segments)
            {
                if (Math.Abs(seg.Bulge) < 0.008)
                {
                    PointF p0 = MapPt(seg.X0, seg.Y0, ox, oy, cos, sin, scale);
                    PointF p1 = MapPt(seg.X1, seg.Y1, ox, oy, cos, sin, scale);
                    g.DrawLine(pen, p0, p1);
                }
                else
                {
                    int steps = 16;
                    PointF prev = MapPt(seg.X0, seg.Y0, ox, oy, cos, sin, scale);
                    for (int i = 1; i <= steps; i++)
                    {
                        Point2d pt = LinetypeGeometryHelper.EvaluateBulgePoint(seg.X0, seg.Y0, seg.X1, seg.Y1, seg.Bulge, i / (double)steps);
                        PointF cur = MapPt(pt.X, pt.Y, ox, oy, cos, sin, scale);
                        g.DrawLine(pen, prev, cur);
                        prev = cur;
                    }
                }
            }
        }

        private static PointF MapPt(double lx, double ly, double ox, double oy, double cos, double sin, double scale)
        {
            // 注意屏幕坐标系 Y 轴向下，CAD 局部 Y 向上，故局部 -ly 映射屏幕 +Y
            double sx = lx * scale;
            double sy = -ly * scale;
            float px = (float)(ox + sx * cos - sy * sin);
            float py = (float)(oy + sx * sin + sy * cos);
            return new PointF(px, py);
        }
    }

    // =========================================================================
    // 8. 线型制作工坊主界面 (XLT)
    // =========================================================================
    public class LinetypeMakerForm : Form
    {
        private readonly Document _doc;
        private PatternGeometry _currentGeom;

        // UI 控件
        private RadioButton rbModeShape;
        private RadioButton rbModeText;
        private Panel pnlShapeConfig;
        private Panel pnlTextConfig;

        private ComboBox cmbTemplate;
        private Label lblPickedInfo;
        private CheckBox chkSnapEnds;

        private TextBox txtLtName;
        private TextBox txtLtDesc;
        private NumericUpDown numPeriodWidth;
        private NumericUpDown numShapeDash;
        private NumericUpDown numShapeGap;

        private TextBox txtTextLabel;
        private ComboBox cmbTextStyle;
        private NumericUpDown numTextHeight;
        private NumericUpDown numTextDash;
        private NumericUpDown numTextGap;

        private LinetypePreviewPanel pnlPreview;
        private TrackBar trkPreviewZoom;

        private CheckBox chkWriteSysLib;
        private CheckBox chkAutoPreset;
        private CheckBox chkApplySelection;
        private TextBox txtFormulaPreview;

        public LinetypeMakerForm(Document doc)
        {
            _doc = doc;
            _currentGeom = LinetypeGeometryHelper.CreateBuiltInTemplate("WAVE_ASYM");
            BuildUI();
            LoadDrawingTextStyles();
            SyncPreviewAndFormula();
        }

        private void BuildUI()
        {
            Text = "XY 工具箱 · 制作线型工坊 (XLT)";
            Size = new Size(640, 685);
            MinimumSize = new Size(620, 660);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            BackColor = WinColor.FromArgb(22, 25, 31);
            ForeColor = WinColor.FromArgb(238, 242, 248);
            Font = new WinFont("Microsoft YaHei UI", 9F);

            // 1. 顶部标题区
            Panel pnlTop = new Panel();
            pnlTop.Dock = DockStyle.Top;
            pnlTop.Height = 48;
            pnlTop.BackColor = WinColor.FromArgb(30, 35, 45);
            Controls.Add(pnlTop);

            Label lblHead = new Label();
            lblHead.Text = "〰️ 自定义预设线型制作工坊";
            lblHead.Font = new WinFont("Microsoft YaHei UI", 11F, FontStyle.Bold);
            lblHead.ForeColor = WinColor.White;
            lblHead.Location = new Point(16, 6);
            lblHead.AutoSize = true;
            pnlTop.Controls.Add(lblHead);

            Label lblSub = new Label();
            lblSub.Text = "拾取图元或内置波浪模板，一键编译 SHX + 写入线型库 + 永久预设到新建图纸下拉框";
            lblSub.Font = new WinFont("Microsoft YaHei UI", 8.2F);
            lblSub.ForeColor = WinColor.FromArgb(148, 163, 184);
            lblSub.Location = new Point(18, 27);
            lblSub.AutoSize = true;
            pnlTop.Controls.Add(lblSub);

            // 2. 模式切换栏
            Panel pnlMode = new Panel();
            pnlMode.Location = new Point(14, 58);
            pnlMode.Size = new Size(596, 36);
            pnlMode.BackColor = WinColor.FromArgb(30, 35, 45);
            Controls.Add(pnlMode);

            rbModeShape = new RadioButton();
            rbModeShape.Text = "图形 / 波浪线型 (图元 → SHX + LIN)";
            rbModeShape.Checked = true;
            rbModeShape.Location = new Point(14, 8);
            rbModeShape.AutoSize = true;
            rbModeShape.ForeColor = WinColor.FromArgb(96, 165, 250);
            rbModeShape.Font = new WinFont("Microsoft YaHei UI", 9.2F, FontStyle.Bold);
            rbModeShape.CheckedChanged += delegate { SwitchMode(); };
            pnlMode.Controls.Add(rbModeShape);

            rbModeText = new RadioButton();
            rbModeText.Text = "文字管线线型 (如 ---- 给水 ---- / 强电)";
            rbModeText.Location = new Point(300, 8);
            rbModeText.AutoSize = true;
            rbModeText.ForeColor = WinColor.FromArgb(203, 213, 225);
            rbModeText.Font = new WinFont("Microsoft YaHei UI", 9.2F);
            rbModeText.CheckedChanged += delegate { SwitchMode(); };
            pnlMode.Controls.Add(rbModeText);

            // 3. 基本名称行（共有）
            int y = 104;
            AddLabel("线型名称:", 16, y + 3);
            txtLtName = AddTextBox("WAVE_CUSTOM", 84, y, 165);
            txtLtName.TextChanged += delegate { SyncPreviewAndFormula(); };

            AddLabel("线型说明:", 264, y + 3);
            txtLtDesc = AddTextBox("Custom Wave ~~~~~~~~~~~~", 332, y, 276);
            txtLtDesc.TextChanged += delegate { SyncPreviewAndFormula(); };

            // 4A. 图形线型配置面板
            y = 138;
            pnlShapeConfig = new Panel();
            pnlShapeConfig.Location = new Point(14, y);
            pnlShapeConfig.Size = new Size(596, 128);
            pnlShapeConfig.BackColor = WinColor.FromArgb(28, 32, 40);
            Controls.Add(pnlShapeConfig);

            Button btnPickCad = new Button();
            btnPickCad.Text = "🎯 从图纸拾取图元";
            btnPickCad.Location = new Point(12, 10);
            btnPickCad.Size = new Size(160, 32);
            btnPickCad.FlatStyle = FlatStyle.Flat;
            btnPickCad.BackColor = WinColor.FromArgb(37, 99, 235);
            btnPickCad.ForeColor = WinColor.White;
            btnPickCad.FlatAppearance.BorderSize = 0;
            btnPickCad.Cursor = Cursors.Hand;
            btnPickCad.Font = new WinFont("Microsoft YaHei UI", 9F, FontStyle.Bold);
            btnPickCad.Click += delegate { OnPickFromCad(); };
            pnlShapeConfig.Controls.Add(btnPickCad);

            Button btnDrawSample = new Button();
            btnDrawSample.Text = "✏️ 插入当前波浪示例到图面";
            btnDrawSample.Location = new Point(180, 10);
            btnDrawSample.Size = new Size(168, 32);
            btnDrawSample.FlatStyle = FlatStyle.Flat;
            btnDrawSample.BackColor = WinColor.FromArgb(45, 53, 68);
            btnDrawSample.ForeColor = WinColor.FromArgb(226, 232, 240);
            btnDrawSample.FlatAppearance.BorderColor = WinColor.FromArgb(68, 79, 99);
            btnDrawSample.Cursor = Cursors.Hand;
            btnDrawSample.Click += delegate { OnInsertPatternSampleToCad(); };
            pnlShapeConfig.Controls.Add(btnDrawSample);

            AddLabelTo(pnlShapeConfig, "内置模板:", 360, 17);
            cmbTemplate = new ComboBox();
            cmbTemplate.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbTemplate.Location = new Point(422, 13);
            cmbTemplate.Size = new Size(162, 26);
            cmbTemplate.BackColor = WinColor.FromArgb(20, 23, 29);
            cmbTemplate.ForeColor = WinColor.White;
            cmbTemplate.Items.Add("大小反弧波浪 (图例同款)");
            cmbTemplate.Items.Add("对称圆弧波浪 (WAVE)");
            cmbTemplate.Items.Add("平缓圆弧波浪 (WAVE_FLAT)");
            cmbTemplate.Items.Add("连续锯齿 (/\\)");
            cmbTemplate.Items.Add("保温棉绵线 (BATTING)");
            cmbTemplate.Items.Add("折断符号 (--/\\--)") ;
            cmbTemplate.SelectedIndex = 0;
            cmbTemplate.SelectedIndexChanged += delegate { OnTemplateChanged(); };
            pnlShapeConfig.Controls.Add(cmbTemplate);

            lblPickedInfo = new Label();
            lblPickedInfo.Text = "当前源: " + _currentGeom.SourceLabel;
            lblPickedInfo.ForeColor = WinColor.FromArgb(125, 211, 252);
            lblPickedInfo.Location = new Point(12, 50);
            lblPickedInfo.Size = new Size(370, 18);
            pnlShapeConfig.Controls.Add(lblPickedInfo);

            chkSnapEnds = new CheckBox();
            chkSnapEnds.Text = "自动对齐首尾至水平基线";
            chkSnapEnds.Checked = true;
            chkSnapEnds.ForeColor = WinColor.FromArgb(203, 213, 225);
            chkSnapEnds.Location = new Point(390, 48);
            chkSnapEnds.AutoSize = true;
            pnlShapeConfig.Controls.Add(chkSnapEnds);

            AddLabelTo(pnlShapeConfig, "图案周期宽:", 12, 86);
            numPeriodWidth = AddNumericTo(pnlShapeConfig, 90, 82, 82, 0.5m, 500m, 18.0m, 2);

            AddLabelTo(pnlShapeConfig, "前实线段长:", 192, 86);
            numShapeDash = AddNumericTo(pnlShapeConfig, 270, 82, 76, 0m, 500m, 0m, 2);

            AddLabelTo(pnlShapeConfig, "左右留白:", 366, 86);
            numShapeGap = AddNumericTo(pnlShapeConfig, 434, 82, 76, 0m, 200m, 0m, 2);

            Button btnFlipY = new Button();
            btnFlipY.Text = "上下镜像";
            btnFlipY.Location = new Point(518, 81);
            btnFlipY.Size = new Size(66, 26);
            btnFlipY.FlatStyle = FlatStyle.Flat;
            btnFlipY.BackColor = WinColor.FromArgb(45, 53, 68);
            btnFlipY.ForeColor = WinColor.White;
            btnFlipY.FlatAppearance.BorderSize = 0;
            btnFlipY.Cursor = Cursors.Hand;
            btnFlipY.Click += delegate { OnFlipPatternY(); };
            pnlShapeConfig.Controls.Add(btnFlipY);

            // 4B. 文字线型配置面板
            pnlTextConfig = new Panel();
            pnlTextConfig.Location = new Point(14, y);
            pnlTextConfig.Size = new Size(596, 128);
            pnlTextConfig.BackColor = WinColor.FromArgb(28, 32, 40);
            pnlTextConfig.Visible = false;
            Controls.Add(pnlTextConfig);

            AddLabelTo(pnlTextConfig, "快捷标签:", 12, 16);
            string[] quickLabels = new string[] { "给水", "排水", "强电", "弱电", "消防", "空调" };
            int qx = 80;
            foreach (string ql in quickLabels)
            {
                string captured = ql;
                Button b = new Button();
                b.Text = captured;
                b.Location = new Point(qx, 11);
                b.Size = new Size(52, 26);
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = WinColor.FromArgb(45, 53, 68);
                b.ForeColor = WinColor.White;
                b.FlatAppearance.BorderSize = 0;
                b.Cursor = Cursors.Hand;
                b.Click += delegate { ApplyQuickTextPreset(captured); };
                pnlTextConfig.Controls.Add(b);
                qx += 58;
            }

            AddLabelTo(pnlTextConfig, "标注文字:", 12, 52);
            txtTextLabel = new TextBox();
            txtTextLabel.Text = "给水";
            txtTextLabel.Location = new Point(80, 48);
            txtTextLabel.Size = new Size(140, 24);
            txtTextLabel.BackColor = WinColor.FromArgb(18, 21, 27);
            txtTextLabel.ForeColor = WinColor.White;
            txtTextLabel.BorderStyle = BorderStyle.FixedSingle;
            txtTextLabel.TextChanged += delegate { SyncPreviewAndFormula(); };
            pnlTextConfig.Controls.Add(txtTextLabel);

            AddLabelTo(pnlTextConfig, "文字样式:", 240, 52);
            cmbTextStyle = new ComboBox();
            cmbTextStyle.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbTextStyle.Location = new Point(308, 49);
            cmbTextStyle.Size = new Size(140, 26);
            cmbTextStyle.BackColor = WinColor.FromArgb(18, 21, 27);
            cmbTextStyle.ForeColor = WinColor.White;
            cmbTextStyle.SelectedIndexChanged += delegate { SyncPreviewAndFormula(); };
            pnlTextConfig.Controls.Add(cmbTextStyle);

            AddLabelTo(pnlTextConfig, "字高:", 12, 88);
            numTextHeight = AddNumericTo(pnlTextConfig, 80, 84, 76, 0.5m, 200m, 2.5m, 2);

            AddLabelTo(pnlTextConfig, "实线段长:", 192, 88);
            numTextDash = AddNumericTo(pnlTextConfig, 264, 84, 80, 1m, 500m, 15.0m, 2);

            AddLabelTo(pnlTextConfig, "文字留白:", 366, 88);
            numTextGap = AddNumericTo(pnlTextConfig, 434, 84, 76, 0.2m, 100m, 1.5m, 2);

            // 5. 实时双视口预览区
            y = 276;
            pnlPreview = new LinetypePreviewPanel();
            pnlPreview.Location = new Point(14, y);
            pnlPreview.Size = new Size(596, 165);
            Controls.Add(pnlPreview);

            y = 446;
            AddLabel("预览缩放:", 16, y + 5);
            trkPreviewZoom = new TrackBar();
            trkPreviewZoom.Minimum = 3;
            trkPreviewZoom.Maximum = 25;
            trkPreviewZoom.Value = 10;
            trkPreviewZoom.TickStyle = TickStyle.None;
            trkPreviewZoom.Location = new Point(84, y);
            trkPreviewZoom.Size = new Size(180, 28);
            trkPreviewZoom.BackColor = BackColor;
            trkPreviewZoom.ValueChanged += delegate
            {
                pnlPreview.PreviewZoom = trkPreviewZoom.Value / 10.0;
                pnlPreview.Invalidate();
            };
            Controls.Add(trkPreviewZoom);

            AddLabel("LIN定义预览:", 274, y + 5);
            txtFormulaPreview = new TextBox();
            txtFormulaPreview.ReadOnly = true;
            txtFormulaPreview.Location = new Point(358, y + 2);
            txtFormulaPreview.Size = new Size(252, 24);
            txtFormulaPreview.BackColor = WinColor.FromArgb(16, 19, 25);
            txtFormulaPreview.ForeColor = WinColor.FromArgb(134, 239, 172);
            txtFormulaPreview.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(txtFormulaPreview);

            // 6. 选项与发布操作区
            y = 486;
            Panel pnlOpts = new Panel();
            pnlOpts.Location = new Point(14, y);
            pnlOpts.Size = new Size(596, 78);
            pnlOpts.BackColor = WinColor.FromArgb(28, 32, 40);
            Controls.Add(pnlOpts);

            chkWriteSysLib = new CheckBox();
            chkWriteSysLib.Text = "写入当前生效线型库 (acadiso.lin / acad.lin 并同步 SHX 到支持目录)";
            chkWriteSysLib.Checked = true;
            chkWriteSysLib.Location = new Point(14, 10);
            chkWriteSysLib.AutoSize = true;
            pnlOpts.Controls.Add(chkWriteSysLib);

            chkAutoPreset = new CheckBox();
            chkAutoPreset.Text = "加入 XY 永久预设（每次新建图纸 / 打开任意旧图自动加载到线型下拉框）";
            chkAutoPreset.Checked = true;
            chkAutoPreset.ForeColor = WinColor.FromArgb(147, 197, 253);
            chkAutoPreset.Location = new Point(14, 32);
            chkAutoPreset.AutoSize = true;
            pnlOpts.Controls.Add(chkAutoPreset);

            chkApplySelection = new CheckBox();
            chkApplySelection.Text = "生成后把此线型设为当前线型（直接画线即为该线型）";
            chkApplySelection.Checked = false;
            chkApplySelection.Location = new Point(14, 54);
            chkApplySelection.AutoSize = true;
            pnlOpts.Controls.Add(chkApplySelection);

            // 7. 底部操作按钮
            y = 578;
            Button btnManage = new Button();
            btnManage.Text = "📂 管理已做预设";
            btnManage.Location = new Point(14, y);
            btnManage.Size = new Size(146, 38);
            btnManage.FlatStyle = FlatStyle.Flat;
            btnManage.BackColor = WinColor.FromArgb(45, 53, 68);
            btnManage.ForeColor = WinColor.White;
            btnManage.FlatAppearance.BorderColor = WinColor.FromArgb(68, 79, 99);
            btnManage.Cursor = Cursors.Hand;
            btnManage.Click += delegate { OnOpenPresetManager(); };
            Controls.Add(btnManage);

            Button btnDrawTest = new Button();
            btnDrawTest.Text = "📏 生成并画测试线";
            btnDrawTest.Location = new Point(170, y);
            btnDrawTest.Size = new Size(156, 38);
            btnDrawTest.FlatStyle = FlatStyle.Flat;
            btnDrawTest.BackColor = WinColor.FromArgb(30, 64, 175);
            btnDrawTest.ForeColor = WinColor.White;
            btnDrawTest.FlatAppearance.BorderSize = 0;
            btnDrawTest.Cursor = Cursors.Hand;
            btnDrawTest.Click += delegate { ExecuteBuildAndLoad(true); };
            Controls.Add(btnDrawTest);

            Button btnBuild = new Button();
            btnBuild.Text = "🚀 生成并加载到图纸";
            btnBuild.Location = new Point(336, y);
            btnBuild.Size = new Size(184, 38);
            btnBuild.FlatStyle = FlatStyle.Flat;
            btnBuild.BackColor = WinColor.FromArgb(22, 163, 74);
            btnBuild.ForeColor = WinColor.White;
            btnBuild.FlatAppearance.BorderSize = 0;
            btnBuild.Font = new WinFont("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            btnBuild.Cursor = Cursors.Hand;
            btnBuild.Click += delegate { ExecuteBuildAndLoad(false); };
            Controls.Add(btnBuild);

            Button btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.Location = new Point(530, y);
            btnClose.Size = new Size(80, 38);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.BackColor = WinColor.FromArgb(40, 46, 58);
            btnClose.ForeColor = WinColor.FromArgb(203, 213, 225);
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.Cursor = Cursors.Hand;
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);
        }

        private Label AddLabel(string text, int x, int y)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Location = new Point(x, y);
            lbl.AutoSize = true;
            Controls.Add(lbl);
            return lbl;
        }

        private void AddLabelTo(Panel p, string text, int x, int y)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Location = new Point(x, y);
            lbl.AutoSize = true;
            p.Controls.Add(lbl);
        }

        private TextBox AddTextBox(string defVal, int x, int y, int w)
        {
            TextBox tb = new TextBox();
            tb.Text = defVal;
            tb.Location = new Point(x, y);
            tb.Size = new Size(w, 24);
            tb.BackColor = WinColor.FromArgb(18, 21, 27);
            tb.ForeColor = WinColor.White;
            tb.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(tb);
            return tb;
        }

        private NumericUpDown AddNumericTo(Panel p, int x, int y, int w, decimal min, decimal max, decimal val, int dec)
        {
            NumericUpDown num = new NumericUpDown();
            num.Location = new Point(x, y);
            num.Size = new Size(w, 24);
            num.Minimum = min;
            num.Maximum = max;
            num.DecimalPlaces = dec;
            num.Increment = 0.5m;
            num.Value = val;
            num.BackColor = WinColor.FromArgb(18, 21, 27);
            num.ForeColor = WinColor.White;
            num.ValueChanged += delegate { SyncPreviewAndFormula(); };
            p.Controls.Add(num);
            return num;
        }

        private void LoadDrawingTextStyles()
        {
            cmbTextStyle.Items.Clear();
            try
            {
                using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                {
                    TextStyleTable tst = (TextStyleTable)tr.GetObject(_doc.Database.TextStyleTableId, OpenMode.ForRead);
                    foreach (ObjectId id in tst)
                    {
                        TextStyleTableRecord rec = tr.GetObject(id, OpenMode.ForRead) as TextStyleTableRecord;
                        if (rec != null && !string.IsNullOrEmpty(rec.Name))
                        {
                            cmbTextStyle.Items.Add(rec.Name);
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
            if (cmbTextStyle.Items.Count == 0) cmbTextStyle.Items.Add("Standard");
            int stdIdx = cmbTextStyle.Items.IndexOf("Standard");
            cmbTextStyle.SelectedIndex = stdIdx >= 0 ? stdIdx : 0;
        }

        private void SwitchMode()
        {
            bool textMode = rbModeText.Checked;
            pnlShapeConfig.Visible = !textMode;
            pnlTextConfig.Visible = textMode;

            rbModeShape.ForeColor = textMode ? WinColor.FromArgb(203, 213, 225) : WinColor.FromArgb(96, 165, 250);
            rbModeText.ForeColor = textMode ? WinColor.FromArgb(96, 165, 250) : WinColor.FromArgb(203, 213, 225);

            if (textMode && txtLtName.Text == "WAVE_CUSTOM")
            {
                txtLtName.Text = "PIPE_JS";
                txtLtDesc.Text = "给水管线 ---- 给水 ----";
            }
            else if (!textMode && txtLtName.Text.StartsWith("PIPE_"))
            {
                txtLtName.Text = "WAVE_CUSTOM";
                txtLtDesc.Text = "Custom Wave ~~~~~~~~~~~~";
            }
            SyncPreviewAndFormula();
        }

        private void ApplyQuickTextPreset(string label)
        {
            txtTextLabel.Text = label;
            string code = "TEXT";
            if (label == "给水") code = "J";
            else if (label == "排水") code = "W";
            else if (label == "强电") code = "E";
            else if (label == "弱电") code = "ELV";
            else if (label == "消防") code = "XF";
            else if (label == "空调") code = "HVAC";
            txtLtName.Text = "XY_LINE_" + code;
            txtLtDesc.Text = string.Format("XY {0}线 ---- {0} ----", label);
            SyncPreviewAndFormula();
        }

        private void OnTemplateChanged()
        {
            int idx = cmbTemplate.SelectedIndex;
            string key = "WAVE_ASYM";
            string name = "WAVE_CUSTOM";
            string desc = "Wave asymmetric ~~~~~~~~~~";
            decimal w = 18.0m;

            if (idx == 0) { key = "WAVE_ASYM"; name = "XY_WAVE_ASYM"; desc = "大小反弧波浪 ~~~~~~~~~~"; w = 18.0m; }
            else if (idx == 1) { key = "WAVE_SYM"; name = "XY_WAVE_SYM"; desc = "对称波浪 ~~~~~~~~~~~~"; w = 16.0m; }
            else if (idx == 2) { key = "WAVE_FLAT"; name = "XY_WAVE_FLAT"; desc = "平缓波浪 ~~~~~~~~~~~~"; w = 16.0m; }
            else if (idx == 3) { key = "ZIGZAG_SYM"; name = "XY_ZIGZAG"; desc = "连续锯齿 /\\/\\/\\/\\/\\"; w = 12.0m; }
            else if (idx == 4) { key = "BATTING"; name = "XY_BATTING"; desc = "保温绵线 SSSSSSSSS"; w = 12.0m; }
            else if (idx == 5) { key = "BREAK_MARK"; name = "XY_BREAK"; desc = "折断线 --/\\--"; w = 16.0m; }

            _currentGeom = LinetypeGeometryHelper.CreateBuiltInTemplate(key);
            lblPickedInfo.Text = "当前源: " + _currentGeom.SourceLabel;
            txtLtName.Text = name;
            txtLtDesc.Text = desc;
            numPeriodWidth.Value = ClampNumeric(numPeriodWidth, w);
            SyncPreviewAndFormula();
        }

        private void OnFlipPatternY()
        {
            if (_currentGeom == null) return;
            foreach (StrokeSegment s in _currentGeom.Segments)
            {
                s.Y0 = -s.Y0;
                s.Y1 = -s.Y1;
                s.Bulge = -s.Bulge;
            }
            _currentGeom.RecalcBounds();
            SyncPreviewAndFormula();
        }

        private void OnPickFromCad()
        {
            string err;
            PatternGeometry picked = CadPatternExtractor.PickFromDrawing(_doc, this, chkSnapEnds.Checked, out err);
            if (picked == null)
            {
                if (!string.IsNullOrEmpty(err))
                {
                    MessageBox.Show(err, "拾取提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }
            _currentGeom = picked;
            lblPickedInfo.Text = "当前源: " + _currentGeom.SourceLabel;
            decimal suggestedW = (decimal)Math.Round(Math.Max(1.0, Math.Min(500.0, picked.BaseSpanX)), 2);
            numPeriodWidth.Value = ClampNumeric(numPeriodWidth, suggestedW);
            SyncPreviewAndFormula();
        }

        private void OnInsertPatternSampleToCad()
        {
            if (_currentGeom == null || _currentGeom.Segments.Count == 0) return;
            using (_doc.Editor.StartUserInteraction(this))
            {
                PromptPointResult ppr = _doc.Editor.GetPoint("\n点击图面位置放置模板参照图形（可直接修改微调后再拾取）: ");
                if (ppr.Status != PromptStatus.OK) return;

                double scale = (double)numPeriodWidth.Value / Math.Max(_currentGeom.BaseSpanX, 1e-6);
                using (_doc.LockDocument())
                using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(_doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                    foreach (StrokeSegment seg in _currentGeom.Segments)
                    {
                        Polyline pl = new Polyline(2);
                        pl.AddVertexAt(0, new Point2d(ppr.Value.X + seg.X0 * scale, ppr.Value.Y + seg.Y0 * scale), seg.Bulge, 0, 0);
                        pl.AddVertexAt(1, new Point2d(ppr.Value.X + seg.X1 * scale, ppr.Value.Y + seg.Y1 * scale), 0, 0, 0);
                        btr.AppendEntity(pl);
                        tr.AddNewlyCreatedDBObject(pl, true);
                    }
                    tr.Commit();
                }
                _doc.Editor.WriteMessage("\n[XY线型工坊] 已放置可编辑波浪样板图形，修改满意后可再点击「从图纸拾取图元」。\n");
            }
        }

        private static decimal ClampNumeric(NumericUpDown num, decimal v)
        {
            if (v < num.Minimum) return num.Minimum;
            if (v > num.Maximum) return num.Maximum;
            return v;
        }

        private void SyncPreviewAndFormula()
        {
            if (pnlPreview == null) return;
            bool textMode = rbModeText.Checked;
            pnlPreview.IsTextMode = textMode;
            pnlPreview.Pattern = _currentGeom;

            if (textMode)
            {
                pnlPreview.TextLabel = txtTextLabel.Text;
                pnlPreview.TextHeight = (double)numTextHeight.Value;
                pnlPreview.DashLength = (double)numTextDash.Value;
                pnlPreview.GapPad = (double)numTextGap.Value;
                txtFormulaPreview.Text = ShxBinaryCompiler.BuildTextLinFormula(
                    txtTextLabel.Text,
                    cmbTextStyle.SelectedItem != null ? cmbTextStyle.SelectedItem.ToString() : "Standard",
                    (double)numTextDash.Value,
                    (double)numTextHeight.Value,
                    (double)numTextGap.Value
                );
            }
            else
            {
                double periodW = (double)numPeriodWidth.Value;
                double dashL = (double)numShapeDash.Value;
                double gapP = (double)numShapeGap.Value;
                pnlPreview.TargetWidth = periodW;
                pnlPreview.DashLength = dashL;
                pnlPreview.GapPad = gapP;

                string safeLt = ShxBinaryCompiler.SanitizeAsciiName(txtLtName.Text, "XY_CUSTOM");
                string shxName = "xy_lt_" + safeLt.ToLowerInvariant() + ".shx";
                double previewSpan = _currentGeom != null ? Math.Max(_currentGeom.BaseSpanX, 1.0) : 10.0;
                txtFormulaPreview.Text = ShxBinaryCompiler.BuildShapeLinFormula(
                    "S_" + safeLt, shxName, previewSpan * 10.0, periodW, dashL, gapP);
            }

            pnlPreview.Invalidate();
        }

        private void ExecuteBuildAndLoad(bool drawTestLineAfter)
        {
            string ltName = ShxBinaryCompiler.SanitizeAsciiName(txtLtName.Text, "XY_CUSTOM_LINE");
            if (ltName.Length > 31) ltName = ltName.Substring(0, 31);
            txtLtName.Text = ltName;

            string desc = string.IsNullOrWhiteSpace(txtLtDesc.Text) ? ltName : txtLtDesc.Text.Trim();
            string formula = "";
            string shxFile = "";
            string shapeName = "";
            string shpText = "";
            int shapeNum = 201;

            try
            {
                if (rbModeText.Checked)
                {
                    if (string.IsNullOrWhiteSpace(txtTextLabel.Text))
                    {
                        MessageBox.Show("请输入标注文字内容。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    string style = cmbTextStyle.SelectedItem != null ? cmbTextStyle.SelectedItem.ToString() : "Standard";
                    formula = ShxBinaryCompiler.BuildTextLinFormula(
                        txtTextLabel.Text.Trim(), style,
                        (double)numTextDash.Value, (double)numTextHeight.Value, (double)numTextGap.Value);
                }
                else
                {
                    if (_currentGeom == null || _currentGeom.Segments.Count == 0)
                    {
                        MessageBox.Show("当前没有有效图元，请先从图纸拾取图形或选择模板。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    shapeName = "S_" + ltName;
                    shapeNum = 200 + (Math.Abs(ltName.GetHashCode()) % 50);
                    CompiledShapeOutput compiled = ShxBinaryCompiler.CompileShape(_currentGeom, shapeName, shapeNum);
                    string baseShxNoExt = "xy_lt_" + ltName.ToLowerInvariant();
                    shxFile = LinetypeDeploymentService.WriteShxWithUnlockedName(baseShxNoExt, compiled.ShxBytes, compiled.ShpText);
                    shpText = compiled.ShpText;

                    formula = ShxBinaryCompiler.BuildShapeLinFormula(
                        compiled.ShapeName,
                        shxFile,
                        compiled.ShapeUnitSpanX,
                        (double)numPeriodWidth.Value,
                        (double)numShapeDash.Value,
                        (double)numShapeGap.Value
                    );
                }

                string standaloneLin;
                LinetypeDeploymentService.WriteStandaloneLinAndAppendSystemLibs(
                    ltName, desc, formula, chkWriteSysLib.Checked, out standaloneLin);

                string loadMsg;
                bool ok = LinetypeDeploymentService.LoadLinetypeIntoDocument(_doc, ltName, standaloneLin, true, out loadMsg);

                CustomLinetypePreset preset = new CustomLinetypePreset();
                preset.Name = ltName;
                preset.Description = desc;
                preset.Mode = rbModeText.Checked ? "Text" : "Shape";
                preset.LinDefinition = formula;
                preset.ShxFileName = shxFile;
                preset.ShapeName = shapeName;
                preset.ShapeNumber = shapeNum;
                preset.ShpSource = shpText;
                preset.AutoLoadOnOpen = chkAutoPreset.Checked;
                preset.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                LinetypeDeploymentService.UpsertPreset(preset);

                if (chkApplySelection.Checked && ok)
                {
                    using (_doc.LockDocument())
                    using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                    {
                        LinetypeTable ltt = (LinetypeTable)tr.GetObject(_doc.Database.LinetypeTableId, OpenMode.ForRead);
                        if (ltt.Has(ltName))
                        {
                            _doc.Database.Celtype = ltt[ltName];
                        }
                        tr.Commit();
                    }
                }

                if (drawTestLineAfter && ok)
                {
                    DrawTestPolylineInCad(ltName);
                }
                else
                {
                    string extra = string.IsNullOrEmpty(loadMsg) ? "" : ("\n提示: " + loadMsg);
                    string presetNote = chkAutoPreset.Checked ? "\n已加入 XY 永久预设：以后新建图纸或打开任意旧图会自动出现在线型下拉框中！" : "";
                    MessageBox.Show(
                        string.Format("线型 [{0}] 生成并加载成功！{1}{2}", ltName, presetNote, extra),
                        "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("制作线型失败:\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void DrawTestPolylineInCad(string ltName)
        {
            using (_doc.Editor.StartUserInteraction(this))
            {
                PromptPointResult p1 = _doc.Editor.GetPoint("\n点击测试线起点: ");
                if (p1.Status != PromptStatus.OK) return;
                PromptPointOptions ppo2 = new PromptPointOptions("\n点击测试线终点: ");
                ppo2.UseBasePoint = true;
                ppo2.BasePoint = p1.Value;
                ppo2.UseDashedLine = true;
                PromptPointResult p2 = _doc.Editor.GetPoint(ppo2);
                if (p2.Status != PromptStatus.OK) return;

                using (_doc.LockDocument())
                using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(_doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                    Polyline pl = new Polyline(2);
                    pl.AddVertexAt(0, new Point2d(p1.Value.X, p1.Value.Y), 0, 0, 0);
                    pl.AddVertexAt(1, new Point2d(p2.Value.X, p2.Value.Y), 0, 0, 0);
                    pl.Linetype = ltName;
                    pl.Plinegen = true; // 启用线型生成确保连续流畅
                    btr.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);
                    tr.Commit();
                }
                _doc.Editor.WriteMessage("\n[XY线型工坊] 已绘制线型 \"{0}\" 测试线（可选中按 Ctrl+1 调节线型比例）。\n", ltName);
            }
        }

        private void OnOpenPresetManager()
        {
            using (PresetManagerDialog mgr = new PresetManagerDialog(_doc))
            {
                mgr.ShowDialog(this);
            }
        }
    }

    // =========================================================================
    // 9. 已制作线型与永久预设管理弹窗
    // =========================================================================
    public class PresetManagerDialog : Form
    {
        private readonly Document _doc;
        private ListView _lv;

        public PresetManagerDialog(Document doc)
        {
            _doc = doc;
            BuildUI();
            RefreshList();
        }

        private void BuildUI()
        {
            Text = "XY 自定义线型预设管理";
            Size = new Size(640, 400);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            BackColor = WinColor.FromArgb(22, 25, 31);
            ForeColor = WinColor.FromArgb(238, 242, 248);
            Font = new WinFont("Microsoft YaHei UI", 9F);

            _lv = new ListView();
            _lv.View = View.Details;
            _lv.FullRowSelect = true;
            _lv.GridLines = true;
            _lv.Location = new Point(12, 12);
            _lv.Size = new Size(600, 290);
            _lv.BackColor = WinColor.FromArgb(16, 19, 25);
            _lv.ForeColor = WinColor.White;
            _lv.Columns.Add("线型名称", 130);
            _lv.Columns.Add("类型", 65);
            _lv.Columns.Add("自动预设", 75);
            _lv.Columns.Add("LIN定义", 240);
            _lv.Columns.Add("创建时间", 85);
            Controls.Add(_lv);

            Button btnLoad = new Button();
            btnLoad.Text = "立即加载全部预设到当前图";
            btnLoad.Location = new Point(12, 314);
            btnLoad.Size = new Size(190, 34);
            btnLoad.FlatStyle = FlatStyle.Flat;
            btnLoad.BackColor = WinColor.FromArgb(37, 99, 235);
            btnLoad.ForeColor = WinColor.White;
            btnLoad.FlatAppearance.BorderSize = 0;
            btnLoad.Click += delegate
            {
                int cnt = LinetypeDeploymentService.EnsureAutoPresetsLoaded(_doc, true);
                MessageBox.Show(string.Format("已同步加载 {0} 项自定义预设线型到当前图纸。", cnt), "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            Controls.Add(btnLoad);

            Button btnToggleAuto = new Button();
            btnToggleAuto.Text = "切换自动预设";
            btnToggleAuto.Location = new Point(212, 314);
            btnToggleAuto.Size = new Size(115, 34);
            btnToggleAuto.FlatStyle = FlatStyle.Flat;
            btnToggleAuto.BackColor = WinColor.FromArgb(45, 53, 68);
            btnToggleAuto.ForeColor = WinColor.White;
            btnToggleAuto.FlatAppearance.BorderSize = 0;
            btnToggleAuto.Click += delegate { ToggleSelectedAutoPreset(); };
            Controls.Add(btnToggleAuto);

            Button btnDelete = new Button();
            btnDelete.Text = "删除选中记录";
            btnDelete.Location = new Point(337, 314);
            btnDelete.Size = new Size(115, 34);
            btnDelete.FlatStyle = FlatStyle.Flat;
            btnDelete.BackColor = WinColor.FromArgb(153, 27, 27);
            btnDelete.ForeColor = WinColor.White;
            btnDelete.FlatAppearance.BorderSize = 0;
            btnDelete.Click += delegate { DeleteSelected(); };
            Controls.Add(btnDelete);

            Button btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.Location = new Point(522, 314);
            btnClose.Size = new Size(90, 34);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.BackColor = WinColor.FromArgb(40, 46, 58);
            btnClose.ForeColor = WinColor.White;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);
        }

        private void RefreshList()
        {
            _lv.Items.Clear();
            foreach (CustomLinetypePreset p in LinetypeDeploymentService.LoadPresetDb())
            {
                ListViewItem item = new ListViewItem(p.Name);
                item.SubItems.Add(p.Mode == "Text" ? "文字" : "图形");
                item.SubItems.Add(p.AutoLoadOnOpen ? "已开启" : "关闭");
                item.SubItems.Add(p.LinDefinition ?? "");
                item.SubItems.Add(p.CreatedAt ?? "");
                _lv.Items.Add(item);
            }
        }

        private void ToggleSelectedAutoPreset()
        {
            if (_lv.SelectedItems.Count == 0) return;
            string name = _lv.SelectedItems[0].Text;
            List<CustomLinetypePreset> list = LinetypeDeploymentService.LoadPresetDb();
            CustomLinetypePreset hit = list.Find(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (hit != null)
            {
                hit.AutoLoadOnOpen = !hit.AutoLoadOnOpen;
                LinetypeDeploymentService.SavePresetDb(list);
                RefreshList();
            }
        }

        private void DeleteSelected()
        {
            if (_lv.SelectedItems.Count == 0) return;
            string name = _lv.SelectedItems[0].Text;
            LinetypeDeploymentService.DeletePreset(name);
            RefreshList();
        }
    }
}
