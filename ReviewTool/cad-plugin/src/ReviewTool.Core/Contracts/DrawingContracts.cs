using System.Text.Json.Serialization;

namespace ReviewTool.Core.Contracts;

/// <summary>
/// 统一图纸快照顶层契约（对应 schemas/drawing-snapshot.v1.schema.json）。
/// </summary>
public sealed class DrawingSnapshot
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0.0";

    [JsonPropertyName("doc_id")]
    public string DocId { get; set; } = string.Empty;

    [JsonPropertyName("doc_name")]
    public string DocName { get; set; } = string.Empty;

    [JsonPropertyName("snapshot_mode")]
    public string SnapshotMode { get; set; } = "full";

    [JsonPropertyName("profile_id")]
    public string? ProfileId { get; set; }

    [JsonPropertyName("metadata")]
    public DocumentMetadata Metadata { get; set; } = new();

    [JsonPropertyName("layers")]
    public List<LayerInfo> Layers { get; set; } = new();

    [JsonPropertyName("sheets")]
    public List<SheetFrame> Sheets { get; set; } = new();

    [JsonPropertyName("entities")]
    public List<DrawingEntity> Entities { get; set; } = new();

    [JsonPropertyName("deleted_uids")]
    public List<string> DeletedUids { get; set; } = new();
}

public sealed class DocumentMetadata
{
    [JsonPropertyName("unit")]
    public string Unit { get; set; } = "mm";

    [JsonPropertyName("host_name")]
    public string HostName { get; set; } = string.Empty;

    [JsonPropertyName("host_version")]
    public string? HostVersion { get; set; }

    [JsonPropertyName("tangent_version")]
    public string? TangentVersion { get; set; }

    [JsonPropertyName("missing_fonts")]
    public List<string> MissingFonts { get; set; } = new();

    [JsonPropertyName("extracted_at")]
    public DateTimeOffset ExtractedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class LayerInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("color_index")]
    public int ColorIndex { get; set; }

    [JsonPropertyName("linetype")]
    public string Linetype { get; set; } = "Continuous";

    [JsonPropertyName("is_locked")]
    public bool IsLocked { get; set; }

    [JsonPropertyName("is_frozen")]
    public bool IsFrozen { get; set; }

    [JsonPropertyName("is_off")]
    public bool IsOff { get; set; }

    [JsonPropertyName("is_plottable")]
    public bool IsPlottable { get; set; } = true;
}

public sealed class SheetFrame
{
    [JsonPropertyName("sheet_id")]
    public string SheetId { get; set; } = string.Empty;

    [JsonPropertyName("layout_name")]
    public string LayoutName { get; set; } = "Model";

    [JsonPropertyName("drawing_no")]
    public string? DrawingNo { get; set; }

    [JsonPropertyName("drawing_title")]
    public string? DrawingTitle { get; set; }

    [JsonPropertyName("scale_text")]
    public string? ScaleText { get; set; }

    [JsonPropertyName("scale_factor")]
    public double? ScaleFactor { get; set; }

    [JsonPropertyName("discipline")]
    public string? Discipline { get; set; }

    [JsonPropertyName("title_block_uid")]
    public string? TitleBlockUid { get; set; }

    [JsonPropertyName("bbox")]
    public double[] BBox { get; set; } = new double[4];
}

public sealed class EntityGeometry
{
    [JsonPropertyName("points")]
    public List<double[]> Points { get; set; } = new();

    [JsonPropertyName("bulges")]
    public List<double> Bulges { get; set; } = new();

    [JsonPropertyName("closed")]
    public bool Closed { get; set; }

    [JsonPropertyName("center")]
    public double[]? Center { get; set; }

    [JsonPropertyName("radius")]
    public double? Radius { get; set; }

    [JsonPropertyName("start_angle")]
    public double? StartAngle { get; set; }

    [JsonPropertyName("end_angle")]
    public double? EndAngle { get; set; }

    [JsonPropertyName("length")]
    public double? Length { get; set; }

    [JsonPropertyName("area")]
    public double? Area { get; set; }
}

public sealed class TextInfo
{
    [JsonPropertyName("raw_text")]
    public string RawText { get; set; } = string.Empty;

    [JsonPropertyName("plain_text")]
    public string PlainText { get; set; } = string.Empty;

    [JsonPropertyName("style_name")]
    public string StyleName { get; set; } = "Standard";

    [JsonPropertyName("font_name")]
    public string? FontName { get; set; }

    [JsonPropertyName("height")]
    public double Height { get; set; }

    [JsonPropertyName("rotation")]
    public double Rotation { get; set; }

