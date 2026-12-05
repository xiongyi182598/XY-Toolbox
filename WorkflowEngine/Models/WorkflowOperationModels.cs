using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace XY_Deepening_Toolbox.WorkflowEngine.Models
{
    /// <summary>
    /// 底图一键转 Xref 算子配置
    /// </summary>
    public class XrefConvertOptions
    {
        public List<string> ExplicitLayerNames { get; set; }
        public List<string> ArchConceptKeywords { get; set; }
        public bool FlattenZ { get; set; }
        public bool PurgeExportedDwg { get; set; }
        public bool DisassociateDimensions { get; set; }
        public bool SkipUnexplodedCustomEntities { get; set; }
        public bool OverlayMode { get; set; }
        public bool SendToBack { get; set; }
        public bool SyncViewportFrozenLayers { get; set; }
        public string CustomXrefFilePrefix { get; set; }

        public XrefConvertOptions()
        {
            ExplicitLayerNames = new List<string>();
            ArchConceptKeywords = new List<string>
            {
                "WALL", "COLUMN", "BEAM", "AXIS", "DOOR", "WINDOW", "STAIR",
                "墙", "柱", "梁", "轴", "门", "窗", "梯", "建筑", "结构", "A-", "S-"
            };
            FlattenZ = true;
            PurgeExportedDwg = true;
            DisassociateDimensions = true;
            SkipUnexplodedCustomEntities = true;
            OverlayMode = true;
            SendToBack = true;
            SyncViewportFrozenLayers = true;
            CustomXrefFilePrefix = "Xref_Base_";
        }
    }

    /// <summary>
    /// 底图转 Xref 执行结果
    /// </summary>
    public class XrefConvertResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string ExportedDwgPath { get; set; }
        public string XrefBlockName { get; set; }
        public int ExportedEntityCount { get; set; }
        public int FlattenedEntityCount { get; set; }
        public int DisassociatedDimCount { get; set; }
        public int SkippedCustomEntityCount { get; set; }
        public int UpdatedViewportFrozenCount { get; set; }
        public List<string> ExportedLayerNames { get; set; }

        public XrefConvertResult()
        {
            ExportedLayerNames = new List<string>();
        }
    }

    /// <summary>
    /// 镜像户型与防反字算子配置
    /// </summary>
    public class SmartMirrorOptions
    {
        public bool FixMirrorText { get; set; }
        public bool FlipDynamicBlocks { get; set; }
        public bool FixStaticBlockAttributes { get; set; }
        public bool FixMLeaders { get; set; }
        public bool CompensateHatchAngle { get; set; }
        public bool CompensateAllNonSolidHatches { get; set; }
        public List<string> HatchCompensationLayerKeywords { get; set; }

        public SmartMirrorOptions()
        {
            FixMirrorText = true;
            FlipDynamicBlocks = true;
            FixStaticBlockAttributes = true;
            FixMLeaders = true;
            CompensateHatchAngle = true;
            CompensateAllNonSolidHatches = false;
            HatchCompensationLayerKeywords = new List<string>
            {
                "FLOOR", "地面", "地坪", "铺装", "TILE", "DP", "DM", "HATCH", "填充"
            };
        }
    }

    /// <summary>
    /// 智能镜像执行结果
    /// </summary>
    public class SmartMirrorResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int TransformedEntityCount { get; set; }
        public int TextAntiMirrorCount { get; set; }
        public int DynamicBlockFlipCount { get; set; }
        public int StaticBlockAttrFixedCount { get; set; }
        public int MLeaderFixedCount { get; set; }
        public int HatchCompensatedCount { get; set; }
    }

    /// <summary>
    /// 模型与布局空间同步算子配置
    /// </summary>
    public class LayoutSyncOptions
    {
        public List<string> TargetLayoutNames { get; set; }
        public bool HasModelBounds { get; set; }
        public Extents3d NewModelBounds { get; set; }
        public bool HasModelTransform { get; set; }
        public Matrix3d ModelTransform { get; set; }
        public bool UpdateViewportViewCenter { get; set; }
        public bool FitViewportScaleToBounds { get; set; }
        public bool SyncNonRectClipBoundary { get; set; }
        public bool HasPaperSpaceMirrorAxis { get; set; }
        public Point3d PaperMirrorPt1 { get; set; }
        public Point3d PaperMirrorPt2 { get; set; }
        public bool SyncPaperDimensionsAndLeaders { get; set; }
        public bool RunDimRegen { get; set; }
        public Dictionary<string, string> TitleBlockTagReplacements { get; set; }

        public LayoutSyncOptions()
        {
            TargetLayoutNames = new List<string>();
            ModelTransform = Matrix3d.Identity;
            UpdateViewportViewCenter = true;
            FitViewportScaleToBounds = false;
            SyncNonRectClipBoundary = true;
            SyncPaperDimensionsAndLeaders = false;
            RunDimRegen = true;
            TitleBlockTagReplacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 布局同步执行结果
    /// </summary>
    public class LayoutSyncResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int UpdatedViewportCount { get; set; }
        public int UpdatedClipBoundaryCount { get; set; }
        public int SyncedPaperAnnotationCount { get; set; }
        public int UpdatedTitleAttrCount { get; set; }
        public bool DimRegenExecuted { get; set; }
    }
}
