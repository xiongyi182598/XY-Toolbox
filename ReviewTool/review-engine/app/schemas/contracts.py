"""与根目录 schemas/*.schema.json 严格对齐的 Pydantic v2 契约模型。"""

from __future__ import annotations

from datetime import datetime
from typing import Any, Literal

from pydantic import BaseModel, Field


EntityType = Literal[
    "line",
    "polyline",
    "arc",
    "circle",
    "ellipse",
    "spline",
    "hatch",
    "text",
    "mtext",
    "dimension",
    "leader",
    "block_ref",
    "viewport",
    "proxy",
    "solid",
    "wipeout",
    "unknown",
]

SemanticRole = Literal[
    "wall",
    "column",
    "door",
    "window",
    "stair",
    "elevator",
    "furniture",
    "sanitary",
    "lighting",
    "air_terminal",
    "sprinkler",
    "smoke_detector",
    "access_panel",
    "switch_socket",
    "title_block",
    "detail_callout",
    "elevation_callout",
    "material_tag",
    "table",
    "axis_grid",
    "unclassified",
]

RuleLayer = Literal["L0", "L1", "L2", "L3"]
Discipline = Literal["general", "arch", "interior", "mep_coord"]
Severity = Literal["error", "warning", "info"]
FixActionType = Literal[
    "change_layer",
    "set_bylayer",
    "delete_entity",
    "flatten_z_zero",
    "rebuild_dimension",
    "normalize_text_style",
    "fix_titleblock_attr",
    "close_polyline",
    "replace_text",
    "manual_guide",
]


class DocumentMetadata(BaseModel):
    """图纸文档元信息。"""

    unit: Literal["mm", "cm", "m"] = "mm"
    host_name: str
    host_version: str | None = None
    tangent_version: str | None = None
    missing_fonts: list[str] = Field(default_factory=list)
    extracted_at: datetime | None = None


class LayerInfo(BaseModel):
    """图层状态表条目。"""

    name: str
    color_index: int = Field(ge=0, le=256)
    linetype: str = "Continuous"
    is_locked: bool = False
    is_frozen: bool = False
    is_off: bool = False
    is_plottable: bool = True


class SheetFrame(BaseModel):
    """识别出的逻辑图幅边界与标题栏信息。"""

    sheet_id: str
    layout_name: str
    doc_id: str | None = None
    doc_name: str | None = None
    drawing_no: str | None = None
    drawing_title: str | None = None
    scale_text: str | None = None
    scale_factor: float | None = Field(default=None, gt=0)
    discipline: Discipline | None = None
    title_block_uid: str | None = None
    bbox: tuple[float, float, float, float]


class EntityGeometry(BaseModel):
    """图元标准化二维几何表达。"""

    points: list[tuple[float, float]] = Field(default_factory=list)
    bulges: list[float] = Field(default_factory=list)
    closed: bool = False
    center: tuple[float, float] | None = None
    radius: float | None = Field(default=None, ge=0)
    start_angle: float | None = None
    end_angle: float | None = None
    length: float | None = Field(default=None, ge=0)
    area: float | None = Field(default=None, ge=0)


class TextInfo(BaseModel):
    """文字与引线文本属性。"""

    raw_text: str
    plain_text: str
    style_name: str = "Standard"
    font_name: str | None = None
    height: float = Field(ge=0)
    rotation: float = 0.0
    is_exploded_dim: bool = False


class BlockInfo(BaseModel):
    """块引用与属性字典。"""

    block_name: str
    effective_name: str
    scale: tuple[float, float, float] = (1.0, 1.0, 1.0)
    rotation: float = 0.0
    attributes: dict[str, str] = Field(default_factory=dict)
    block_path: list[str] = Field(default_factory=list)


class DimensionInfo(BaseModel):
    """尺寸标注语义信息。"""

    measured_value: float
    override_text: str | None = None
    dim_style: str
    dim_scale: float = Field(default=1.0, gt=0)
    is_associative: bool = True


class ProxyInfo(BaseModel):
    """自定义代理实体扩展信息。"""

    rx_class: str
    extracted_by_explode: bool = False
    extension_props: dict[str, Any] = Field(default_factory=dict)


class TableCell(BaseModel):
    """AutoCAD 原生表格单元格。"""

    row: int = Field(ge=0)
    col: int = Field(ge=0)
    text: str


class TableInfo(BaseModel):
    """AutoCAD 原生表格实体内容。"""

    rows: int = Field(ge=0)
    cols: int = Field(ge=0)
    cells: list[TableCell] = Field(default_factory=list)


class DrawingEntity(BaseModel):
    """标准化图元实体。"""

    uid: str = Field(pattern=r"^[^:]+:[^:]+:[0-9A-Fa-f]+$")
    handle: str
    layout_name: str
    sheet_id: str | None = None
    entity_type: EntityType
    semantic_role: SemanticRole = "unclassified"
    layer: str
    color_index: int = Field(ge=0, le=256)
    linetype: str
    z_min: float
    z_max: float
    bbox: tuple[float, float, float, float]
    geometry: EntityGeometry | None = None
    text_info: TextInfo | None = None
    block_info: BlockInfo | None = None
    dim_info: DimensionInfo | None = None
    proxy_info: ProxyInfo | None = None
    table_info: TableInfo | None = None
    is_readonly_xref: bool = False
    is_in_block: bool = False
    xref_source_path: str | None = None
    geometry_hash: str