    [JsonPropertyName("is_exploded_dim")]
    public bool IsExplodedDim { get; set; }
}

public sealed class BlockInfo
{
    [JsonPropertyName("block_name")]
    public string BlockName { get; set; } = string.Empty;

    [JsonPropertyName("effective_name")]
    public string EffectiveName { get; set; } = string.Empty;

    [JsonPropertyName("scale")]
    public double[] Scale { get; set; } = { 1.0, 1.0, 1.0 };

    [JsonPropertyName("rotation")]
    public double Rotation { get; set; }

    [JsonPropertyName("attributes")]
    public Dictionary<string, string> Attributes { get; set; } = new();

    [JsonPropertyName("block_path")]
    public List<string> BlockPath { get; set; } = new();
}

public sealed class DimensionInfo
{
    [JsonPropertyName("measured_value")]
    public double MeasuredValue { get; set; }

    [JsonPropertyName("override_text")]
    public string? OverrideText { get; set; }

    [JsonPropertyName("dim_style")]
    public string DimStyle { get; set; } = string.Empty;

    [JsonPropertyName("dim_scale")]
    public double DimScale { get; set; } = 1.0;

    [JsonPropertyName("is_associative")]
    public bool IsAssociative { get; set; } = true;
}

public sealed class ProxyInfo
{
    [JsonPropertyName("rx_class")]
    public string RxClass { get; set; } = string.Empty;

    [JsonPropertyName("extracted_by_explode")]
    public bool ExtractedByExplode { get; set; }

    [JsonPropertyName("extension_props")]
    public Dictionary<string, object?> ExtensionProps { get; set; } = new();
}

public sealed class TableCellInfo
{
    [JsonPropertyName("row")]
    public int Row { get; set; }

    [JsonPropertyName("col")]
    public int Col { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

public sealed class TableInfo
{
    [JsonPropertyName("rows")]
    public int Rows { get; set; }

    [JsonPropertyName("cols")]
    public int Cols { get; set; }

    [JsonPropertyName("cells")]
    public List<TableCellInfo> Cells { get; set; } = new();
}

public sealed class DrawingEntity
{
    [JsonPropertyName("uid")]
    public string Uid { get; set; } = string.Empty;

    [JsonPropertyName("handle")]
    public string Handle { get; set; } = string.Empty;

    [JsonPropertyName("layout_name")]
    public string LayoutName { get; set; } = "Model";

    [JsonPropertyName("sheet_id")]
    public string? SheetId { get; set; }

    [JsonPropertyName("entity_type")]
    public string EntityType { get; set; } = "unknown";

    [JsonPropertyName("semantic_role")]
    public string SemanticRole { get; set; } = "unclassified";

    [JsonPropertyName("layer")]
    public string Layer { get; set; } = "0";

    [JsonPropertyName("color_index")]
    public int ColorIndex { get; set; } = 256;

    [JsonPropertyName("linetype")]
    public string Linetype { get; set; } = "ByLayer";

    [JsonPropertyName("z_min")]
    public double ZMin { get; set; }

    [JsonPropertyName("z_max")]
    public double ZMax { get; set; }

    [JsonPropertyName("bbox")]
    public double[] BBox { get; set; } = new double[4];

    [JsonPropertyName("geometry")]
    public EntityGeometry? Geometry { get; set; }

    [JsonPropertyName("text_info")]
    public TextInfo? TextInfo { get; set; }

    [JsonPropertyName("block_info")]
    public BlockInfo? BlockInfo { get; set; }

    [JsonPropertyName("dim_info")]
    public DimensionInfo? DimInfo { get; set; }

    [JsonPropertyName("proxy_info")]
    public ProxyInfo? ProxyInfo { get; set; }

    [JsonPropertyName("table_info")]
    public TableInfo? TableInfo { get; set; }

    [JsonPropertyName("is_readonly_xref")]
    public bool IsReadonlyXref { get; set; }

    [JsonPropertyName("is_in_block")]
    public bool IsInBlock { get; set; }

    [JsonPropertyName("xref_source_path")]
    public string? XrefSourcePath { get; set; }

    [JsonPropertyName("geometry_hash")]
    public string GeometryHash { get; set; } = string.Empty;
}

public sealed class ReviewRequestPayload
{
    [JsonPropertyName("snapshot")]
    public DrawingSnapshot Snapshot { get; set; } = new();

    [JsonPropertyName("exemptions")]
    public List<ExemptionRecord> Exemptions { get; set; } = new();
}

public sealed class ExemptionRecord
{
    [JsonPropertyName("exemption_id")]
    public string ExemptionId { get; set; } = string.Empty;

    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = string.Empty;

    [JsonPropertyName("rule_id")]
    public string RuleId { get; set; } = string.Empty;

    [JsonPropertyName("target_uid")]
    public string TargetUid { get; set; } = string.Empty;

    [JsonPropertyName("geometry_hash")]
    public string GeometryHash { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;
}

public sealed class CrossFileDocSummary
{
    [JsonPropertyName("doc_id")]
    public string DocId { get; set; } = string.Empty;

    [JsonPropertyName("doc_name")]
    public string DocName { get; set; } = string.Empty;

    [JsonPropertyName("sheet_count")]
    public int SheetCount { get; set; }

    [JsonPropertyName("issue_count")]
    public int IssueCount { get; set; }

    [JsonPropertyName("error_count")]
    public int ErrorCount { get; set; }

    [JsonPropertyName("warning_count")]
    public int WarningCount { get; set; }

    [JsonPropertyName("info_count")]
    public int InfoCount { get; set; }
}

public sealed class ReviewResult
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0.0";

    [JsonPropertyName("review_id")]
    public string ReviewId { get; set; } = string.Empty;

    [JsonPropertyName("doc_id")]
    public string DocId { get; set; } = string.Empty;

    [JsonPropertyName("review_mode")]
    public string ReviewMode { get; set; } = "single";

    [JsonPropertyName("profile_id")]
    public string? ProfileId { get; set; }

    [JsonPropertyName("elapsed_ms")]
    public double ElapsedMs { get; set; }

    [JsonPropertyName("summary")]
    public ReviewSummary Summary { get; set; } = new();

    [JsonPropertyName("doc_summaries")]
    public List<CrossFileDocSummary> DocSummaries { get; set; } = new();

    [JsonPropertyName("issues")]
    public List<ReviewIssue> Issues { get; set; } = new();
}

public sealed class ReviewSummary
{
    [JsonPropertyName("total_issues")]
    public int TotalIssues { get; set; }

    [JsonPropertyName("error_count")]
    public int ErrorCount { get; set; }

    [JsonPropertyName("warning_count")]
    public int WarningCount { get; set; }

    [JsonPropertyName("info_count")]
    public int InfoCount { get; set; }

    [JsonPropertyName("exempted_count")]
    public int ExemptedCount { get; set; }

    [JsonPropertyName("autofixable_count")]
    public int AutofixableCount { get; set; }
}

public sealed class SourceAnchor
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("excerpt")]
    public string Excerpt { get; set; } = string.Empty;

