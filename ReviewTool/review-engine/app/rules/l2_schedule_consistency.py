"""L2 级：门窗表/材料表与图面实体标注双向一致性核对。"""

from __future__ import annotations

import re

from app.rules.base import BaseRule, RuleContext
from app.schemas import DrawingEntity, ReviewIssue, SheetFrame, SourceAnchor

MATERIAL_TABLE_KEYWORDS = ("材料表", "物料表", "饰面表", "做法表", "装饰材料")
DOOR_TABLE_KEYWORDS = ("门窗表", "门表", "窗表")

# 匹配常见精装材料编号（WD-01 / ST-02 / MT-01 / TL-01 / PT-01 / GL-01 / WP-01 / CP-01 / FAB-01 / PL-01 等）
MATERIAL_CODE_RE = re.compile(
    r"(?<![A-Za-z0-9\-])((?:WD|ST|MT|TL|PT|GL|WP|CP|FAB|PL|AL|SS|MR|GW|GY)[-－]?\d{2,3}[A-Za-z]?)(?![A-Za-z0-9\-])",
    re.IGNORECASE,
)

# 匹配常见建筑/室内门窗编号（M01 / M-01 / FM-01 / FM01 / D-01 / MC-01 / C01 等）
DOOR_CODE_RE = re.compile(
    r"(?<![A-Za-z0-9\-])((?:FM|MC|LM|M|D|C)[-－]?\d{2,4}[A-Za-z]?)(?![A-Za-z0-9\-])",
    re.IGNORECASE,
)


def _normalize_code(raw: str) -> str:
    return re.sub(r"[\s\-－]+", "-", raw.strip().upper())


def _point_in_bbox(px: float, py: float, bbox: tuple[float, float, float, float]) -> bool:
    return bbox[0] <= px <= bbox[2] and bbox[1] <= py <= bbox[3]


def _entity_center(ent: DrawingEntity) -> tuple[float, float]:
    return ((ent.bbox[0] + ent.bbox[2]) * 0.5, (ent.bbox[1] + ent.bbox[3]) * 0.5)


def _find_table_zones(
    sheets: list[SheetFrame],
    entities: list[DrawingEntity],
    keywords: tuple[str, ...],
) -> tuple[set[str], list[tuple[float, float, float, float]]]:
    """定位包含特定表格（材料表/门窗表）的图框 sheet_id 或局部表头包围盒。"""
    sheet_ids: set[str] = set()
    header_zones: list[tuple[float, float, float, float]] = []

    for sf in sheets:
        title = (sf.drawing_title or "").strip()
        if any(k in title for k in keywords):
            sheet_ids.add(sf.sheet_id)

    for ent in entities:
        if ent.text_info is None:
            continue
        txt = ent.text_info.plain_text.strip()
        if len(txt) > 30:
            continue
        if any(k in txt for k in keywords):
            if ent.sheet_id:
                sheet_ids.add(ent.sheet_id)
            else:
                # 若无图框归属，以表头标题向下/向右扩展估算表区范围
                x0, y0, x1, y1 = ent.bbox
                h = max(ent.text_info.height, 3.0)
                header_zones.append((x0 - h * 40.0, y0 - h * 180.0, x1 + h * 120.0, y1 + h * 10.0))

    return sheet_ids, header_zones


def _is_in_zones(
    ent: DrawingEntity,
    sheet_ids: set[str],
    header_zones: list[tuple[float, float, float, float]],
) -> bool:
    if ent.sheet_id and ent.sheet_id in sheet_ids:
        return True
    if header_zones:
        cx, cy = _entity_center(ent)
        for z in header_zones:
            if _point_in_bbox(cx, cy, z):
                return True
    return False


