using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace XY_Deepening_Toolbox.WorkflowEngine.Models
{
    public enum WorkflowStepType
    {
        XrefConvert = 0,
        SmartMirrorGlobal = 1,
        SmartMirrorLocalRooms = 2,
        TopologyMatch = 3,
        LayoutSync = 4,
        RuleAudit = 5
    }

    public enum AnchorConstraintMode
    {
        KeepNormalized = 0,
        CenterBetweenWalls = 1,
        SnapToCorner = 2
    }

    public class StepNode
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public WorkflowStepType StepType { get; set; }
        public bool Enabled { get; set; }
        public bool PauseForPreview { get; set; }
        public int Order { get; set; }
        public Dictionary<string, string> Parameters { get; set; }

        public StepNode()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            Name = "";
            Enabled = true;
            PauseForPreview = false;
            Parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class WorkflowPipeline
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Description { get; set; }
        public string CreatedAt { get; set; }
        public List<StepNode> Steps { get; set; }

        public WorkflowPipeline()
        {
            Name = "默认翻图工作流";
            Version = "1.0";
            Description = "";
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Steps = new List<StepNode>();
        }

        public string ToJson()
        {
            JavaScriptSerializer jss = new JavaScriptSerializer();
            jss.MaxJsonLength = 10 * 1024 * 1024;
            return jss.Serialize(this);
        }

        public static WorkflowPipeline FromJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            JavaScriptSerializer jss = new JavaScriptSerializer();
            jss.MaxJsonLength = 10 * 1024 * 1024;
            WorkflowPipeline p = jss.Deserialize<WorkflowPipeline>(json);
            if (p != null && p.Steps == null) p.Steps = new List<StepNode>();
            return p;
        }

        public static void SaveToFile(WorkflowPipeline pipeline, string filePath)
        {
            if (pipeline == null || string.IsNullOrEmpty(filePath)) return;
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, pipeline.ToJson(), Encoding.UTF8);
        }

        public static WorkflowPipeline LoadFromFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            return FromJson(File.ReadAllText(filePath, Encoding.UTF8));
        }

        public static WorkflowPipeline CreateDefaultTemplate()
        {
            WorkflowPipeline p = new WorkflowPipeline
            {
                Name = "标准住宅翻图流水线 (Xref+镜像+布局+审图)",
                Description = "适用于底图剥离、镜像翻图、拓扑家具对齐、视口同步与碰撞检查"
            };
            p.Steps.Add(new StepNode { Order = 1, Name = "1. 建筑底图剥离转 Xref", StepType = WorkflowStepType.XrefConvert, Enabled = false, PauseForPreview = false });
            p.Steps.Add(new StepNode { Order = 2, Name = "2. 智能镜像与防反字", StepType = WorkflowStepType.SmartMirrorGlobal, Enabled = true, PauseForPreview = true });
            p.Steps.Add(new StepNode { Order = 3, Name = "3. 变异户型拓扑匹配", StepType = WorkflowStepType.TopologyMatch, Enabled = false, PauseForPreview = true });
            p.Steps.Add(new StepNode { Order = 4, Name = "4. 模型与布局空间同步", StepType = WorkflowStepType.LayoutSync, Enabled = true, PauseForPreview = false });
            p.Steps.Add(new StepNode { Order = 5, Name = "5. 冲突审图与红云线标记", StepType = WorkflowStepType.RuleAudit, Enabled = true, PauseForPreview = false });
            return p;
        }
    }

    public class AnchorConstraint
    {
        public string BlockName { get; set; }
        public string Layer { get; set; }
        public double NormU { get; set; }
        public double NormV { get; set; }
        public double LocalRotation { get; set; }
        public AnchorConstraintMode Mode { get; set; }
        public ObjectId SourceEntityId { get; set; }
    }

    public class RoomFingerprint
    {
        public ObjectId PolylineId { get; set; }
        public string RoomKey { get; set; }
        public Extents3d Bounds { get; set; }
        public double Area { get; set; }
        public double AspectRatio { get; set; }
        public double MajorAxisAngle { get; set; }
        public int OpeningCount { get; set; }
        public Vector2d PrimaryOpeningDir { get; set; }
        public List<AnchorConstraint> Anchors { get; set; }

        public RoomFingerprint()
        {
            Anchors = new List<AnchorConstraint>();
            PrimaryOpeningDir = new Vector2d(1, 0);
        }
    }

    public class TopologyMatchResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int MatchedRoomCount { get; set; }
        public int RepositionedBlockCount { get; set; }
        public int UnmatchedVariantCount { get; set; }
        public List<AuditIssue> VariantIssues { get; set; }

        public TopologyMatchResult()
        {
            VariantIssues = new List<AuditIssue>();
        }
    }

    public class AuditIssue
    {
        public string IssueType { get; set; }
        public string Severity { get; set; }
        public string Description { get; set; }
        public string Layer { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public string EntityHandle { get; set; }
        public ObjectId CloudEntityId { get; set; }
        public string VlmSuggestion { get; set; }

        public Extents3d ToExtents3d()
        {
            return new Extents3d(new Point3d(MinX, MinY, 0), new Point3d(MaxX, MaxY, 0));
        }

        public void SetBounds(Extents3d ext)
        {
            MinX = ext.MinPoint.X;
            MinY = ext.MinPoint.Y;
            MaxX = ext.MaxPoint.X;
            MaxY = ext.MaxPoint.Y;
        }
    }

    public class RuleAuditResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int ColumnCollisionCount { get; set; }
        public int DoorSwingCollisionCount { get; set; }
        public int SwitchBehindDoorCount { get; set; }
        public List<AuditIssue> Issues { get; set; }

        public RuleAuditResult()
        {
            Issues = new List<AuditIssue>();
        }
    }

    public class SemanticEntitySnapshot
    {
        public string HandleHex { get; set; }
        public string EntityType { get; set; }
        public string Layer { get; set; }
        public string BlockName { get; set; }
        public string RoomKey { get; set; }
        public double NormU { get; set; }
        public double NormV { get; set; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public double Rotation { get; set; }
        public bool IsMirroredScale { get; set; }
    }

    public class SemanticSnapshot
    {
        public string DrawingName { get; set; }
        public DateTime CapturedAt { get; set; }
        public Dictionary<string, SemanticEntitySnapshot> Entities { get; set; }
        public HashSet<string> Layers { get; set; }
        public HashSet<string> XrefNames { get; set; }

        public SemanticSnapshot()
        {
            CapturedAt = DateTime.Now;
            Entities = new Dictionary<string, SemanticEntitySnapshot>(StringComparer.OrdinalIgnoreCase);
            Layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            XrefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class WorkflowExecutionContext
    {
        public bool HasAxis { get; set; }
        public Point3d AxisPt1 { get; set; }
        public Point3d AxisPt2 { get; set; }
        public List<ObjectId> SelectedEntityIds { get; set; }
        public List<ObjectId> TemplateRoomIds { get; set; }
        public List<ObjectId> TargetRoomIds { get; set; }
        public XrefConvertOptions XrefOptions { get; set; }
        public SmartMirrorOptions MirrorOptions { get; set; }
        public LayoutSyncOptions LayoutOptions { get; set; }

        public WorkflowExecutionContext()
        {
            SelectedEntityIds = new List<ObjectId>();
            TemplateRoomIds = new List<ObjectId>();
            TargetRoomIds = new List<ObjectId>();
            XrefOptions = new XrefConvertOptions();
            MirrorOptions = new SmartMirrorOptions();
            LayoutOptions = new LayoutSyncOptions();
        }
    }

    public class WorkflowRunReport
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }
        public string Summary { get; set; }
        public List<string> StepLogs { get; set; }
        public List<AuditIssue> AuditIssues { get; set; }

        public WorkflowRunReport()
        {
            StepLogs = new List<string>();
            AuditIssues = new List<AuditIssue>();
        }
    }
}
