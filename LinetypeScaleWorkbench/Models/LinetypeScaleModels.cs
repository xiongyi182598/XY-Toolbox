using System;
using Autodesk.AutoCAD.DatabaseServices;

namespace XYToolbox.LinetypeScaleWorkbench.Models
{
    /// <summary>
    /// 线型分组统计信息（按有效线型汇总当前空间虚线）
    /// </summary>
    public class LinetypeGroupInfo
    {
        public ObjectId LinetypeId { get; set; }
        public string Name { get; set; }
        public double PatternLength { get; set; }
        public int EntityCount { get; set; }
        public double MinScale { get; set; }
        public double MaxScale { get; set; }
        public double SuggestedScale { get; set; }
        public double TargetScale { get; set; }

        public string CurrentScaleDisplay
        {
            get
            {
                if (EntityCount <= 0) return "-";
                if (Math.Abs(MaxScale - MinScale) < 1e-4)
                {
                    return FormatScale(MinScale);
                }
                return FormatScale(MinScale) + " ~ " + FormatScale(MaxScale);
            }
        }

        public static string FormatScale(double val)
        {
            if (val >= 100.0) return val.ToString("0.#");
            if (val >= 1.0) return val.ToString("0.###");
            return val.ToString("0.####");
        }
    }

    /// <summary>
    /// 拾取的样板线信息
    /// </summary>
    public class SampleEntityInfo
    {
        public ObjectId EntityId { get; set; }
        public ObjectId EffectiveLinetypeId { get; set; }
        public string EffectiveLinetypeName { get; set; }
        public double PatternLength { get; set; }
        public double CurrentScale { get; set; }
        public bool IsPolyline { get; set; }
        public bool Plinegen { get; set; }
        public string LayerName { get; set; }
        public bool IsBlockReference { get; set; }
        public int InheritedSubEntityCount { get; set; }

        // 外部参照穿透信息
        public bool IsFromXref { get; set; }
        public ObjectId XrefBtrId { get; set; }
        public string XrefName { get; set; }
        public string XrefFilePath { get; set; }
        public string OriginHandleHex { get; set; }
        public bool IsDashed
        {
            get
            {
                return !string.IsNullOrEmpty(EffectiveLinetypeName)
                    && !string.Equals(EffectiveLinetypeName, "Continuous", StringComparison.OrdinalIgnoreCase)
                    && PatternLength > 1e-6;
            }
        }
    }

    /// <summary>
    /// 同步模式
    /// </summary>
    public enum LinetypeSyncMode
    {
        AllSameLinetypeInSpace = 0,
        SelectionSameLinetype = 1,
        SelectionAllDashed = 2
    }

    /// <summary>
    /// 虚线比例工作台全局选项
    /// </summary>
    public class LinetypeScaleSettings
    {
        public bool VisualConvertCrossLinetype { get; set; }
        public bool EnablePlinegen { get; set; }
        public bool IncludeBlockDefinitions { get; set; }

        public LinetypeScaleSettings()
        {
            VisualConvertCrossLinetype = true;
            EnablePlinegen = true;
            IncludeBlockDefinitions = false;
        }
    }

    /// <summary>
    /// 当前图纸线型环境变量快照
    /// </summary>
    public class DrawingLinetypeEnv
    {
        public double Ltscale { get; set; }
        public bool Psltscale { get; set; }
        public bool Msltscale { get; set; }
        public double ViewHeight { get; set; }
    }
}