class ScheduleConsistencyRule(BaseRule):
    """L2-TBL-001: 材料表 / 门窗表与图面标注双向一致性核对。"""

    rule_id = "L2-TBL-001"
    rule_layer = "L2"
    discipline = "arch"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        sheets = ctx.snapshot.sheets
        entities = ctx.snapshot.entities
        if not entities:
            return []

        issues: list[ReviewIssue] = []

        # 1. 材料表 vs 图面材料编号核对
        mat_sheets, mat_zones = _find_table_zones(sheets, entities, MATERIAL_TABLE_KEYWORDS)
        if mat_sheets or mat_zones:
            issues.extend(
                self._check_pair(
                    ctx=ctx,
                    table_label="材料表",
                    code_re=MATERIAL_CODE_RE,
                    table_sheets=mat_sheets,
                    table_zones=mat_zones,
                    entities=entities,
                )
            )

        # 2. 门窗表 vs 图面门窗编号核对
        door_sheets, door_zones = _find_table_zones(sheets, entities, DOOR_TABLE_KEYWORDS)
        if door_sheets or door_zones:
            issues.extend(
                self._check_pair(
                    ctx=ctx,
                    table_label="门窗表",
                    code_re=DOOR_CODE_RE,
                    table_sheets=door_sheets,
                    table_zones=door_zones,
                    entities=entities,
                )
            )

        return issues

    def _check_pair(
        self,
        ctx: RuleContext,
        table_label: str,
        code_re: re.Pattern[str],
        table_sheets: set[str],
        table_zones: list[tuple[float, float, float, float]],
        entities: list[DrawingEntity],
    ) -> list[ReviewIssue]:
        table_codes: dict[str, DrawingEntity] = {}
        drawing_codes: dict[str, DrawingEntity] = {}

        for ent in entities:
            in_table = _is_in_zones(ent, table_sheets, table_zones)
            texts_to_scan: list[str] = []
            if ent.text_info is not None and ent.text_info.plain_text:
                texts_to_scan.append(ent.text_info.plain_text)
            if ent.block_info is not None:
                if ent.block_info.block_name:
                    texts_to_scan.append(ent.block_info.block_name)
                for val in ent.block_info.attributes.values():
                    if val:
                        texts_to_scan.append(val)

            if not texts_to_scan:
                continue

            for raw_text in texts_to_scan:
                for m in code_re.finditer(raw_text):
                    code = _normalize_code(m.group(1))
                    if in_table:
                        table_codes.setdefault(code, ent)
                    else:
                        drawing_codes.setdefault(code, ent)

        # 若仅有表或仅有图面（例如单独一张纯材料表图纸），不强行报双向缺失
        if not table_codes or not drawing_codes:
            return []

        issues: list[ReviewIssue] = []

        # 图面引用了但表格缺失（高优先 warning）
        missing_in_table = sorted(c for c in drawing_codes if c not in table_codes)
        for code in missing_in_table[:15]:
            ent = drawing_codes[code]
            excerpt = ent.text_info.plain_text.strip() if ent.text_info else (ent.block_info.block_name if ent.block_info else code)
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="warning",
                    sheet_id=ent.sheet_id,
                    title=f"图面编号 [{code}] 在《{table_label}》中缺失",
                    description=f"图面中已标注或使用编号 \"{code}\"，但在当前识别到的《{table_label}》内未找到对应条目。",
                    suggestion=f"请核查并在《{table_label}》中补充 [{code}] 的规格做法，或修正图面误标编号。",
                    entities=[ent],
                    highlight_bboxes=[ent.bbox],
                    source_anchors=[
                        SourceAnchor(label="图面引用", excerpt=excerpt[:120], uid=ent.uid, bbox=ent.bbox)
                    ],
                )
            )

        # 表格列了但图面未见使用（提示 info）
        unused_in_drawing = sorted(c for c in table_codes if c not in drawing_codes)
        for code in unused_in_drawing[:15]:
            ent = table_codes[code]
            excerpt = ent.text_info.plain_text.strip() if ent.text_info else code
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="info",
                    sheet_id=ent.sheet_id,
                    title=f"《{table_label}》编号 [{code}] 在图面中未见引用",
                    description=f"《{table_label}》中列出了编号 \"{code}\"，但在表外图面文字与块属性中未检测到对应引用。",
                    suggestion=f"请确认 [{code}] 是否已在图面漏标、或属于已取消项目需从《{table_label}》中删除。",
                    entities=[ent],
                    highlight_bboxes=[ent.bbox],
                    source_anchors=[
                        SourceAnchor(label="表格条目", excerpt=excerpt[:120], uid=ent.uid, bbox=ent.bbox)
                    ],
                )
            )

        return issues


