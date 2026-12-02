using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using WinColor = System.Drawing.Color;
using WinFont = System.Drawing.Font;

[assembly: CommandClass(typeof(XY_LinetypeMaker.CloudWaveCommands))]

namespace XY_LinetypeMaker
{
    // =========================================================================
    // 1. 云线 / 波浪多段线配置模型与持久化
    // =========================================================================
    public class CloudWaveConfig
    {
        /// <summary>0=单向云线弧, 1=大小反弧波浪, 2=对称反弧波浪, 3=随机云线弧</summary>
        public int WaveStyle { get; set; }
        /// <summary>0=自动分段模式, 1=A模式(整周期均分闭环), 2=B模式(严格定径+末尾补齐)</summary>
        public int FitMode { get; set; }
        public int AutoSegmentCount { get; set; }
        public double LargeArcDia { get; set; }
        public double SmallArcDia { get; set; }
        /// <summary>圆弧凸度系数 (0.15 ~ 1.00, 1.00=严格半圆)</summary>
        public double ArcBulge { get; set; }
        /// <summary>true=朝外凸(大弧朝外), false=朝内凹(大弧朝内)</summary>
        public bool ArcOutward { get; set; }
        /// <summary>false=先大弧后小弧, true=先小弧后大弧</summary>
        public bool SmallFirst { get; set; }

        public string LayerName { get; set; }
        /// <summary>-1=随层(ByLayer), 1=红, 2=黄, 3=绿, 4=青, 5=蓝, 6=洋红, 7=白</summary>
        public int ColorIndex { get; set; }
        public double GlobalWidth { get; set; }
        public bool DeleteSourceOnConvert { get; set; }

        // 可选批注与三角标识
        public bool EnableAnnotation { get; set; }
        public string AnnotationText { get; set; }
        public double AnnotationTextHeight { get; set; }
        public double AnnotationBoxWidth { get; set; }
        public double AnnotationBoxHeight { get; set; }
        public int AnnotationColorIndex { get; set; }
        public bool InsertTriangle { get; set; }
        public string TriangleTagText { get; set; }
        public double TriangleSize { get; set; }

        public CloudWaveConfig()
        {
            WaveStyle = 1; // 默认大小反弧波浪
            FitMode = 1;   // 默认 A模式：整周期均分闭环
            AutoSegmentCount = 50;
            LargeArcDia = 300.0;
            SmallArcDia = 150.0;
            ArcBulge = 0.85;
            ArcOutward = true;
            SmallFirst = false;

            LayerName = "";
            ColorIndex = 1; // 默认红色（类似审图云线）
            GlobalWidth = 0.0;
            DeleteSourceOnConvert = false;

            EnableAnnotation = false;
            AnnotationText = "待修改";
            AnnotationTextHeight = 120.0;
            AnnotationBoxWidth = 1000.0;
            AnnotationBoxHeight = 500.0;
            AnnotationColorIndex = 1;
            InsertTriangle = false;
            TriangleTagText = "1";
            TriangleSize = 350.0;
        }

        public CloudWaveConfig Clone()
        {
            return (CloudWaveConfig)MemberwiseClone();
        }
    }

    public static class CloudWaveConfigStore
    {
        private static string ConfigPath
        {
            get
            {
                string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(dir)) dir = @"D:\RuanJian\XY工具箱_纯净独立绿色版\LinetypeMaker";
                return Path.Combine(dir, "cloud_wave_config.json");
            }
        }

