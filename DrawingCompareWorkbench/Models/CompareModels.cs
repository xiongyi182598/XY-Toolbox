using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace DrawingCompareWorkbench.Models
{
    public enum CompareSourceMode
    {
        CrossDrawing = 0,
        SameDrawingRegion = 1
    }

    public enum CompareScopeMode
    {
        ModelSpace = 0,
        LayoutPaperSpace = 1,
        LayoutMergedWithViewports = 2,
        SameDrawingRegion = 3
    }

    public enum CompareColorScheme
    {
        RedOldGreenNew = 0,
        YellowOldBlueNew = 1,
        RedOldCyanNew = 2
    }

    public enum BackgroundDimMode
    {
        DimGray = 0,
        DeepGray = 1,
        HiddenBg = 2,
        OriginalColor = 3
    }

    public enum DiffKind
    {
        Added = 0,
        Removed = 1,
        TextChanged = 2,
        AttrChanged = 3,
        StyleOrLayerChanged = 4,
        CrossLayerSameGeom = 5,
        ViewportVisibilityChanged = 6
    }

    public class CompareOptions
    {
        public CompareSourceMode SourceMode { get; set; }
        public CompareScopeMode ScopeMode { get; set; }
        public string ExternalDwgPath { get; set; }
        public Document OpenTargetDoc { get; set; }
        public string TargetLayoutName { get; set; }
        /// <summary>外部图/第1选区为旧版(true) 或 当前图/第2选区为旧版(false)</summary>
        public bool ExternalOrFirstIsOld { get; set; }
        public double Tolerance { get; set; }
        public bool IgnoreHatch { get; set; }
        public bool IgnoreLayerAndColor { get; set; }
        public bool IgnoreTextStyleOnlyContent { get; set; }
        public bool ExplodeBlocksAndTArch { get; set; }
        public bool IncludeXrefs { get; set; }
        public bool OnlyCompareVisibleLayers { get; set; }
        public bool DetectCrossLayerDiff { get; set; }
        public bool AutoAlignIfLowMatch { get; set; }
        public bool ClipLargerToOverlap { get; set; }
        public double ClusterDistance { get; set; }
        public bool UseLocalRegion { get; set; }
        public Extents3d? RegionBoundsA { get; set; }
        public Extents3d? RegionBoundsB { get; set; }
        public Matrix3d AlignOldToNew { get; set; }
        public bool HasCustomAlignment { get; set; }
        public HashSet<string> LayerFilter { get; set; }

        public CompareOptions()
        {
            SourceMode = CompareSourceMode.CrossDrawing;
            ScopeMode = CompareScopeMode.ModelSpace;
            ExternalDwgPath = "";
            TargetLayoutName = "";
            ExternalOrFirstIsOld = true;
            Tolerance = 0.5;
            IgnoreHatch = true;
            IgnoreLayerAndColor = true;
            IgnoreTextStyleOnlyContent = true;
            ExplodeBlocksAndTArch = true;
            IncludeXrefs = true;
            OnlyCompareVisibleLayers = true;
            DetectCrossLayerDiff = true;
            AutoAlignIfLowMatch = true;
            ClipLargerToOverlap = true;
            ClusterDistance = 600.0;
            UseLocalRegion = false;
            AlignOldToNew = Matrix3d.Identity;
            HasCustomAlignment = false;
            LayerFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class ViewportInfoSnapshot
    {
        public string LayoutName { get; set; }
        public int ViewportNumber { get; set; }
        public Point3d PaperCenter { get; set; }
        public double PaperWidth { get; set; }
        public double PaperHeight { get; set; }
        public Point2d ModelViewCenter { get; set; }
        public Point3d ViewTarget { get; set; }
        public Vector3d ViewDirection { get; set; }
        public double CustomScale { get; set; }
        public double TwistAngle { get; set; }
        public bool IsOn { get; set; }
        public Extents3d ModelApproxBounds { get; set; }
        public HashSet<string> FrozenLayers { get; set; }

        public ViewportInfoSnapshot()
        {
            LayoutName = "";
            FrozenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IsOn = true;
            CustomScale = 1.0;
        }
    }

    public class CompareDiffItem
    {
        public int Index { get; set; }
        public int ClusterId { get; set; }
        public DiffKind Kind { get; set; }
        public string EntityType { get; set; }
        public string Layer { get; set; }
        public string OldLayer { get; set; }
        public string NewLayer { get; set; }
        public string Summary { get; set; }
        public string OldContent { get; set; }
        public string NewContent { get; set; }
        public ObjectId OldEntityId { get; set; }
        public ObjectId NewEntityId { get; set; }
        public long OldEntityHandle { get; set; }
        public long NewEntityHandle { get; set; }
        public Point3d CenterPoint { get; set; }
        public Extents3d Bounds { get; set; }
        public bool Selected { get; set; }

        public CompareDiffItem()
        {
            OldEntityId = ObjectId.Null;
            NewEntityId = ObjectId.Null;
            OldLayer = "";
            NewLayer = "";
            Selected = true;
        }

        public string GetKindDisplayName()
        {
            switch (Kind)
            {
                case DiffKind.Added: return "新增";
                case DiffKind.Removed: return "删除";
                case DiffKind.TextChanged: return "文字变更";
                case DiffKind.AttrChanged: return "属性变更";
                case DiffKind.StyleOrLayerChanged: return "图层/颜色";
                case DiffKind.CrossLayerSameGeom: return "同物异层";
                case DiffKind.ViewportVisibilityChanged: return "视口显隐";
                default: return "变更";
            }
        }
    }

    public class DiffCluster
    {
        public int ClusterId { get; set; }
        public Extents3d Bounds { get; set; }
        public List<CompareDiffItem> Items { get; set; }
        public string SummaryText { get; set; }

        public DiffCluster()
        {
            Items = new List<CompareDiffItem>();
        }
    }

    public class BlockQuantitySummary
    {
        public string Name { get; set; }
        public string Category { get; set; }
        public int OldCount { get; set; }
        public int NewCount { get; set; }
        public int DeltaCount { get { return NewCount - OldCount; } }
        public double OldLengthM { get; set; }
        public double NewLengthM { get; set; }
        public double DeltaLengthM { get { return NewLengthM - OldLengthM; } }
    }

    public class VisualGeomPrim
    {
        public int TypeTag; // 0=Line, 1=Arc, 2=Circle
        public Point2d P0;
        public Point2d Mid;
        public Point2d P1;
        public double Radius;
        public int ViewportNumber;
    }

    public class VisualTextPrim
    {
        public string Content;
        public Point3d Position;
        public double Height;
        public double Rotation;
        public double WidthFactor;
        public bool IsMText;
        public double BoxWidth;
        public int ViewportNumber;
    }

    public class CompareResult
    {
        public List<CompareDiffItem> Items { get; set; }
        public List<DiffCluster> Clusters { get; set; }
        public List<BlockQuantitySummary> QuantitySummaries { get; set; }
        public int OldPrimitiveCount { get; set; }
        public int NewPrimitiveCount { get; set; }
        public int MatchedCount { get; set; }
        public double MatchRate { get; set; }
        public long ElapsedMs { get; set; }
        public string ErrorMessage { get; set; }
        public string AlignmentNote { get; set; }
        public string SourceSummaryText { get; set; }
        public bool AutoAlignedApplied { get; set; }
        public bool ClippedToOverlapApplied { get; set; }
        public Vector3d AutoAlignDelta { get; set; }
        public Extents3d? OverallBounds { get; set; }
        public CompareScopeMode ExecutedScope { get; set; }
        public string ExecutedLayoutName { get; set; }

        /// <summary>挂载作为可捕捉参考层的 DWG 路径及对齐变换</summary>
        public string RefUnderlayPath { get; set; }
        public bool RefUnderlayIsTempFile { get; set; }
        public bool TargetIsOldSide { get; set; }
        public Matrix3d RefInsertTransform { get; set; }

        /// <summary>用于在 Overrule 阶段零复制直接染色真实数据库图元与 Xref 图元的句柄集合</summary>
        public HashSet<long> CurDiffFullHandles { get; set; }
        public HashSet<long> CurCrossLayerHandles { get; set; }
        public HashSet<long> RefDiffFullHandles { get; set; }
        public HashSet<long> RefCrossLayerHandles { get; set; }

        /// <summary>仅对“图块局部修改”或“同图框选”的差异碎片使用瞬态叠加</summary>
        public List<VisualGeomPrim> OldTransientGeoms { get; set; }
        public List<VisualGeomPrim> NewTransientGeoms { get; set; }
        public List<VisualGeomPrim> CrossTransientGeoms { get; set; }
        public List<VisualTextPrim> OldTransientTexts { get; set; }
        public List<VisualTextPrim> NewTransientTexts { get; set; }

        /// <summary>对比图的全局隐藏层与所有布局视口冻结表，用于在挂载 Xref 时 1:1 保留对比图原有的显隐状态</summary>
        public HashSet<string> RefHiddenLayers { get; set; }
        public List<ViewportInfoSnapshot> RefLayoutViewports { get; set; }

        public int OldDiffDisplayCount { get; set; }
        public int NewDiffDisplayCount { get; set; }
        public int CrossDiffDisplayCount { get; set; }

        public CompareResult()
        {
            Items = new List<CompareDiffItem>();
            Clusters = new List<DiffCluster>();
            QuantitySummaries = new List<BlockQuantitySummary>();
            CurDiffFullHandles = new HashSet<long>();
            CurCrossLayerHandles = new HashSet<long>();
            RefDiffFullHandles = new HashSet<long>();
            RefCrossLayerHandles = new HashSet<long>();
            OldTransientGeoms = new List<VisualGeomPrim>();
            NewTransientGeoms = new List<VisualGeomPrim>();
            CrossTransientGeoms = new List<VisualGeomPrim>();
            OldTransientTexts = new List<VisualTextPrim>();
            NewTransientTexts = new List<VisualTextPrim>();
            RefHiddenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            RefLayoutViewports = new List<ViewportInfoSnapshot>();
            RefInsertTransform = Matrix3d.Identity;
            AlignmentNote = "";
            SourceSummaryText = "";
            ExecutedLayoutName = "";
            RefUnderlayPath = "";
        }
    }

    public class VisualOverlaySession
    {
        public Document TargetDoc { get; set; }
        public CompareResult SourceResult { get; set; }
        public CompareColorScheme ColorScheme { get; set; }
        public BackgroundDimMode BgDimMode { get; set; }
        public bool ShowOld { get; set; }
        public bool ShowNew { get; set; }
        public bool ShowCrossLayer { get; set; }
        public bool ShowReferenceUnderlay { get; set; }
        public bool ShowClouds { get; set; }
        public ObjectId MountedXrefDefId { get; set; }
        public ObjectId MountedXrefRefId { get; set; }
        public string TempRefFileToDelete { get; set; }
        public List<ObjectId> PersistedCloudIds { get; set; }
        public bool IsActive { get; set; }

        public VisualOverlaySession()
        {
            ColorScheme = CompareColorScheme.RedOldGreenNew;
            BgDimMode = BackgroundDimMode.DimGray;
            ShowOld = true;
            ShowNew = true;
            ShowCrossLayer = true;
            ShowReferenceUnderlay = true;
            ShowClouds = false;
            MountedXrefDefId = ObjectId.Null;
            MountedXrefRefId = ObjectId.Null;
            PersistedCloudIds = new List<ObjectId>();
        }
    }
}