QTY_HEADER_RE = re.compile(r"^(?:数量|樘数|总数|合计|共)$")
PURE_INT_RE = re.compile(r"^\d{1,3}$")


class ScheduleQuantityRule(BaseRule):
    """L2-TBL-002: 门窗表数量列与图面门窗图块数量对账检查。"""

    rule_id = "L2-TBL-002"
    rule_layer = "L2"
    discipline = "arch"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        sheets = ctx.snapshot.sheets
        entities = ctx.snapshot.entities
        if not entities:
            return []

        door_sheets, door_zones = _find_table_zones(sheets, entities, DOOR_TABLE_KEYWORDS)
        if not door_sheets and not door_zones:
            return []

        # 1. 查找《门窗表》内“数量/樘数”表头文字的 X 中心坐标，用于按列精准取数
        qty_col_xs: list[float] = []
        table_texts: list[DrawingEntity] = []
        drawing_counts: dict[str, int] = {}
        drawing_sample: dict[str, DrawingEntity] = {}

        for ent in entities:
            in_table = _is_in_zones(ent, door_sheets, door_zones)
            if in_table:
                if ent.text_info is not None and ent.text_info.plain_text.strip():
                    txt = ent.text_info.plain_text.strip()
                    table_texts.append(ent)
                    if QTY_HEADER_RE.match(txt):
                        qty_col_xs.append(_entity_center(ent)[0])
                continue

            # 表外图面统计：优先统计门窗图块（block_ref），避免与文字引注重复计数
            if ent.entity_type == "block_ref" and ent.block_info is not None:
                found_in_block: set[str] = set()
                for raw in [ent.block_info.effective_name, ent.block_info.block_name, *ent.block_info.attributes.values()]:
                    if not raw:
                        continue
                    for m in DOOR_CODE_RE.finditer(raw):
                        found_in_block.add(_normalize_code(m.group(1)))
                for code in found_in_block:
                    drawing_counts[code] = drawing_counts.get(code, 0) + 1
                    drawing_sample.setdefault(code, ent)

        if not qty_col_xs or not drawing_counts:
            return []

        # 2. 从表内文本提取门窗编号行及其同行数量列数字
        code_rows: list[tuple[str, float, float, DrawingEntity]] = []
        qty_cells: list[tuple[int, float, float]] = []

        for ent in table_texts:
            txt = ent.text_info.plain_text.strip()  # type: ignore[union-attr]
            cx, cy = _entity_center(ent)
            h = max(ent.text_info.height if ent.text_info else 3.0, 1.5)  # type: ignore[union-attr]

            if PURE_INT_RE.match(txt):
                val = int(txt)
                if 1 <= val <= 500 and any(abs(cx - qx) <= max(h * 8.0, 20.0) for qx in qty_col_xs):
                    qty_cells.append((val, cx, cy))
                continue

            m = DOOR_CODE_RE.search(txt)
            if m:
                code_rows.append((_normalize_code(m.group(1)), cy, h, ent))

        issues: list[ReviewIssue] = []
        checked: set[str] = set()
        for code, ry, rh, ent in code_rows:
            if code in checked or code not in drawing_counts:
                continue
            # 找同行最近的数量单元格
            matched_qtys = [val for val, _qx, qy in qty_cells if abs(qy - ry) <= max(rh * 1.8, 5.0)]
            if not matched_qtys:
                continue
            checked.add(code)

            table_qty = matched_qtys[0]
            actual_qty = drawing_counts[code]
            if table_qty != actual_qty:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent.sheet_id,
                        title=f"门窗数量不一致：[{code}] 表列 {table_qty} 樘 vs 图面 {actual_qty} 个",
                        description=f"《门窗表》中 [{code}] 统计数量为 {table_qty}，但图面门窗图块实际统计为 {actual_qty}。",
                        suggestion=f"请核对 [{code}] 在平面图中的实际布置数量并同步更新《门窗表》。",
                        entities=[ent, drawing_sample[code]],
                        highlight_bboxes=[ent.bbox],
                        source_anchors=[
                            SourceAnchor(label="门窗表数量", excerpt=f"{code}: {table_qty}", uid=ent.uid, bbox=ent.bbox)
                        ],
                    )
                )
                if len(issues) >= 15:
                    break

        return issues