        public static CloudWaveConfig Load()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return new CloudWaveConfig();
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                CloudWaveConfig cfg = ser.Deserialize<CloudWaveConfig>(json);
                return cfg ?? new CloudWaveConfig();
            }
            catch
            {
                return new CloudWaveConfig();
            }
        }

        public static void Save(CloudWaveConfig cfg)
        {
            try
            {
                string dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(ConfigPath, ser.Serialize(cfg), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    // =========================================================================
    // 2. 零间隙云线/波浪多段线核心几何引擎
    // =========================================================================
    public struct CloudArcStep
    {
        public double Span;
        public double Bulge;
    }

    public static class CloudWaveGeometryEngine
    {
        public static List<CloudArcStep> BuildArcSteps(double totalLen, bool isClosed, CloudWaveConfig cfg, int seed)
        {
            List<CloudArcStep> steps = new List<CloudArcStep>();
            if (totalLen <= 1e-6) return steps;

            double bMag = Math.Max(0.15, Math.Min(1.0, cfg.ArcBulge));
            // 顺时针闭合环或由左至右折线：负凸度朝左侧(外凸)，正凸度朝右侧(内凹)
            double outSign = cfg.ArcOutward ? -1.0 : 1.0;

            double dLarge = Math.Max(cfg.LargeArcDia, 0.1);
            double dSmall = (cfg.WaveStyle == 2) ? dLarge : Math.Max(cfg.SmallArcDia, 0.1);
            double minRand = Math.Min(dLarge, dSmall);
            double maxRand = Math.Max(dLarge, dSmall);
            Random rng = new Random(seed);

            if (cfg.FitMode == 0)
            {
                // 自动分段模式（按设定总段数均分，类似海龙默认50段）
                int segs = Math.Max(isClosed ? 6 : 2, cfg.AutoSegmentCount);
                if (cfg.WaveStyle == 1 || cfg.WaveStyle == 2)
                {
                    if (segs % 2 != 0) segs++;
                    int pairs = Math.Max(1, segs / 2);
                    double pairSpan = totalLen / pairs;
                    double sumD = dLarge + dSmall;
                    double s1 = pairSpan * (dLarge / sumD);
                    double s2 = pairSpan * (dSmall / sumD);
                    AppendAlternatingPairs(steps, pairs, s1, s2, bMag, outSign, cfg.SmallFirst);
                }
                else if (cfg.WaveStyle == 3)
                {
                    List<double> weights = new List<double>();
                    double wSum = 0;
                    for (int i = 0; i < segs; i++)
                    {
                        double w = 0.65 + rng.NextDouble() * 0.70;
                        weights.Add(w);
                        wSum += w;
                    }
                    for (int i = 0; i < segs; i++)
                    {
                        steps.Add(new CloudArcStep { Span = totalLen * (weights[i] / wSum), Bulge = outSign * bMag });
                    }
                }
                else
                {
                    double each = totalLen / segs;
                    for (int i = 0; i < segs; i++)
                    {
                        steps.Add(new CloudArcStep { Span = each, Bulge = outSign * bMag });
                    }
                }
                return steps;
            }

            if (cfg.FitMode == 1)
            {
                // A 模式：定径整周期均分闭环（微调比例以保证首尾完全等大无残段）
                if (cfg.WaveStyle == 1 || cfg.WaveStyle == 2)
                {
                    double pairD = dLarge + dSmall;
                    int pairs = Math.Max(isClosed ? 3 : 1, (int)Math.Round(totalLen / pairD));
                    double scale = totalLen / (pairs * pairD);
                    AppendAlternatingPairs(steps, pairs, dLarge * scale, dSmall * scale, bMag, outSign, cfg.SmallFirst);
                }
                else if (cfg.WaveStyle == 3)
                {
                    double avg = Math.Max((minRand + maxRand) * 0.5, 0.1);
                    int segs = Math.Max(isClosed ? 6 : 1, (int)Math.Round(totalLen / avg));
                    List<double> raw = new List<double>();
                    double rSum = 0;
                    for (int i = 0; i < segs; i++)
                    {
                        double v = minRand + rng.NextDouble() * (maxRand - minRand);
                        raw.Add(v);
                        rSum += v;
                    }
                    for (int i = 0; i < segs; i++)
                    {
                        steps.Add(new CloudArcStep { Span = totalLen * (raw[i] / rSum), Bulge = outSign * bMag });
                    }
                }
                else
                {
                    int segs = Math.Max(isClosed ? 6 : 1, (int)Math.Round(totalLen / dLarge));
                    double each = totalLen / segs;
                    for (int i = 0; i < segs; i++)
                    {
                        steps.Add(new CloudArcStep { Span = each, Bulge = outSign * bMag });
                    }
                }
                return steps;
            }

            // B 模式：严格定径 + 末尾平滑补齐（前面周期严格使用设定直径）
            if (cfg.WaveStyle == 1 || cfg.WaveStyle == 2)
            {
                double pairD = dLarge + dSmall;
                int fullPairs = (int)Math.Floor(totalLen / pairD);
                double rem = totalLen - fullPairs * pairD;

                if (fullPairs == 0)
                {
                    double r1 = totalLen * (dLarge / pairD);
                    double r2 = totalLen - r1;
                    AppendAlternatingPairs(steps, 1, r1, r2, bMag, outSign, cfg.SmallFirst);
                }
                else if (rem < 0.15 * pairD)
                {
                    if (fullPairs > 1)
                    {
                        AppendAlternatingPairs(steps, fullPairs - 1, dLarge, dSmall, bMag, outSign, cfg.SmallFirst);
                    }
                    double lastPair = pairD + rem;
                    double l1 = lastPair * (dLarge / pairD);
                    double l2 = lastPair - l1;
                    AppendAlternatingPairs(steps, 1, l1, l2, bMag, outSign, cfg.SmallFirst);
                }
                else
                {
                    AppendAlternatingPairs(steps, fullPairs, dLarge, dSmall, bMag, outSign, cfg.SmallFirst);
                    double c1 = rem * (dLarge / pairD);
                    double c2 = rem - c1;
                    AppendAlternatingPairs(steps, 1, c1, c2, bMag, outSign, cfg.SmallFirst);
                }
            }
            else if (cfg.WaveStyle == 3)
            {
                double remain = totalLen;
                int guard = 0;
                while (remain > maxRand * 1.35 && guard++ < 5000)
                {
                    double v = minRand + rng.NextDouble() * (maxRand - minRand);
                    if (remain - v < minRand * 0.4) break;
                    steps.Add(new CloudArcStep { Span = v, Bulge = outSign * bMag });
                    remain -= v;
                }
                if (remain > maxRand && remain <= maxRand * 1.35)
                {
                    steps.Add(new CloudArcStep { Span = remain * 0.5, Bulge = outSign * bMag });
                    steps.Add(new CloudArcStep { Span = remain * 0.5, Bulge = outSign * bMag });
                }
                else if (remain > 1e-4)
                {
                    steps.Add(new CloudArcStep { Span = remain, Bulge = outSign * bMag });
                }
            }
            else
            {
                int full = (int)Math.Floor(totalLen / dLarge);
                double rem = totalLen - full * dLarge;
                if (full == 0)
                {
                    steps.Add(new CloudArcStep { Span = totalLen, Bulge = outSign * bMag });
                }
                else if (rem < 0.20 * dLarge)
                {
                    for (int i = 0; i < full - 1; i++)
                    {
                        steps.Add(new CloudArcStep { Span = dLarge, Bulge = outSign * bMag });
                    }
                    steps.Add(new CloudArcStep { Span = dLarge + rem, Bulge = outSign * bMag });
                }
                else
                {
                    for (int i = 0; i < full; i++)
                    {
                        steps.Add(new CloudArcStep { Span = dLarge, Bulge = outSign * bMag });
                    }
                    steps.Add(new CloudArcStep { Span = rem, Bulge = outSign * bMag });
                }
            }

            return steps;
        }

        private static void AppendAlternatingPairs(List<CloudArcStep> steps, int pairs, double spanLarge, double spanSmall, double bMag, double outSign, bool smallFirst)
        {
            double bulgeLarge = outSign * bMag;
            double bulgeSmall = -outSign * bMag;
            for (int i = 0; i < pairs; i++)
            {
                if (!smallFirst)
                {
                    steps.Add(new CloudArcStep { Span = spanLarge, Bulge = bulgeLarge });
                    steps.Add(new CloudArcStep { Span = spanSmall, Bulge = bulgeSmall });
                }
                else
                {
                    steps.Add(new CloudArcStep { Span = spanSmall, Bulge = bulgeSmall });
                    steps.Add(new CloudArcStep { Span = spanLarge, Bulge = bulgeLarge });
                }
            }
        }

        /// <summary>
        /// 在圆上生成零间隙闭合云线/波浪多段线（B模式下严格按弦长计算圆心角）
        /// </summary>
        public static Polyline BuildCircleCloudPolyline(Point3d center, Vector3d normal, double radius, CloudWaveConfig cfg, int seed)
        {
            if (radius <= 1e-6) return null;
            double circum = 2.0 * Math.PI * radius;
            List<CloudArcStep> steps;

            // B 模式下若单段直径小于直径上限 1.98*R，按真实弦长计算对应圆心角，使每段弦径绝对精确
            if (cfg.FitMode == 2 && cfg.LargeArcDia < radius * 1.98 && cfg.SmallArcDia < radius * 1.98)
            {
                steps = BuildExactChordCircleSteps(radius, cfg, seed);
            }
            else
            {
                steps = BuildArcSteps(circum, true, cfg, seed);
            }

            if (steps.Count < 3) return null;

            double totalSpan = 0;
            foreach (CloudArcStep s in steps) totalSpan += s.Span;
            if (totalSpan <= 1e-6) return null;

            CoordinateSystem3d cs;
            using (Circle tmp = new Circle(center, normal, radius))
            {
                cs = tmp.Ecs.CoordinateSystem3d;
            }
            Vector3d xAxis = cs.Xaxis;
            Vector3d yAxis = cs.Yaxis;

            Polyline pl = new Polyline(steps.Count);
            pl.Elevation = center.Z;

            double curAng = 0.0;
            bool exactChordAng = (cfg.FitMode == 2 && cfg.LargeArcDia < radius * 1.98 && cfg.SmallArcDia < radius * 1.98);
            double sumTheta = 0.0;
            List<double> thetas = new List<double>(steps.Count);
            if (exactChordAng)
            {
                foreach (CloudArcStep st in steps)
                {
                    double ratio = Math.Min(0.9999, st.Span / (2.0 * radius));
                    double th = 2.0 * Math.Asin(ratio);
                    thetas.Add(th);
                    sumTheta += th;
                }
            }

            for (int i = 0; i < steps.Count; i++)
            {
                Point3d pt = center + xAxis * (radius * Math.Cos(curAng)) + yAxis * (radius * Math.Sin(curAng));
                pl.AddVertexAt(i, new Point2d(pt.X, pt.Y), steps[i].Bulge, cfg.GlobalWidth, cfg.GlobalWidth);

                double dAng = exactChordAng
                    ? (thetas[i] * (2.0 * Math.PI / Math.Max(sumTheta, 1e-6)))
                    : (2.0 * Math.PI * (steps[i].Span / totalSpan));
                // 顺时针步进，保证负凸度朝向圆外侧
                curAng -= dAng;
            }
            pl.Closed = true;
            return pl;
        }

        private static List<CloudArcStep> BuildExactChordCircleSteps(double radius, CloudWaveConfig cfg, int seed)
        {
            List<CloudArcStep> steps = new List<CloudArcStep>();
            double bMag = Math.Max(0.15, Math.Min(1.0, cfg.ArcBulge));
            double outSign = cfg.ArcOutward ? -1.0 : 1.0;
            double dLarge = Math.Max(cfg.LargeArcDia, 0.1);
            double dSmall = (cfg.WaveStyle == 2) ? dLarge : Math.Max(cfg.SmallArcDia, 0.1);

            if (cfg.WaveStyle == 1 || cfg.WaveStyle == 2)
            {
                double thL = 2.0 * Math.Asin(Math.Min(0.999, dLarge / (2.0 * radius)));
                double thS = 2.0 * Math.Asin(Math.Min(0.999, dSmall / (2.0 * radius)));
                double pairTh = thL + thS;
                int fullPairs = (int)Math.Floor((2.0 * Math.PI) / pairTh);
                double remTh = 2.0 * Math.PI - fullPairs * pairTh;

                if (fullPairs == 0)
                {
                    double chordL = 2.0 * radius * Math.Sin(Math.PI * (thL / pairTh));
                    double chordS = 2.0 * radius * Math.Sin(Math.PI * (thS / pairTh));
                    AppendAlternatingPairs(steps, 1, chordL, chordS, bMag, outSign, cfg.SmallFirst);
                }
                else if (remTh < 0.15 * pairTh)
                {
                    if (fullPairs > 1) AppendAlternatingPairs(steps, fullPairs - 1, dLarge, dSmall, bMag, outSign, cfg.SmallFirst);
                    double lastTh = pairTh + remTh;
                    double cL = 2.0 * radius * Math.Sin(0.5 * lastTh * (thL / pairTh));
                    double cS = 2.0 * radius * Math.Sin(0.5 * lastTh * (thS / pairTh));
                    AppendAlternatingPairs(steps, 1, cL, cS, bMag, outSign, cfg.SmallFirst);
                }
                else
                {
                    AppendAlternatingPairs(steps, fullPairs, dLarge, dSmall, bMag, outSign, cfg.SmallFirst);
                    double cL = 2.0 * radius * Math.Sin(0.5 * remTh * (thL / pairTh));
                    double cS = 2.0 * radius * Math.Sin(0.5 * remTh * (thS / pairTh));
                    AppendAlternatingPairs(steps, 1, cL, cS, bMag, outSign, cfg.SmallFirst);
                }
                return steps;
            }

            // 单向或随机
            double circum = 2.0 * Math.PI * radius;
            return BuildArcSteps(circum, true, cfg, seed);
        }

        /// <summary>
        /// 沿开放或闭合多点折线生成零间隙云线/波浪多段线（自动顺时针规范化闭合环）
        /// </summary>
        public static Polyline BuildPolylinePathCloud(IList<Point3d> rawPts, bool isClosed, CloudWaveConfig cfg, int seed)
        {
            if (rawPts == null || rawPts.Count < 2) return null;

            List<Point3d> pts = new List<Point3d>();
            foreach (Point3d p in rawPts)
            {
                if (pts.Count == 0 || pts[pts.Count - 1].DistanceTo(p) > 1e-6)
                {
                    pts.Add(p);
                }
            }
            if (isClosed && pts.Count >= 3 && pts[pts.Count - 1].DistanceTo(pts[0]) <= 1e-6)
            {
                pts.RemoveAt(pts.Count - 1);
            }
            if (pts.Count < (isClosed ? 3 : 2)) return null;

            // 若为闭合环，统一规范为顺时针方向，确保 ArcOutward=true 永远朝外凸
            if (isClosed)
            {
                double signedArea2 = 0.0;
                for (int i = 0; i < pts.Count; i++)
                {
                    Point3d a = pts[i];
                    Point3d b = pts[(i + 1) % pts.Count];
                    signedArea2 += (a.X * b.Y - b.X * a.Y);
                }
                if (signedArea2 > 0)
                {
                    pts.Reverse();
                }
            }

            using (Polyline basePath = new Polyline(pts.Count))
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    basePath.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
                }
                basePath.Closed = isClosed;
                basePath.Elevation = pts[0].Z;
                return BuildCurveCloudPolyline(basePath, true, cfg, seed);
            }
        }

        /// <summary>
        /// 沿任意已有 Curve（圆/圆弧/直线/多段线/椭圆/样条）生成零间隙云线/波浪多段线
        /// </summary>
        public static Polyline BuildCurveCloudPolyline(Curve curve, bool alreadyOrientedCw, CloudWaveConfig cfg, int seed)
        {
            if (curve == null) return null;

            Circle circle = curve as Circle;
            if (circle != null)
            {
                return BuildCircleCloudPolyline(circle.Center, circle.Normal, circle.Radius, cfg, seed);
            }

            double dStart = curve.GetDistanceAtParameter(curve.StartParam);
            double dEnd = curve.GetDistanceAtParameter(curve.EndParam);
            double totalLen = dEnd - dStart;
            if (totalLen <= 1e-5) return null;

            bool isClosed = curve.Closed;
            bool needReverse = false;
            if (isClosed && !alreadyOrientedCw)
            {
                // 采样判断闭合曲线绕向，确保顺时针方向使负凸度朝外
                int sampleN = 48;
                List<Point3d> sPts = new List<Point3d>(sampleN);
                for (int i = 0; i < sampleN; i++)
                {
                    double dist = dStart + totalLen * (i / (double)sampleN);
                    if (dist >= dEnd) dist = dEnd - 1e-7;
                    sPts.Add(curve.GetPointAtDist(dist));
                }
                double area2 = 0.0;
                for (int i = 0; i < sPts.Count; i++)
                {
                    Point3d a = sPts[i];
                    Point3d b = sPts[(i + 1) % sPts.Count];
                    area2 += (a.X * b.Y - b.X * a.Y);
                }
                if (area2 > 0) needReverse = true;
            }

            List<CloudArcStep> steps = BuildArcSteps(totalLen, isClosed, cfg, seed);
            if (steps.Count == 0) return null;

            double sumSpan = 0;
            foreach (CloudArcStep st in steps) sumSpan += st.Span;
            if (sumSpan <= 1e-6) return null;

            Polyline outPl = new Polyline(steps.Count + (isClosed ? 0 : 1));
            outPl.Elevation = curve.StartPoint.Z;

            double acc = 0.0;
            for (int i = 0; i < steps.Count; i++)
            {
                double frac = acc / sumSpan;
                double dist = needReverse ? (dEnd - totalLen * frac) : (dStart + totalLen * frac);
                if (dist < dStart) dist = dStart;
                if (dist > dEnd - 1e-7) dist = (i == 0 && needReverse) ? dEnd - 1e-7 : dEnd;
                Point3d pt = (i == 0 && !needReverse)
                    ? curve.StartPoint
                    : curve.GetPointAtDist(Math.Min(dEnd - 1e-7, Math.Max(dStart, dist)));

                outPl.AddVertexAt(i, new Point2d(pt.X, pt.Y), steps[i].Bulge, cfg.GlobalWidth, cfg.GlobalWidth);
                acc += steps[i].Span;
            }

            if (isClosed)
            {
                outPl.Closed = true;
            }
            else
            {
                Point3d lastPt = curve.EndPoint;
                outPl.AddVertexAt(steps.Count, new Point2d(lastPt.X, lastPt.Y), 0, cfg.GlobalWidth, cfg.GlobalWidth);
            }

            return outPl;
        }
    }

    // =========================================================================
    // 3. 海龙风格云线设置与实时预览窗体
    // =========================================================================
    public class CloudWavePreviewPanel : Panel
    {
        public CloudWaveConfig Config { get; set; }

        public CloudWavePreviewPanel()
        {
            DoubleBuffered = true;
            BackColor = WinColor.FromArgb(13, 16, 23);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int w = Width;
            int h = Height;

            using (Pen gridPen = new Pen(WinColor.FromArgb(24, 29, 39)))
            {
                for (int x = 22; x < w; x += 22) g.DrawLine(gridPen, x, 0, x, h);
                for (int y = 22; y < h; y += 22) g.DrawLine(gridPen, 0, y, w, y);
            }
            using (Pen borderPen = new Pen(WinColor.FromArgb(46, 54, 70)))
            {
                g.DrawRectangle(borderPen, 0, 0, w - 1, h - 1);
            }

            int splitX = (int)(w * 0.52);
            using (Pen sepPen = new Pen(WinColor.FromArgb(35, 42, 54)))
            {
                g.DrawLine(sepPen, splitX, 8, splitX, h - 8);
            }

            using (WinFont f = new WinFont("Microsoft YaHei UI", 8F))
            using (Brush br = new SolidBrush(WinColor.FromArgb(148, 163, 184)))
            {
                g.DrawString("矩形边界实时预览 (零间隙)", f, br, 10, 6);
                g.DrawString("圆环闭环实时预览 (零间隙)", f, br, splitX + 10, 6);
            }

            if (Config == null) return;

            // 1. 左侧矩形预览
            float rw = splitX - 58f;
            float rh = h - 62f;
            float rx0 = 29f;
            float ry0 = 36f;
            List<PointF> rectPts = new List<PointF>();
            rectPts.Add(new PointF(rx0, ry0));
            rectPts.Add(new PointF(rx0 + rw, ry0));
            rectPts.Add(new PointF(rx0 + rw, ry0 + rh));
            rectPts.Add(new PointF(rx0, ry0 + rh));

            // 计算演示尺度使预览保持直观比例
            double scale = 1.0;
            double perim = 2.0 * (rw + rh);
            CloudWaveConfig demoCfg = Config.Clone();
            double targetDemoPerim = Math.Max(demoCfg.LargeArcDia + demoCfg.SmallArcDia, 50.0) * 6.0;
            if (demoCfg.FitMode != 0)
            {
                scale = perim / targetDemoPerim;
                demoCfg.LargeArcDia = Math.Max(8.0, demoCfg.LargeArcDia * scale);
                demoCfg.SmallArcDia = Math.Max(4.0, demoCfg.SmallArcDia * scale);
            }
            else
            {
                demoCfg.AutoSegmentCount = Math.Min(32, Math.Max(12, demoCfg.AutoSegmentCount));
            }

            using (Pen rectPen = new Pen(WinColor.FromArgb(248, 113, 113), 1.5F))
            {
                DrawClosedPolyCloudPreview(g, rectPen, rectPts, demoCfg, 17);
            }

            // 2. 右侧圆环预览
            float cx = splitX + (w - splitX) * 0.5f;
            float cy = h * 0.56f;
            float rad = Math.Min((w - splitX) * 0.32f, h * 0.31f);
            using (Pen circlePen = new Pen(WinColor.FromArgb(96, 165, 250), 1.5F))
            {
                DrawCircleCloudPreview(g, circlePen, cx, cy, rad, demoCfg, 17);
            }
        }

        private static void DrawClosedPolyCloudPreview(Graphics g, Pen pen, List<PointF> corners, CloudWaveConfig cfg, int seed)
        {
            double perim = 0;
            for (int i = 0; i < corners.Count; i++)
            {
                PointF a = corners[i];
                PointF b = corners[(i + 1) % corners.Count];
                perim += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            }
            List<CloudArcStep> steps = CloudWaveGeometryEngine.BuildArcSteps(perim, true, cfg, seed);
            if (steps.Count == 0) return;

            double sum = 0;
            foreach (CloudArcStep s in steps) sum += s.Span;

            List<PointF> pts = new List<PointF>(steps.Count);
            double acc = 0;
            for (int i = 0; i < steps.Count; i++)
            {
                pts.Add(SampleClosedPolygonAtDist(corners, perim * (acc / sum)));
                acc += steps[i].Span;
            }
            for (int i = 0; i < steps.Count; i++)
            {
                PointF p0 = pts[i];
                PointF p1 = pts[(i + 1) % pts.Count];
                DrawScreenBulgeArc(g, pen, p0, p1, steps[i].Bulge);
            }
        }

        private static void DrawCircleCloudPreview(Graphics g, Pen pen, float cx, float cy, float r, CloudWaveConfig cfg, int seed)
        {
            double circum = 2.0 * Math.PI * r;
            CloudWaveConfig cCfg = cfg.Clone();
            if (cCfg.FitMode != 0)
            {
                cCfg.LargeArcDia = Math.Max(8.0, Math.Min(r * 0.85, cCfg.LargeArcDia * 0.68));
                cCfg.SmallArcDia = Math.Max(4.0, Math.Min(r * 0.65, cCfg.SmallArcDia * 0.68));
            }
            List<CloudArcStep> steps = CloudWaveGeometryEngine.BuildArcSteps(circum, true, cCfg, seed);
            if (steps.Count == 0) return;
            double sum = 0;
            foreach (CloudArcStep s in steps) sum += s.Span;

            List<PointF> pts = new List<PointF>(steps.Count);
            double ang = -Math.PI * 0.5;
            for (int i = 0; i < steps.Count; i++)
            {
                pts.Add(new PointF((float)(cx + r * Math.Cos(ang)), (float)(cy + r * Math.Sin(ang))));
                ang += 2.0 * Math.PI * (steps[i].Span / sum);
            }
            for (int i = 0; i < steps.Count; i++)
            {
                DrawScreenBulgeArc(g, pen, pts[i], pts[(i + 1) % pts.Count], steps[i].Bulge);
            }
        }

        private static PointF SampleClosedPolygonAtDist(List<PointF> corners, double dist)
        {
            double rem = dist;
            for (int i = 0; i < corners.Count; i++)
            {
                PointF a = corners[i];
                PointF b = corners[(i + 1) % corners.Count];
                double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                if (rem <= len || i == corners.Count - 1)
                {
                    double t = len > 1e-6 ? Math.Max(0, Math.Min(1, rem / len)) : 0;
                    return new PointF((float)(a.X + (b.X - a.X) * t), (float)(a.Y + (b.Y - a.Y) * t));
                }
                rem -= len;
            }
            return corners[0];
        }

        private static void DrawScreenBulgeArc(Graphics g, Pen pen, PointF p0, PointF p1, double cadBulge)
        {
            // 屏幕坐标 Y 轴向下，将 CAD (X右, Y上) 下的局部凸度反转映射为屏幕弧线
            if (Math.Abs(cadBulge) < 0.005)
            {
                g.DrawLine(pen, p0, p1);
                return;
            }
            int segs = 12;
            PointF prev = p0;
            for (int i = 1; i <= segs; i++)
            {
                Point2d mp = LinetypeGeometryHelper.EvaluateBulgePoint(p0.X, -p0.Y, p1.X, -p1.Y, cadBulge, i / (double)segs);
                PointF cur = new PointF((float)mp.X, (float)(-mp.Y));
                g.DrawLine(pen, prev, cur);
                prev = cur;
            }
        }
    }

    public class CloudWaveSettingsForm : Form
    {
        private readonly Document _doc;
        public CloudWaveConfig ResultConfig { get; private set; }

        private ComboBox cmbWaveStyle;
        private RadioButton rbFitAuto;
        private RadioButton rbFitUniformA;
        private RadioButton rbFitStrictB;

        private NumericUpDown numAutoSegs;
        private NumericUpDown numLargeDia;
        private NumericUpDown numSmallDia;
        private NumericUpDown numArcBulge;

        private RadioButton rbDirOutward;
        private RadioButton rbDirInward;
        private RadioButton rbOrderLargeFirst;
        private RadioButton rbOrderSmallFirst;

        private TextBox txtLayer;
        private ComboBox cmbColor;
        private NumericUpDown numLineWidth;
        private CheckBox chkDeleteSource;

        private CheckBox chkEnableAnno;
        private TextBox txtAnnoText;
        private NumericUpDown numAnnoTextH;
        private NumericUpDown numAnnoBoxW;
        private NumericUpDown numAnnoBoxH;
        private CheckBox chkInsertTriangle;
        private TextBox txtTriText;
        private NumericUpDown numTriSize;

        private CloudWavePreviewPanel pnlPreview;

        public CloudWaveSettingsForm(Document doc, CloudWaveConfig initial)
        {
            _doc = doc;
            ResultConfig = (initial ?? new CloudWaveConfig()).Clone();
            BuildUI();
            LoadFromConfig(ResultConfig);
            SyncPreview();
        }

        private void BuildUI()
        {
            Text = "XY 工具箱 · 云线 / 波浪多段线设置 (XYYX)";
            Size = new Size(650, 685);
            MinimumSize = new Size(650, 685);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            BackColor = WinColor.FromArgb(22, 25, 31);
            ForeColor = WinColor.FromArgb(238, 242, 248);
            Font = new WinFont("Microsoft YaHei UI", 9F);

            // 顶部标题
            Panel pnlTop = new Panel();
            pnlTop.Dock = DockStyle.Top;
            pnlTop.Height = 46;
            pnlTop.BackColor = WinColor.FromArgb(30, 35, 45);
            Controls.Add(pnlTop);

            Label lblHead = new Label();
            lblHead.Text = "☁️ 智能云线 / 大小反弧波浪设置";
            lblHead.Font = new WinFont("Microsoft YaHei UI", 11F, FontStyle.Bold);
            lblHead.ForeColor = WinColor.White;
            lblHead.Location = new Point(16, 5);
            lblHead.AutoSize = true;
            pnlTop.Controls.Add(lblHead);

            Label lblSub = new Label();
            lblSub.Text = "实体多段线圆弧生成（100% 零间隙相连），支持精确大/小弧直径、方向选择及 A/B 闭合方式";
            lblSub.Font = new WinFont("Microsoft YaHei UI", 8.2F);
            lblSub.ForeColor = WinColor.FromArgb(148, 163, 184);
            lblSub.Location = new Point(18, 25);
            lblSub.AutoSize = true;
            pnlTop.Controls.Add(lblSub);

            // 1. 样式与闭合模式区
            Panel pnlCore = new Panel();
            pnlCore.Location = new Point(14, 56);
            pnlCore.Size = new Size(606, 178);
            pnlCore.BackColor = WinColor.FromArgb(28, 32, 40);
            Controls.Add(pnlCore);

            AddLbl(pnlCore, "云线波形样式:", 12, 15);
            cmbWaveStyle = new ComboBox();
            cmbWaveStyle.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbWaveStyle.Location = new Point(108, 11);
            cmbWaveStyle.Size = new Size(216, 26);
            cmbWaveStyle.BackColor = WinColor.FromArgb(18, 21, 27);
            cmbWaveStyle.ForeColor = WinColor.White;
            cmbWaveStyle.Items.Add("单向云线弧 (全外凸/全内凹 · 海龙款)");
            cmbWaveStyle.Items.Add("大小反弧波浪 (大弧+小弧正反交替)");
            cmbWaveStyle.Items.Add("对称反弧波浪 (等大一上一下交替)");
            cmbWaveStyle.Items.Add("随机云线弧 (最小~最大弧径随机)");
            cmbWaveStyle.SelectedIndexChanged += delegate { OnControlChanged(); };
            pnlCore.Controls.Add(cmbWaveStyle);

            AddLbl(pnlCore, "凸度饱满度:", 342, 15);
            numArcBulge = AddNum(pnlCore, 424, 11, 74, 0.15m, 1.00m, 0.85m, 2, 0.05m);
            AddLbl(pnlCore, "(1.0=半圆)", 504, 15, WinColor.FromArgb(148, 163, 184));

            AddLbl(pnlCore, "长度适配方式:", 12, 49);
            rbFitAuto = new RadioButton();
            rbFitAuto.Text = "自动分段";
            rbFitAuto.Location = new Point(108, 47);
            rbFitAuto.AutoSize = true;
            rbFitAuto.CheckedChanged += delegate { OnControlChanged(); };
            pnlCore.Controls.Add(rbFitAuto);

            rbFitUniformA = new RadioButton();
            rbFitUniformA.Text = "A.整周期均分闭环(零残段)";
            rbFitUniformA.Location = new Point(206, 47);
            rbFitUniformA.AutoSize = true;
            rbFitUniformA.ForeColor = WinColor.FromArgb(147, 197, 253);
            rbFitUniformA.CheckedChanged += delegate { OnControlChanged(); };
            pnlCore.Controls.Add(rbFitUniformA);

            rbFitStrictB = new RadioButton();
            rbFitStrictB.Text = "B.严格定径(末尾补齐收尾)";
            rbFitStrictB.Location = new Point(400, 47);
            rbFitStrictB.AutoSize = true;
            rbFitStrictB.ForeColor = WinColor.FromArgb(134, 239, 172);
            rbFitStrictB.CheckedChanged += delegate { OnControlChanged(); };
            pnlCore.Controls.Add(rbFitStrictB);

            AddLbl(pnlCore, "大圆弧直径:", 12, 83);
            numLargeDia = AddNum(pnlCore, 108, 79, 96, 0.5m, 100000m, 300m, 2, 10m);

            AddLbl(pnlCore, "小圆弧直径:", 220, 83);
            numSmallDia = AddNum(pnlCore, 306, 79, 96, 0.5m, 100000m, 150m, 2, 10m);

            AddLbl(pnlCore, "自动总段数:", 418, 83);
            numAutoSegs = AddNum(pnlCore, 504, 79, 86, 6m, 300m, 50m, 0, 2m);

            // 方向选择区
            Panel pnlDir1 = new Panel();
            pnlDir1.Location = new Point(12, 114);
            pnlDir1.Size = new Size(286, 54);
            pnlDir1.BackColor = WinColor.FromArgb(22, 26, 33);
            pnlCore.Controls.Add(pnlDir1);

            AddLbl(pnlDir1, "凹凸方向:", 8, 7, WinColor.FromArgb(148, 163, 184));
            rbDirOutward = new RadioButton();
            rbDirOutward.Text = "大弧朝外 / 单向全外凸";
            rbDirOutward.Location = new Point(12, 28);
            rbDirOutward.AutoSize = true;
            rbDirOutward.CheckedChanged += delegate { OnControlChanged(); };
            pnlDir1.Controls.Add(rbDirOutward);

            rbDirInward = new RadioButton();
            rbDirInward.Text = "大弧朝内 / 内凹";
            rbDirInward.Location = new Point(172, 28);
            rbDirInward.AutoSize = true;
            rbDirInward.CheckedChanged += delegate { OnControlChanged(); };
            pnlDir1.Controls.Add(rbDirInward);

            Panel pnlDir2 = new Panel();
            pnlDir2.Location = new Point(308, 114);
            pnlDir2.Size = new Size(286, 54);
            pnlDir2.BackColor = WinColor.FromArgb(22, 26, 33);
            pnlCore.Controls.Add(pnlDir2);

            AddLbl(pnlDir2, "大小弧先后顺序:", 8, 7, WinColor.FromArgb(148, 163, 184));
            rbOrderLargeFirst = new RadioButton();
            rbOrderLargeFirst.Text = "先画大弧 → 后小弧";
            rbOrderLargeFirst.Location = new Point(12, 28);
            rbOrderLargeFirst.AutoSize = true;
            rbOrderLargeFirst.CheckedChanged += delegate { OnControlChanged(); };
            pnlDir2.Controls.Add(rbOrderLargeFirst);

            rbOrderSmallFirst = new RadioButton();
            rbOrderSmallFirst.Text = "先画小弧 → 后大弧";
            rbOrderSmallFirst.Location = new Point(150, 28);
            rbOrderSmallFirst.AutoSize = true;
            rbOrderSmallFirst.CheckedChanged += delegate { OnControlChanged(); };
            pnlDir2.Controls.Add(rbOrderSmallFirst);

            // 2. 图层颜色与转换选项
            Panel pnlAttr = new Panel();
            pnlAttr.Location = new Point(14, 242);
            pnlAttr.Size = new Size(606, 74);
            pnlAttr.BackColor = WinColor.FromArgb(28, 32, 40);
            Controls.Add(pnlAttr);

            AddLbl(pnlAttr, "指定图层:", 12, 13);
            txtLayer = new TextBox();
            txtLayer.Location = new Point(82, 10);
            txtLayer.Size = new Size(138, 24);
            txtLayer.BackColor = WinColor.FromArgb(18, 21, 27);
            txtLayer.ForeColor = WinColor.White;
            txtLayer.BorderStyle = BorderStyle.FixedSingle;
            pnlAttr.Controls.Add(txtLayer);

            Button btnPickLayer = new Button();
            btnPickLayer.Text = "拾取";
            btnPickLayer.Location = new Point(226, 9);
            btnPickLayer.Size = new Size(50, 26);
            btnPickLayer.FlatStyle = FlatStyle.Flat;
            btnPickLayer.BackColor = WinColor.FromArgb(45, 53, 68);
            btnPickLayer.ForeColor = WinColor.White;
            btnPickLayer.FlatAppearance.BorderSize = 0;
            btnPickLayer.Cursor = Cursors.Hand;
            btnPickLayer.Click += delegate { PickLayerFromDrawing(); };
            pnlAttr.Controls.Add(btnPickLayer);

            AddLbl(pnlAttr, "颜色:", 292, 13);
            cmbColor = new ComboBox();
            cmbColor.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbColor.Location = new Point(332, 10);
            cmbColor.Size = new Size(110, 26);
            cmbColor.BackColor = WinColor.FromArgb(18, 21, 27);
            cmbColor.ForeColor = WinColor.White;
            cmbColor.Items.Add("随层(ByLayer)");
            cmbColor.Items.Add("1 - 红色");
            cmbColor.Items.Add("2 - 黄色");
            cmbColor.Items.Add("3 - 绿色");
            cmbColor.Items.Add("4 - 青色");
            cmbColor.Items.Add("5 - 蓝色");
            cmbColor.Items.Add("6 - 洋红");
            cmbColor.Items.Add("7 - 白/黑");
            pnlAttr.Controls.Add(cmbColor);

            AddLbl(pnlAttr, "全局线宽:", 456, 13);
            numLineWidth = AddNum(pnlAttr, 522, 10, 72, 0m, 500m, 0m, 1, 1m);

            AddLbl(pnlAttr, "(图层留空则使用当前图层)", 82, 43, WinColor.FromArgb(125, 211, 252));
            chkDeleteSource = new CheckBox();
            chkDeleteSource.Text = "「选边线转换(X)」时删除原边界线";
            chkDeleteSource.Location = new Point(332, 41);
            chkDeleteSource.AutoSize = true;
            chkDeleteSource.ForeColor = WinColor.FromArgb(203, 213, 225);
            pnlAttr.Controls.Add(chkDeleteSource);

            // 3. 可选批注与三角标识区（第3项可选）
            Panel pnlAnno = new Panel();
            pnlAnno.Location = new Point(14, 324);
            pnlAnno.Size = new Size(606, 98);
            pnlAnno.BackColor = WinColor.FromArgb(28, 32, 40);
            Controls.Add(pnlAnno);

            chkEnableAnno = new CheckBox();
            chkEnableAnno.Text = "绘制后添加审图标注框 (可选)";
            chkEnableAnno.Location = new Point(12, 9);
            chkEnableAnno.AutoSize = true;
            chkEnableAnno.ForeColor = WinColor.FromArgb(253, 224, 71);
            chkEnableAnno.CheckedChanged += delegate { UpdateAnnoEnableState(); };
            pnlAnno.Controls.Add(chkEnableAnno);

            chkInsertTriangle = new CheckBox();
            chkInsertTriangle.Text = "附带插入三角修改标识";
            chkInsertTriangle.Location = new Point(250, 9);
            chkInsertTriangle.AutoSize = true;
            chkInsertTriangle.ForeColor = WinColor.FromArgb(253, 224, 71);
            chkInsertTriangle.CheckedChanged += delegate { UpdateAnnoEnableState(); };
            pnlAnno.Controls.Add(chkInsertTriangle);

            AddLbl(pnlAnno, "批注文字:", 12, 39);
            txtAnnoText = new TextBox();
            txtAnnoText.Location = new Point(82, 36);
            txtAnnoText.Size = new Size(138, 24);
            txtAnnoText.BackColor = WinColor.FromArgb(18, 21, 27);
            txtAnnoText.ForeColor = WinColor.White;
            txtAnnoText.BorderStyle = BorderStyle.FixedSingle;
            pnlAnno.Controls.Add(txtAnnoText);

            AddLbl(pnlAnno, "字高:", 234, 39);
            numAnnoTextH = AddNum(pnlAnno, 272, 36, 72, 1m, 5000m, 120m, 1, 10m);

            AddLbl(pnlAnno, "框宽:", 358, 39);
            numAnnoBoxW = AddNum(pnlAnno, 396, 36, 72, 10m, 50000m, 1000m, 0, 50m);

            AddLbl(pnlAnno, "框高:", 480, 39);
            numAnnoBoxH = AddNum(pnlAnno, 518, 36, 74, 10m, 50000m, 500m, 0, 50m);

            AddLbl(pnlAnno, "三角编号:", 12, 68);
            txtTriText = new TextBox();
            txtTriText.Location = new Point(82, 65);
            txtTriText.Size = new Size(64, 24);
            txtTriText.BackColor = WinColor.FromArgb(18, 21, 27);
            txtTriText.ForeColor = WinColor.White;
            txtTriText.BorderStyle = BorderStyle.FixedSingle;
            pnlAnno.Controls.Add(txtTriText);

            AddLbl(pnlAnno, "三角边长:", 164, 68);
            numTriSize = AddNum(pnlAnno, 234, 65, 82, 10m, 50000m, 350m, 0, 20m);

            Button btnMeasureBox = new Button();
            btnMeasureBox.Text = "📐 图面量取框尺寸";
            btnMeasureBox.Location = new Point(456, 64);
            btnMeasureBox.Size = new Size(136, 26);
            btnMeasureBox.FlatStyle = FlatStyle.Flat;
            btnMeasureBox.BackColor = WinColor.FromArgb(45, 53, 68);
            btnMeasureBox.ForeColor = WinColor.White;
            btnMeasureBox.FlatAppearance.BorderSize = 0;
            btnMeasureBox.Cursor = Cursors.Hand;
            btnMeasureBox.Click += delegate { MeasureBoxOnDrawing(); };
            pnlAnno.Controls.Add(btnMeasureBox);

            // 4. 实时预览区
            pnlPreview = new CloudWavePreviewPanel();
            pnlPreview.Location = new Point(14, 430);
            pnlPreview.Size = new Size(606, 152);
            Controls.Add(pnlPreview);

            // 5. 底部按钮
            int by = 594;
            Button btnReset = new Button();
            btnReset.Text = "恢复默认";
            btnReset.Location = new Point(14, by);
            btnReset.Size = new Size(100, 38);
            btnReset.FlatStyle = FlatStyle.Flat;
            btnReset.BackColor = WinColor.FromArgb(45, 53, 68);
            btnReset.ForeColor = WinColor.White;
            btnReset.FlatAppearance.BorderSize = 0;
            btnReset.Cursor = Cursors.Hand;
            btnReset.Click += delegate
            {
                LoadFromConfig(new CloudWaveConfig());
                SyncPreview();
            };
            Controls.Add(btnReset);

            Button btnOk = new Button();
            btnOk.Text = "✅ 确定并继续绘制";
            btnOk.Location = new Point(338, by);
            btnOk.Size = new Size(176, 38);
            btnOk.FlatStyle = FlatStyle.Flat;
            btnOk.BackColor = WinColor.FromArgb(22, 163, 74);
            btnOk.ForeColor = WinColor.White;
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.Font = new WinFont("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            btnOk.Cursor = Cursors.Hand;
            btnOk.Click += delegate
            {
                ResultConfig = CollectConfig();
                CloudWaveConfigStore.Save(ResultConfig);
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnOk);

            Button btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Location = new Point(526, by);
            btnCancel.Size = new Size(94, 38);
            btnCancel.FlatStyle = FlatStyle.Flat;
            btnCancel.BackColor = WinColor.FromArgb(40, 46, 58);
            btnCancel.ForeColor = WinColor.FromArgb(203, 213, 225);
            btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.Cursor = Cursors.Hand;
            btnCancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(btnCancel);
        }

        private void AddLbl(Panel p, string txt, int x, int y, WinColor? col = null)
        {
            Label l = new Label();
            l.Text = txt;
            l.Location = new Point(x, y);
            l.AutoSize = true;
            if (col.HasValue) l.ForeColor = col.Value;
            p.Controls.Add(l);
        }

        private NumericUpDown AddNum(Panel p, int x, int y, int w, decimal min, decimal max, decimal val, int dec, decimal inc)
        {
            NumericUpDown num = new NumericUpDown();
            num.Location = new Point(x, y);
            num.Size = new Size(w, 24);
            num.Minimum = min;
            num.Maximum = max;
            num.DecimalPlaces = dec;
            num.Increment = inc;
            num.Value = Math.Max(min, Math.Min(max, val));
            num.BackColor = WinColor.FromArgb(18, 21, 27);
            num.ForeColor = WinColor.White;
            num.ValueChanged += delegate { OnControlChanged(); };
            p.Controls.Add(num);
            return num;
        }

        private void LoadFromConfig(CloudWaveConfig cfg)
        {
            cmbWaveStyle.SelectedIndex = Math.Max(0, Math.Min(3, cfg.WaveStyle));
            if (cfg.FitMode == 0) rbFitAuto.Checked = true;
            else if (cfg.FitMode == 2) rbFitStrictB.Checked = true;
            else rbFitUniformA.Checked = true;

            numAutoSegs.Value = Math.Max(numAutoSegs.Minimum, Math.Min(numAutoSegs.Maximum, cfg.AutoSegmentCount));
            numLargeDia.Value = Math.Max(numLargeDia.Minimum, Math.Min(numLargeDia.Maximum, (decimal)cfg.LargeArcDia));
            numSmallDia.Value = Math.Max(numSmallDia.Minimum, Math.Min(numSmallDia.Maximum, (decimal)cfg.SmallArcDia));
            numArcBulge.Value = Math.Max(numArcBulge.Minimum, Math.Min(numArcBulge.Maximum, (decimal)cfg.ArcBulge));

            rbDirOutward.Checked = cfg.ArcOutward;
            rbDirInward.Checked = !cfg.ArcOutward;
            rbOrderLargeFirst.Checked = !cfg.SmallFirst;
            rbOrderSmallFirst.Checked = cfg.SmallFirst;

            txtLayer.Text = cfg.LayerName ?? "";
            int cIdx = 0;
            if (cfg.ColorIndex >= 1 && cfg.ColorIndex <= 7) cIdx = cfg.ColorIndex;
            cmbColor.SelectedIndex = cIdx;
            numLineWidth.Value = Math.Max(numLineWidth.Minimum, Math.Min(numLineWidth.Maximum, (decimal)cfg.GlobalWidth));
            chkDeleteSource.Checked = cfg.DeleteSourceOnConvert;

            chkEnableAnno.Checked = cfg.EnableAnnotation;
            txtAnnoText.Text = cfg.AnnotationText ?? "待修改";
            numAnnoTextH.Value = Math.Max(numAnnoTextH.Minimum, Math.Min(numAnnoTextH.Maximum, (decimal)cfg.AnnotationTextHeight));
            numAnnoBoxW.Value = Math.Max(numAnnoBoxW.Minimum, Math.Min(numAnnoBoxW.Maximum, (decimal)cfg.AnnotationBoxWidth));
            numAnnoBoxH.Value = Math.Max(numAnnoBoxH.Minimum, Math.Min(numAnnoBoxH.Maximum, (decimal)cfg.AnnotationBoxHeight));
            chkInsertTriangle.Checked = cfg.InsertTriangle;
            txtTriText.Text = cfg.TriangleTagText ?? "1";
            numTriSize.Value = Math.Max(numTriSize.Minimum, Math.Min(numTriSize.Maximum, (decimal)cfg.TriangleSize));

            UpdateControlEnableStates();
            UpdateAnnoEnableState();
        }

        private CloudWaveConfig CollectConfig()
        {
            CloudWaveConfig cfg = new CloudWaveConfig();
            cfg.WaveStyle = cmbWaveStyle.SelectedIndex >= 0 ? cmbWaveStyle.SelectedIndex : 1;
            cfg.FitMode = rbFitAuto.Checked ? 0 : (rbFitStrictB.Checked ? 2 : 1);
            cfg.AutoSegmentCount = (int)numAutoSegs.Value;
            cfg.LargeArcDia = (double)numLargeDia.Value;
            cfg.SmallArcDia = (double)numSmallDia.Value;
            cfg.ArcBulge = (double)numArcBulge.Value;
            cfg.ArcOutward = rbDirOutward.Checked;
            cfg.SmallFirst = rbOrderSmallFirst.Checked;

            cfg.LayerName = (txtLayer.Text ?? "").Trim();
            cfg.ColorIndex = cmbColor.SelectedIndex == 0 ? -1 : cmbColor.SelectedIndex;
            cfg.GlobalWidth = (double)numLineWidth.Value;
            cfg.DeleteSourceOnConvert = chkDeleteSource.Checked;

            cfg.EnableAnnotation = chkEnableAnno.Checked;
            cfg.AnnotationText = txtAnnoText.Text ?? "";
            cfg.AnnotationTextHeight = (double)numAnnoTextH.Value;
            cfg.AnnotationBoxWidth = (double)numAnnoBoxW.Value;
            cfg.AnnotationBoxHeight = (double)numAnnoBoxH.Value;
            cfg.AnnotationColorIndex = cfg.ColorIndex > 0 ? cfg.ColorIndex : 1;
            cfg.InsertTriangle = chkInsertTriangle.Checked;
            cfg.TriangleTagText = txtTriText.Text ?? "1";
            cfg.TriangleSize = (double)numTriSize.Value;
            return cfg;
        }

        private void OnControlChanged()
        {
            UpdateControlEnableStates();
            SyncPreview();
        }

        private void UpdateControlEnableStates()
        {
            if (cmbWaveStyle == null || numLargeDia == null) return;
            int style = cmbWaveStyle.SelectedIndex;
            bool isAuto = rbFitAuto.Checked;
            numAutoSegs.Enabled = isAuto;
            numLargeDia.Enabled = !isAuto;
            numSmallDia.Enabled = !isAuto && (style == 1 || style == 3);
            rbOrderLargeFirst.Enabled = (style == 1);
            rbOrderSmallFirst.Enabled = (style == 1);
        }

        private void UpdateAnnoEnableState()
        {
            if (chkEnableAnno == null) return;
            bool enA = chkEnableAnno.Checked;
            txtAnnoText.Enabled = enA;
            numAnnoTextH.Enabled = enA;
            numAnnoBoxW.Enabled = enA;
            numAnnoBoxH.Enabled = enA;

            bool enT = chkInsertTriangle.Checked;
            txtTriText.Enabled = enT;
            numTriSize.Enabled = enT;
        }

        private void SyncPreview()
        {
            if (pnlPreview == null) return;
            pnlPreview.Config = CollectConfig();
            pnlPreview.Invalidate();
        }

        private void PickLayerFromDrawing()
        {
            if (_doc == null) return;
            using (_doc.Editor.StartUserInteraction(this))
            {
                PromptEntityOptions peo = new PromptEntityOptions("\n点选图面图元以拾取其图层名称: ");
                PromptEntityResult per = _doc.Editor.GetEntity(peo);
                if (per.Status != PromptStatus.OK) return;
                using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
                {
                    Entity ent = tr.GetObject(per.ObjectId, OpenMode.ForRead) as Entity;
                    if (ent != null) txtLayer.Text = ent.Layer;
                    tr.Commit();
                }
            }
        }

        private void MeasureBoxOnDrawing()
        {
            if (_doc == null) return;
            using (_doc.Editor.StartUserInteraction(this))
            {
                PromptPointResult p1 = _doc.Editor.GetPoint("\n点取批注参考矩形第一角点: ");
                if (p1.Status != PromptStatus.OK) return;
                PromptCornerOptions pco = new PromptCornerOptions("\n点取对角点: ", p1.Value);
                PromptPointResult p2 = _doc.Editor.GetCorner(pco);
                if (p2.Status != PromptStatus.OK) return;
                double w = Math.Abs(p2.Value.X - p1.Value.X);
                double h = Math.Abs(p2.Value.Y - p1.Value.Y);
                if (w > 1) numAnnoBoxW.Value = Math.Max(numAnnoBoxW.Minimum, Math.Min(numAnnoBoxW.Maximum, (decimal)Math.Round(w, 0)));
                if (h > 1) numAnnoBoxH.Value = Math.Max(numAnnoBoxH.Minimum, Math.Min(numAnnoBoxH.Maximum, (decimal)Math.Round(h, 0)));
            }
        }
    }

    // =========================================================================
    // 4. CAD 命令入口与交互绘制逻辑 (XYYX / XYCLOUD / XYYX_CFG)
    // =========================================================================
    public class CloudWaveCommands
    {
        [CommandMethod("XYYX")]
        public void CmdCloudWave()
        {
            RunCloudWaveInteractive();
        }

        [CommandMethod("XYCLOUD")]
        public void CmdCloudWaveAlias()
        {
            RunCloudWaveInteractive();
        }

        [CommandMethod("XYYX_CFG")]
        public void CmdCloudWaveSettings()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            CloudWaveConfig cfg = CloudWaveConfigStore.Load();
            using (CloudWaveSettingsForm dlg = new CloudWaveSettingsForm(doc, cfg))
            {
                AcadApp.ShowModalDialog(dlg);
            }
        }

        private static void RunCloudWaveInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            CloudWaveConfig cfg = CloudWaveConfigStore.Load();
            int seed = Environment.TickCount;

            while (true)
            {
                PrintStatusBanner(ed, cfg);
                PromptPointOptions ppo = new PromptPointOptions(
                    "\n指定云线矩形第一角点或 [设置(S)/画圆(A)/逐点绘制(D)/选边线转换(X)/翻转方向(F)]: ");
                ppo.Keywords.Add("S", "S", "设置(S)");
                ppo.Keywords.Add("A", "A", "画圆(A)");
                ppo.Keywords.Add("D", "D", "逐点绘制(D)");
                ppo.Keywords.Add("X", "X", "选边线转换(X)");
                ppo.Keywords.Add("F", "F", "翻转方向(F)");

                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None)
                {
                    return;
                }

                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = ppr.StringResult;
                    if (kw == "S")
                    {
                        using (CloudWaveSettingsForm dlg = new CloudWaveSettingsForm(doc, cfg))
                        {
                            if (AcadApp.ShowModalDialog(dlg) == DialogResult.OK)
                            {
                                cfg = dlg.ResultConfig;
                            }
                        }
                        continue;
                    }
                    if (kw == "F")
                    {
                        cfg.ArcOutward = !cfg.ArcOutward;
                        CloudWaveConfigStore.Save(cfg);
                        ed.WriteMessage("\n[XY云线] 已翻转为：{0}。\n", cfg.ArcOutward ? "大弧朝外 / 单向全外凸" : "大弧朝内 / 内凹");
                        continue;
                    }
                    if (kw == "A")
                    {
                        DrawCircleCloud(doc, cfg, ++seed);
                        break;
                    }
                    if (kw == "D")
                    {
                        DrawByPointsCloud(doc, cfg, ++seed);
                        break;
                    }
                    if (kw == "X")
                    {
                        ConvertEntitiesToCloud(doc, cfg, ++seed);
                        break;
                    }
                    continue;
                }

                if (ppr.Status == PromptStatus.OK)
                {
                    PromptCornerOptions pco = new PromptCornerOptions("\n指定矩形对角点: ", ppr.Value);
                    PromptPointResult p2 = ed.GetCorner(pco);
                    if (p2.Status != PromptStatus.OK) return;

                    double minX = Math.Min(ppr.Value.X, p2.Value.X);
                    double maxX = Math.Max(ppr.Value.X, p2.Value.X);
                    double minY = Math.Min(ppr.Value.Y, p2.Value.Y);
                    double maxY = Math.Max(ppr.Value.Y, p2.Value.Y);
                    if (maxX - minX < 1e-4 || maxY - minY < 1e-4)
                    {
                        ed.WriteMessage("\n[XY云线] 矩形范围过小，已取消。\n");
                        return;
                    }

                    // 顺时针矩形顶点
                    List<Point3d> corners = new List<Point3d>
                    {
                        new Point3d(minX, maxY, ppr.Value.Z),
                        new Point3d(maxX, maxY, ppr.Value.Z),
                        new Point3d(maxX, minY, ppr.Value.Z),
                        new Point3d(minX, minY, ppr.Value.Z)
                    };
                    Polyline pl = CloudWaveGeometryEngine.BuildPolylinePathCloud(corners, true, cfg, ++seed);
                    if (pl != null)
                    {
                        CommitCloudPolylines(doc, new List<Polyline> { pl }, cfg, null);
                        ed.WriteMessage("\n[XY云线] 已生成零间隙矩形云线（{0} 段圆弧）。\n", pl.NumberOfVertices);
                        PlaceOptionalAnnotations(doc, cfg, new Point3d(maxX, maxY, ppr.Value.Z));
                    }
                    break;
                }
            }
        }

        private static void PrintStatusBanner(Editor ed, CloudWaveConfig cfg)
        {
            string styleName = "单向云线";
            if (cfg.WaveStyle == 1) styleName = "大小反弧";
            else if (cfg.WaveStyle == 2) styleName = "对称反弧";
            else if (cfg.WaveStyle == 3) styleName = "随机云线";

            string modeStr = cfg.FitMode == 0
                ? string.Format("自动({0}段)", cfg.AutoSegmentCount)
                : (cfg.FitMode == 2
                    ? string.Format("B.严格定径(大弧={0:0.##},小弧={1:0.##})", cfg.LargeArcDia, cfg.SmallArcDia)
                    : string.Format("A.整周期均分(大弧={0:0.##},小弧={1:0.##})", cfg.LargeArcDia, cfg.SmallArcDia));

            ed.WriteMessage("\n[XY云线] 样式={0} | 模式={1} | 凸度={2:0.##} | 方向={3}",
                styleName, modeStr, cfg.ArcBulge, cfg.ArcOutward ? "朝外凸" : "朝内凹");
        }

        private static void DrawCircleCloud(Document doc, CloudWaveConfig cfg, int seed)
        {
            Editor ed = doc.Editor;
            PromptPointResult pc = ed.GetPoint("\n指定云线圆心: ");
            if (pc.Status != PromptStatus.OK) return;

            PromptDistanceOptions pdo = new PromptDistanceOptions("\n指定圆半径 [按直径输入(D)]: ");
            pdo.BasePoint = pc.Value;
            pdo.UseBasePoint = true;
            pdo.UseDashedLine = true;
            pdo.AllowZero = false;
            pdo.AllowNegative = false;
            pdo.Keywords.Add("D", "D", "按直径输入(D)");
            PromptDoubleResult pr = ed.GetDistance(pdo);

            double radius = 0;
            if (pr.Status == PromptStatus.Keyword && pr.StringResult == "D")
            {
                PromptDoubleOptions pdia = new PromptDoubleOptions("\n请输入圆的精确直径: ");
                pdia.AllowZero = false;
                pdia.AllowNegative = false;
                PromptDoubleResult pdr = ed.GetDouble(pdia);
                if (pdr.Status != PromptStatus.OK || pdr.Value <= 1e-4) return;
                radius = pdr.Value * 0.5;
            }
            else if (pr.Status == PromptStatus.OK && pr.Value > 1e-4)
            {
                radius = pr.Value;
            }
            else
            {
                return;
            }

            Polyline pl = CloudWaveGeometryEngine.BuildCircleCloudPolyline(pc.Value, Vector3d.ZAxis, radius, cfg, seed);
            if (pl != null)
            {
                CommitCloudPolylines(doc, new List<Polyline> { pl }, cfg, null);
                ed.WriteMessage("\n[XY云线] 已生成零间隙圆环云线（基准圆直径={0:F2}，共 {1} 段圆弧）。\n",
                    radius * 2.0, pl.NumberOfVertices);
                PlaceOptionalAnnotations(doc, cfg, new Point3d(pc.Value.X + radius, pc.Value.Y + radius, pc.Value.Z));
            }
        }

        private static void DrawByPointsCloud(Document doc, CloudWaveConfig cfg, int seed)
        {
            Editor ed = doc.Editor;
            List<Point3d> pts = new List<Point3d>();
            bool closed = false;

            while (true)
            {
                PromptPointOptions ppo = pts.Count == 0
                    ? new PromptPointOptions("\n指定云线起点: ")
                    : new PromptPointOptions(pts.Count >= 3
                        ? "\n下一点 [闭合(C)/回退(U)/翻转方向(F)/右键或回车完成]: "
                        : "\n下一点 [回退(U)/翻转方向(F)/右键或回车完成]: ");

                if (pts.Count > 0)
                {
                    ppo.UseBasePoint = true;
                    ppo.BasePoint = pts[pts.Count - 1];
                    ppo.UseDashedLine = true;
                    ppo.AllowNone = true;
                    if (pts.Count >= 3) ppo.Keywords.Add("C", "C", "闭合(C)");
                    ppo.Keywords.Add("U", "U", "回退(U)");
                    ppo.Keywords.Add("F", "F", "翻转方向(F)");
                }

                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel) return;
                if (ppr.Status == PromptStatus.None) break;

                if (ppr.Status == PromptStatus.Keyword)
                {
                    if (ppr.StringResult == "C" && pts.Count >= 3)
                    {
                        closed = true;
                        break;
                    }
                    if (ppr.StringResult == "U" && pts.Count > 0)
                    {
                        pts.RemoveAt(pts.Count - 1);
                        continue;
                    }
                    if (ppr.StringResult == "F")
                    {
                        cfg.ArcOutward = !cfg.ArcOutward;
                        ed.WriteMessage("\n[XY云线] 当前方向已切换为：{0}\n", cfg.ArcOutward ? "朝外凸" : "朝内凹");
                        continue;
                    }
                }
                else if (ppr.Status == PromptStatus.OK)
                {
                    pts.Add(ppr.Value);
                }
            }

            if (pts.Count < 2) return;
            Polyline pl = CloudWaveGeometryEngine.BuildPolylinePathCloud(pts, closed, cfg, seed);
            if (pl != null)
            {
                CommitCloudPolylines(doc, new List<Polyline> { pl }, cfg, null);
                ed.WriteMessage("\n[XY云线] 已生成零间隙逐点云线（{0}，共 {1} 段）。\n",
                    closed ? "闭合" : "开放", closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1);
                PlaceOptionalAnnotations(doc, cfg, pts[pts.Count - 1]);
            }
        }

        private static void ConvertEntitiesToCloud(Document doc, CloudWaveConfig cfg, int seed)
        {
            Editor ed = doc.Editor;
            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n选择要转为零间隙云线/波浪的边线 (支持 圆/圆弧/直线/多段线/椭圆/样条): ";
            PromptSelectionResult psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0) return;

            int converted = 0;
            Point3d lastAnchor = Point3d.Origin;

            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                EnsureLayerExists(doc.Database, tr, cfg.LayerName);
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);

                foreach (SelectedObject so in psr.Value)
                {
                    if (so == null || so.ObjectId.IsNull) continue;
                    Curve src = tr.GetObject(so.ObjectId, cfg.DeleteSourceOnConvert ? OpenMode.ForWrite : OpenMode.ForRead) as Curve;
                    if (src == null) continue;

                    Polyline pl = CloudWaveGeometryEngine.BuildCurveCloudPolyline(src, false, cfg, seed + converted);
                    if (pl != null)
                    {
                        ApplyCloudAttributes(pl, cfg, src);
                        btr.AppendEntity(pl);
                        tr.AddNewlyCreatedDBObject(pl, true);
                        lastAnchor = src.StartPoint;
                        if (cfg.DeleteSourceOnConvert)
                        {
                            src.Erase();
                        }
                        converted++;
                    }
                }
                tr.Commit();
            }

            ed.WriteMessage("\n[XY云线] 已将 {0} 个图元转换为零间隙云线/波浪多段线。\n", converted);
            if (converted > 0) PlaceOptionalAnnotations(doc, cfg, lastAnchor);
        }

        private static void CommitCloudPolylines(Document doc, List<Polyline> pls, CloudWaveConfig cfg, Entity styleFrom)
        {
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                EnsureLayerExists(doc.Database, tr, cfg.LayerName);
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                foreach (Polyline pl in pls)
                {
                    ApplyCloudAttributes(pl, cfg, styleFrom);
                    btr.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);
                }
                tr.Commit();
            }
        }

        private static void EnsureLayerExists(Database db, Transaction tr, string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName)) return;
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(layerName))
            {
                lt.UpgradeOpen();
                LayerTableRecord ltr = new LayerTableRecord();
                ltr.Name = layerName;
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
        }

        private static void ApplyCloudAttributes(Polyline pl, CloudWaveConfig cfg, Entity fallbackSrc)
        {
            if (!string.IsNullOrWhiteSpace(cfg.LayerName))
            {
                try { pl.Layer = cfg.LayerName; } catch { }
            }
            else if (fallbackSrc != null)
            {
                try { pl.LayerId = fallbackSrc.LayerId; } catch { }
            }

            if (cfg.ColorIndex >= 0 && cfg.ColorIndex <= 255)
            {
                pl.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, (short)cfg.ColorIndex);
            }
            else if (fallbackSrc != null)
            {
                try { pl.Color = fallbackSrc.Color; } catch { }
            }
        }

        private static void PlaceOptionalAnnotations(Document doc, CloudWaveConfig cfg, Point3d defaultPos)
        {
            Editor ed = doc.Editor;
            if (cfg.EnableAnnotation && !string.IsNullOrWhiteSpace(cfg.AnnotationText))
            {
                PromptPointOptions ppo = new PromptPointOptions("\n指定批注框放置位置 [跳过(Enter)]: ");
                ppo.AllowNone = true;
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.OK)
                {
                    Point3d pt = ppr.Value;
                    double w = Math.Max(cfg.AnnotationBoxWidth, 10.0);
                    double h = Math.Max(cfg.AnnotationBoxHeight, 10.0);
                    using (doc.LockDocument())
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        EnsureLayerExists(doc.Database, tr, cfg.LayerName);
                        BlockTableRecord btr = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);

                        Polyline box = new Polyline(4);
                        box.AddVertexAt(0, new Point2d(pt.X, pt.Y), 0, 0, 0);
                        box.AddVertexAt(1, new Point2d(pt.X + w, pt.Y), 0, 0, 0);
                        box.AddVertexAt(2, new Point2d(pt.X + w, pt.Y - h), 0, 0, 0);
                        box.AddVertexAt(3, new Point2d(pt.X, pt.Y - h), 0, 0, 0);
                        box.Closed = true;
                        if (!string.IsNullOrWhiteSpace(cfg.LayerName)) { try { box.Layer = cfg.LayerName; } catch { } }
                        if (cfg.AnnotationColorIndex > 0) box.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, (short)cfg.AnnotationColorIndex);
                        btr.AppendEntity(box);
                        tr.AddNewlyCreatedDBObject(box, true);

                        MText mt = new MText();
                        mt.Location = new Point3d(pt.X + w * 0.5, pt.Y - h * 0.5, pt.Z);
                        mt.Attachment = AttachmentPoint.MiddleCenter;
                        mt.Width = w * 0.9;
                        mt.TextHeight = Math.Max(cfg.AnnotationTextHeight, 1.0);
                        mt.Contents = cfg.AnnotationText;
                        if (!string.IsNullOrWhiteSpace(cfg.LayerName)) { try { mt.Layer = cfg.LayerName; } catch { } }
                        if (cfg.AnnotationColorIndex > 0) mt.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, (short)cfg.AnnotationColorIndex);
                        btr.AppendEntity(mt);
                        tr.AddNewlyCreatedDBObject(mt, true);

                        tr.Commit();
                    }
                }
            }

            if (cfg.InsertTriangle)
            {
                PromptPointOptions ppoT = new PromptPointOptions("\n指定三角修改标识放置点 [跳过(Enter)]: ");
                ppoT.AllowNone = true;
                PromptPointResult pprT = ed.GetPoint(ppoT);
                if (pprT.Status == PromptStatus.OK)
                {
                    Point3d c = pprT.Value;
                    double s = Math.Max(cfg.TriangleSize, 10.0);
                    double hTri = s * Math.Sqrt(3.0) * 0.5;
                    using (doc.LockDocument())
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        EnsureLayerExists(doc.Database, tr, cfg.LayerName);
                        BlockTableRecord btr = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);

                        Polyline tri = new Polyline(3);
                        tri.AddVertexAt(0, new Point2d(c.X, c.Y + hTri * (2.0 / 3.0)), 0, 0, 0);
                        tri.AddVertexAt(1, new Point2d(c.X - s * 0.5, c.Y - hTri / 3.0), 0, 0, 0);
                        tri.AddVertexAt(2, new Point2d(c.X + s * 0.5, c.Y - hTri / 3.0), 0, 0, 0);
                        tri.Closed = true;
                        if (!string.IsNullOrWhiteSpace(cfg.LayerName)) { try { tri.Layer = cfg.LayerName; } catch { } }
                        if (cfg.AnnotationColorIndex > 0) tri.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, (short)cfg.AnnotationColorIndex);
                        btr.AppendEntity(tri);
                        tr.AddNewlyCreatedDBObject(tri, true);

                        if (!string.IsNullOrWhiteSpace(cfg.TriangleTagText))
                        {
                            DBText txt = new DBText();
                            txt.Position = c;
                            txt.HorizontalMode = TextHorizontalMode.TextCenter;
                            txt.VerticalMode = TextVerticalMode.TextVerticalMid;
                            txt.AlignmentPoint = c;
                            txt.Height = s * 0.32;
                            txt.TextString = cfg.TriangleTagText;
                            if (!string.IsNullOrWhiteSpace(cfg.LayerName)) { try { txt.Layer = cfg.LayerName; } catch { } }
                            if (cfg.AnnotationColorIndex > 0) txt.Color = AcadColor.FromColorIndex(ColorMethod.ByAci, (short)cfg.AnnotationColorIndex);
                            btr.AppendEntity(txt);
                            tr.AddNewlyCreatedDBObject(txt, true);
                        }
                        tr.Commit();
                    }
                }
            }
        }
    }
}