class DrawingSnapshot(BaseModel):
    """CAD 插件与 Web 解析器提交的统一图纸快照。"""

    schema_version: Literal["1.0.0"] = "1.0.0"
    doc_id: str = Field(min_length=1)
    doc_name: str = Field(min_length=1)
    snapshot_mode: Literal["full", "delta"] = "full"
    profile_id: str | None = None
    metadata: DocumentMetadata
    layers: list[LayerInfo] = Field(default_factory=list)
    sheets: list[SheetFrame] = Field(default_factory=list)
    entities: list[DrawingEntity] = Field(default_factory=list)
    deleted_uids: list[str] = Field(default_factory=list)


class FixAction(BaseModel):
    """下发给 CAD 插件端执行的一键修复指令。"""

    action_id: str
    action_type: FixActionType
    target_uid: str
    params: dict[str, Any] = Field(default_factory=dict)
    require_confirm: bool = False
    description: str | None = None


class SourceAnchor(BaseModel):
    """问题涉及的图纸条文或图元原文出处定位点，支持前端逐条点击跳转。"""

    label: str
    excerpt: str = ""
    uid: str | None = None
    bbox: tuple[float, float, float, float] | None = None


class ReviewIssue(BaseModel):
    """单条审查问题记录。"""

    issue_id: str
    rule_id: str
    rule_layer: RuleLayer
    discipline: Discipline
    severity: Severity
    doc_id: str | None = None
    doc_name: str | None = None
    sheet_id: str | None = None
    title: str
    description: str
    code_reference: str | None = None
    suggestion: str | None = None
    target_uids: list[str] = Field(default_factory=list)
    related_uids: list[str] = Field(default_factory=list)
    highlight_bboxes: list[tuple[float, float, float, float]] = Field(default_factory=list)
    source_anchors: list[SourceAnchor] = Field(default_factory=list)
    is_exempted: bool = False
    exemption_reason: str | None = None
    fix_actions: list[FixAction] = Field(default_factory=list)


class ReviewSummary(BaseModel):
    """审查统计汇总。"""

    total_issues: int = Field(ge=0)
    error_count: int = Field(ge=0)
    warning_count: int = Field(ge=0)
    info_count: int = Field(ge=0)
    exempted_count: int = Field(ge=0)
    autofixable_count: int = Field(ge=0)


class CrossFileDocSummary(BaseModel):
    """跨文件审查中单个 DWG 文件的统计汇总。"""

    doc_id: str
    doc_name: str
    sheet_count: int = Field(ge=0)
    issue_count: int = Field(ge=0)
    error_count: int = Field(ge=0)
    warning_count: int = Field(ge=0)
    info_count: int = Field(ge=0)


class ReviewResult(BaseModel):
    """核心审查内核输出契约。"""

    schema_version: Literal["1.0.0"] = "1.0.0"
    review_id: str
    doc_id: str
    review_mode: Literal["single", "cross_file"] = "single"
    profile_id: str | None = None
    elapsed_ms: float = Field(default=0.0, ge=0)
    summary: ReviewSummary
    doc_summaries: list[CrossFileDocSummary] = Field(default_factory=list)
    issues: list[ReviewIssue] = Field(default_factory=list)


class LayerMapping(BaseModel):
    """图层正则映射规则。"""

    semantic_role: str
    layer_patterns: list[str]
    canonical_layer: str | None = None
    priority: int = 0


class BlockMapping(BaseModel):
    """块名正则映射规则。"""

    semantic_role: str
    block_name_patterns: list[str]
    priority: int = 0


class AttributeAliases(BaseModel):
    """图框块属性别名组。"""

    drawing_no: list[str] = Field(default_factory=list)
    drawing_title: list[str] = Field(default_factory=list)
    scale: list[str] = Field(default_factory=list)
    revision: list[str] = Field(default_factory=list)


class TitleBlockSpec(BaseModel):
    """图框解析配置。"""

    block_name_patterns: list[str] = Field(default_factory=list)
    attribute_aliases: AttributeAliases = Field(default_factory=AttributeAliases)


class TagPatterns(BaseModel):
    """编号与索引正则配置。"""

    door_window_code: str | None = None
    material_code: str | None = None
    detail_callout: str | None = None


class RuleOverride(BaseModel):
    """单条规则的启用状态与阈值覆盖。"""

    enabled: bool = True
    severity: Severity | None = None
    params: dict[str, Any] = Field(default_factory=dict)


class AutofixPolicy(BaseModel):
    """一键修复安全策略。"""

    locked_layer_behavior: Literal["skip", "prompt_unlock"] = "skip"
    require_confirm_for_block_edit: bool = True
    max_batch_size: int = Field(default=500, ge=1)
    allowed_actions: list[str] = Field(default_factory=list)


class TenantProfile(BaseModel):
    """企业与项目级制图标准模板。"""

    schema_version: Literal["1.0.0"] = "1.0.0"
    profile_id: str
    profile_name: str
    discipline: Literal["arch", "interior", "mixed"]
    building_type: Literal[
        "residential", "commercial", "office", "hotel", "medical", "general"
    ] = "general"
    layer_mappings: list[LayerMapping] = Field(default_factory=list)
    block_mappings: list[BlockMapping] = Field(default_factory=list)
    title_block_spec: TitleBlockSpec
    tag_patterns: TagPatterns = Field(default_factory=TagPatterns)
    rule_overrides: dict[str, RuleOverride] = Field(default_factory=dict)
    autofix_policy: AutofixPolicy


class ExemptionRecord(BaseModel):
    """基于几何哈希的误报豁免记录。"""

    exemption_id: str
    project_id: str
    rule_id: str
    target_uid: str
    geometry_hash: str
    reason: str
    approved_by: str | None = None
    approved_at: datetime | None = None