QTY_HEADER_RE = re.compile(r"^(?:数量|樘数|总数|合计|共)$")
PURE_INT_RE = re.compile(r"^\d{1,3}$")


class ScheduleQuantityRule(BaseRule):
    """L2-TBL-002: 门窗表数量列与图面门窗图块数量对账检查。"""

    rule_id = "L2-TBL-002"
    rule_layer = "L2"
    discipline = "arch"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        sheets = ctx.snapshot.sheets
        entities = ctx.snapshot.entities
        if not entities:
            return []

        door_sheets, door_zones = _find_table_zones(sheets, entities, DOOR_TABLE_KEYWORDS)
        if not door_sheets and not door_zones:
            return []

        # 1. 查找《门窗表》内“数量/樘数”表头文字的 X 中心坐标，用于按列精准取数
        qty_col_xs: list[float] = []
        table_texts: list[DrawingEntity] = []
        drawing_counts: dict[str, int] = {}
        drawing_sample: dict[str, DrawingEntity] = {}

        for ent in entities:
            in_table = _is_in_zones(ent, door_sheets, door_zones)
            if in_table:
                if ent.text_info is not None and ent.text_info.plain_text.strip():
                    txt = ent.text_info.plain_text.strip()
                    table_texts.append(ent)
                    if QTY_HEADER_RE.match(txt):
                        qty_col_xs.append(_entity_center(ent)[0])
                continue

            # 表外图面统计：优先统计门窗图块（block_ref），避免与文字引注重复计数
            if ent.entity_type == "block_ref" and ent.block_info is not None:
                found_in_block: set[str] = set()
                for raw in [ent.block_info.effective_name, ent.block_info.block_name, *ent.block_info.attributes.values()]:
                    if not raw:
                        continue
                    for m in DOOR_CODE_RE.finditer(raw):
                        found_in_block.add(_normalize_code(m.group(1)))
                for code in found_in_block:
                    drawing_counts[code] = drawing_counts.get(code, 0) + 1
                    drawing_sample.setdefault(code, ent)

        if not qty_col_xs or not drawing_counts:
            return []

        # 2. 从表内文本提取门窗编号行及其同行数量列数字
        code_rows: list[tuple[str, float, float, DrawingEntity]] = []
        qty_cells: list[tuple[int, float, float]] = []

        for ent in table_texts:
            txt = ent.text_info.plain_text.strip()  # type: ignore[union-attr]
            cx, cy = _entity_center(ent)
            h = max(ent.text_info.height if ent.text_info else 3.0, 1.5)  # type: ignore[union-attr]

            if PURE_INT_RE.match(txt):
                val = int(txt)
                if 1 <= val <= 500 and any(abs(cx - qx) <= max(h * 8.0, 20.0) for qx in qty_col_xs):
                    qty_cells.append((val, cx, cy))
                continue

            m = DOOR_CODE_RE.search(txt)
            if m:
                code_rows.append((_normalize_code(m.group(1)), cy, h, ent))

        issues: list[ReviewIssue] = []
        checked: set[str] = set()
        for code, ry, rh, ent in code_rows:
            if code in checked or code not in drawing_counts:
                continue
            # 找同行最近的数量单元格
            matched_qtys = [val for val, _qx, qy in qty_cells if abs(qy - ry) <= max(rh * 1.8, 5.0)]
            if not matched_qtys:
                continue
            checked.add(code)

            table_qty = matched_qtys[0]
            actual_qty = drawing_counts[code]
            if table_qty != actual_qty:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent.sheet_id,
                        title=f"门窗数量不一致：[{code}] 表列 {table_qty} 樘 vs 图面 {actual_qty} 个",
                        description=f"《门窗表》中 [{code}] 统计数量为 {table_qty}，但图面门窗图块实际统计为 {actual_qty}。",
                        suggestion=f"请核对 [{code}] 在平面图中的实际布置数量并同步更新《门窗表》。",
                        entities=[ent, drawing_sample[code]],
                        highlight_bboxes=[ent.bbox],
                        source_anchors=[
                            SourceAnchor(label="门窗表数量", excerpt=f"{code}: {table_qty}", uid=ent.uid, bbox=ent.bbox)
                        ],
                    )
                )
                if len(issues) >= 15:
                    break

        return issues