    [JsonPropertyName("uid")]
    public string? Uid { get; set; }

    [JsonPropertyName("bbox")]
    public double[]? BBox { get; set; }
}

public sealed class ReviewIssue
{
    [JsonPropertyName("issue_id")]
    public string IssueId { get; set; } = string.Empty;

    [JsonPropertyName("rule_id")]
    public string RuleId { get; set; } = string.Empty;

    [JsonPropertyName("rule_layer")]
    public string RuleLayer { get; set; } = "L0";

    [JsonPropertyName("discipline")]
    public string Discipline { get; set; } = "general";

    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "warning";

    [JsonPropertyName("doc_id")]
    public string? DocId { get; set; }

    [JsonPropertyName("doc_name")]
    public string? DocName { get; set; }

    [JsonPropertyName("sheet_id")]
    public string? SheetId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("code_reference")]
    public string? CodeReference { get; set; }

    [JsonPropertyName("suggestion")]
    public string? Suggestion { get; set; }

    [JsonPropertyName("target_uids")]
    public List<string> TargetUids { get; set; } = new();

    [JsonPropertyName("related_uids")]
    public List<string> RelatedUids { get; set; } = new();

    [JsonPropertyName("highlight_bboxes")]
    public List<double[]> HighlightBBoxes { get; set; } = new();

    [JsonPropertyName("source_anchors")]
    public List<SourceAnchor> SourceAnchors { get; set; } = new();

    [JsonPropertyName("is_exempted")]
    public bool IsExempted { get; set; }

    [JsonPropertyName("exemption_reason")]
    public string? ExemptionReason { get; set; }

    [JsonPropertyName("fix_actions")]
    public List<FixAction> FixActions { get; set; } = new();
}

public sealed class FixAction
{
    [JsonPropertyName("action_id")]
    public string ActionId { get; set; } = string.Empty;

    [JsonPropertyName("action_type")]
    public string ActionType { get; set; } = "manual_guide";

    [JsonPropertyName("target_uid")]
    public string TargetUid { get; set; } = string.Empty;

    [JsonPropertyName("params")]
    public Dictionary<string, object?> Params { get; set; } = new();

    [JsonPropertyName("require_confirm")]
    public bool RequireConfirm { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}
