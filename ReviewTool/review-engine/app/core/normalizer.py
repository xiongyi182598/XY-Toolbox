"""图纸快照标准化管线：非标图层/块映射、图幅空间归属与空间图签识别。"""

from __future__ import annotations

import re
from typing import get_args

from app.schemas import DrawingEntity, DrawingSnapshot, SemanticRole, SheetFrame, TenantProfile

VALID_ROLES: set[str] = set(get_args(SemanticRole))

# 常见国内施工图图号格式（如 A-101, ID-01, SN-02, 1F-ZP-01, 1F-BLP-01）
DRAWING_NO_RE = re.compile(r"^(?:[A-Za-z0-9]{1,5}[-.])?[A-Za-z0-9]{1,5}[-.]?\d{1,4}(?:[-.]\d{1,3})?[A-Za-z]?$")
PAPER_SIZE_RE = re.compile(r"^A[0-4](?:加长)?$", re.IGNORECASE)
NON_DRAWING_NO_RE = re.compile(
    r"^(?:DN\d{1,4}|DE\d{1,4}|PN\d{1,3}|DG\d{1,4}|SDR\d{1,3}|OD\d{1,4}|SN\d{1,3}|"
    r"C\d{2}|LC\d{1,2}|M\d{1,2}|MU\d{1,2}|Q\d{3}|HRB\d{3}|HPB\d{3}|IP\d{2}|"
    r"BV\d+|BVR\d+|YJV\d+|JDG\d+|KBG\d+|RC\d+|SC\d+)$",
    re.IGNORECASE,
)
DRAWING_NO_LABELED_RE = re.compile(r"(?:图\s*号|DWG\s*NO\.?|NO\.?)\s*[:：]?\s*([A-Za-z0-9]{0,5}[-.]?[A-Za-z]{1,5}[-.]?\d{1,4}(?:[-.]\d{1,3})?[A-Za-z]?)", re.IGNORECASE)
DRAWING_TITLE_LABELED_RE = re.compile(r"(?:图\s*名|图纸名称|TITLE)\s*[:：]?\s*(.+)", re.IGNORECASE)

COMMON_SHEET_TITLES = (
    "封面",
    "图纸目录",
    "目录",
    "设计说明",
    "施工说明",
    "材料表",
    "物料表",
    "平面布置图",
    "平面图",
    "总平图",
    "天花布置图",
    "天花综合图",
    "天花图",
    "综合图",
    "地坪铺贴图",
    "立面图",
    "节点详图",
    "大样图",
    "节点图",
    "详图",
    "门表",
)


def _compile_patterns(patterns: list[str]) -> list[re.Pattern[str]]:
    return [re.compile(pat, re.IGNORECASE) for pat in patterns]


def _bbox_contains_center(container: tuple[float, float, float, float], inner: tuple[float, float, float, float]) -> bool:
    cx = (inner[0] + inner[2]) * 0.5
    cy = (inner[1] + inner[3]) * 0.5
    return container[0] <= cx <= container[2] and container[1] <= cy <= container[3]


class SnapshotNormalizer:
    """根据 TenantProfile 对原始快照执行本体语义映射、图幅归属与空间图签补全。"""

    def normalize(self, snapshot: DrawingSnapshot, profile: TenantProfile | None) -> DrawingSnapshot:
        """返回标准化后的快照副本（不修改调用方原对象）。"""
        normalized = snapshot.model_copy(deep=True)

        layer_rules: list[tuple[int, str, list[re.Pattern[str]]]] = []
        block_rules: list[tuple[int, str, list[re.Pattern[str]]]] = []
        if profile is not None:
            layer_rules = sorted(
                [
                    (m.priority, m.semantic_role, _compile_patterns(m.layer_patterns))
                    for m in profile.layer_mappings
                    if m.semantic_role in VALID_ROLES
                ],
                key=lambda x: x[0],
                reverse=True,
            )
            block_rules = sorted(
                [
                    (m.priority, m.semantic_role, _compile_patterns(m.block_name_patterns))
                    for m in profile.block_mappings
                    if m.semantic_role in VALID_ROLES
                ],
                key=lambda x: x[0],
                reverse=True,
            )

        # 当客户端未识别到带标准命名块的图框（例如普通矩形块、闭合多段线或炸开边框）时，从空间几何+图签区文字自动补全图幅
        self._auto_detect_sheet_frames(normalized)

        sheets_by_layout: dict[str, list[SheetFrame]] = {}
        for sheet in normalized.sheets:
            sheets_by_layout.setdefault(sheet.layout_name, []).append(sheet)

        for entity in normalized.entities:
            if entity.sheet_id is None:
                entity.sheet_id = self._resolve_sheet_id(entity, sheets_by_layout)

            if entity.semantic_role == "unclassified" and profile is not None:
                entity.semantic_role = self._resolve_semantic_role(entity, layer_rules, block_rules)

        # 对缺少块属性的图框，从其内部图签区文字补全图号与图名
        self._enrich_sheet_metadata_from_texts(normalized)
        return normalized

    @staticmethod
    def _resolve_sheet_id(
        entity: DrawingEntity,
        sheets_by_layout: dict[str, list[SheetFrame]],
    ) -> str | None:
        candidates = sheets_by_layout.get(entity.layout_name, [])
        for sheet in candidates:
            if _bbox_contains_center(sheet.bbox, entity.bbox):
                return sheet.sheet_id
        return None

    @staticmethod
    def _resolve_semantic_role(
        entity: DrawingEntity,
        layer_rules: list[tuple[int, str, list[re.Pattern[str]]]],
        block_rules: list[tuple[int, str, list[re.Pattern[str]]]],
    ) -> SemanticRole:
        if entity.block_info is not None:
            bname = entity.block_info.effective_name or entity.block_info.block_name
            for _, role, patterns in block_rules:
                if any(p.search(bname) for p in patterns):
                    return role  # type: ignore[return-value]

        for _, role, patterns in layer_rules:
            if any(p.search(entity.layer) for p in patterns):
                return role  # type: ignore[return-value]

        return "unclassified"

    @staticmethod
    def _auto_detect_sheet_frames(snapshot: DrawingSnapshot) -> None:
        """基于闭合图框几何轮廓 + 右下角图签关键字空间特征，补全未通过块名命中的图幅。"""
        # 严格识别图签特有字段（含“工程名称/图纸名称/图别/审定”或带冒号的“图名:/图号:”），避免把目录表头“图号/图名”误认作图签簇
        signoff_label_re = re.compile(
            r"^(?:(?:图\s*纸\s*名\s*称|工\s*程\s*名\s*称|工\s*程\s*编\s*号|子\s*项\s*名\s*称|图\s*别|审\s*定|校\s*对|制\s*图)\s*[:：]?|(?:图\s*名|图\s*号)\s*[:：])$"
        )
        ents_by_layout: dict[str, list[DrawingEntity]] = {}
        for ent in snapshot.entities:
            ents_by_layout.setdefault(ent.layout_name, []).append(ent)

        existing_by_layout: dict[str, list[SheetFrame]] = {}
        for s in snapshot.sheets:
            existing_by_layout.setdefault(s.layout_name, []).append(s)

        def _is_in_bottom_right(frame_box: tuple[float, float, float, float], txt_box: tuple[float, float, float, float]) -> bool:
            min_x, min_y, max_x, max_y = frame_box
            w = max(max_x - min_x, 1.0)
            h = max(max_y - min_y, 1.0)
            cx = (txt_box[0] + txt_box[2]) * 0.5
            cy = (txt_box[1] + txt_box[3]) * 0.5
            return (min_x + 0.45 * w <= cx <= max_x + 2.0) and (min_y - 2.0 <= cy <= min_y + 0.48 * h)

        def _count_signoff_anchors(frame_box: tuple[float, float, float, float], anchors: list[DrawingEntity]) -> int:
            return sum(1 for a in anchors if _is_in_bottom_right(frame_box, a.bbox))

        for layout_name, ents in ents_by_layout.items():
            # 若该布局已有完整图框覆盖，暂不重复探测（允许部分炸开布局补漏）
            anchors = [
                e for e in ents
                if e.text_info and signoff_label_re.match(re.sub(r"\s+", "", e.text_info.plain_text.strip()))
            ]
            if len(anchors) < 2:
                continue

            candidates: list[tuple[tuple[float, float, float, float], DrawingEntity | None]] = []

            # 1. 块参照 / 闭合多段线矩形外框（含首尾坐标重合但 Closed=False 的伪未闭合多段线、以及外部参照图框）
            for ent in ents:
                if ent.entity_type not in ("block_ref", "polyline"):
                    continue
                bx = ent.bbox
                w = bx[2] - bx[0]
                h = bx[3] - bx[1]
                if w < 200.0 or h < 140.0:
                    continue
                if ent.entity_type == "polyline" and ent.geometry and ent.geometry.closed is False:
                    pts = ent.geometry.points
                    if len(pts) < 4:
                        continue
                    end_gap = ((pts[0][0] - pts[-1][0]) ** 2 + (pts[0][1] - pts[-1][1]) ** 2) ** 0.5
                    if end_gap > max(w, h) * 0.02:
                        continue
                ratio = w / h
                if not (0.35 <= ratio <= 4.0):
                    continue
                if _count_signoff_anchors(bx, anchors) >= 2:
                    candidates.append((bx, ent))

            # 2. 炸开后的四边直线外框（长水平线 + 长垂直线围合）
            h_lines: list[tuple[float, float, float]] = []  # (y, x0, x1)
            v_lines: list[tuple[float, float, float]] = []  # (x, y0, y1)
            for ent in ents:
                if ent.is_readonly_xref or ent.entity_type != "line" or not ent.geometry or len(ent.geometry.points) < 2:
                    continue
                p1, p2 = ent.geometry.points[0], ent.geometry.points[-1]
                dx = abs(p1[0] - p2[0])
                dy = abs(p1[1] - p2[1])
                if dy <= 1.0 and dx >= 200.0:
                    h_lines.append(((p1[1] + p2[1]) * 0.5, min(p1[0], p2[0]), max(p1[0], p2[0])))
                elif dx <= 1.0 and dy >= 140.0:
                    v_lines.append(((p1[0] + p2[0]) * 0.5, min(p1[1], p2[1]), max(p1[1], p2[1])))

            if len(h_lines) >= 2 and len(v_lines) >= 2:
                for x_left, ly0, ly1 in v_lines:
                    for x_right, ry0, ry1 in v_lines:
                        w = x_right - x_left
                        if w < 200.0:
                            continue
                        tol = max(w * 0.02, 5.0)
                        if abs(ly0 - ry0) > tol or abs(ly1 - ry1) > tol:
                            continue
                        y_bot = min(ly0, ry0)
                        y_top = max(ly1, ry1)
                        h = y_top - y_bot
                        if h < 140.0 or not (0.35 <= w / h <= 4.0):
                            continue
                        has_bot = any(abs(hy - y_bot) <= tol and hx0 <= x_left + tol and hx1 >= x_right - tol for hy, hx0, hx1 in h_lines)
                        has_top = any(abs(hy - y_top) <= tol and hx0 <= x_left + tol and hx1 >= x_right - tol for hy, hx0, hx1 in h_lines)
                        if has_bot and has_top:
                            bx = (x_left, y_bot, x_right, y_top)
                            if _count_signoff_anchors(bx, anchors) >= 2:
                                candidates.append((bx, None))

            # 去重外包大框与内外双层框线：
            # (a) 若某大框严格包裹了 >=2 个互不重叠的独立子图框（如整套总外框），则丢弃总外框保留各分图框；
            # (b) 同图幅内框占外框面积 >= 70% 时保留外框。
            filtered_candidates: list[tuple[tuple[float, float, float, float], DrawingEntity | None]] = []
            for i, (bx, ref_ent) in enumerate(candidates):
                area_b = max((bx[2] - bx[0]) * (bx[3] - bx[1]), 1.0)
                inner_count = 0
                for j, (ib, _) in enumerate(candidates):
                    if i == j:
                        continue
                    area_i = (ib[2] - ib[0]) * (ib[3] - ib[1])
                    if (
                        area_i / area_b < 0.65
                        and bx[0] - 5.0 <= ib[0]
                        and bx[1] - 5.0 <= ib[1]
                        and ib[2] <= bx[2] + 5.0
                        and ib[3] <= bx[3] + 5.0
                    ):
                        inner_count += 1
                if inner_count >= 2:
                    continue
                filtered_candidates.append((bx, ref_ent))

            deduped: list[tuple[tuple[float, float, float, float], DrawingEntity | None]] = []
            for bx, ref_ent in sorted(filtered_candidates, key=lambda c: -((c[0][2] - c[0][0]) * (c[0][3] - c[0][1]))):
                area_b = (bx[2] - bx[0]) * (bx[3] - bx[1])
                matched_outer = False
                for idx, (eb, e_ent) in enumerate(deduped):
                    pad = max((eb[2] - eb[0]) * 0.02, 5.0)
                    if eb[0] - pad <= bx[0] and eb[1] - pad <= bx[1] and bx[2] <= eb[2] + pad and bx[3] <= eb[3] + pad:
                        area_e = max((eb[2] - eb[0]) * (eb[3] - eb[1]), 1.0)
                        if area_b / area_e >= 0.65:
                            if e_ent is None and ref_ent is not None:
                                deduped[idx] = (eb, ref_ent)
                            matched_outer = True
                            break
                if not matched_outer:
                    deduped.append((bx, ref_ent))

            # 3. 兜底：若图框外框在只读 Xref 中或已被裁碎（含同空间多张图框），按右下角图签锚点+图名图号块聚类合成各独立逻辑图幅
            existing_frames = existing_by_layout.get(layout_name, [])
            title_blocks_as_anchors = [
                e for e in ents
                if e.block_info and e.block_info.attributes
                and any(k in (e.block_info.effective_name or e.block_info.block_name) for k in ("图名", "图号", "图签", "TITLE"))
            ]
            cluster_seeds = anchors + title_blocks_as_anchors
            if cluster_seeds:
                typical_h = max((a.text_info.height for a in anchors if a.text_info), default=3.0)
                clusters: list[list[DrawingEntity]] = []
                for a in sorted(cluster_seeds, key=lambda e: (e.bbox[0], -e.bbox[1])):
                    ax = (a.bbox[0] + a.bbox[2]) * 0.5
                    ay = (a.bbox[1] + a.bbox[3]) * 0.5
                    ah = max(a.text_info.height if a.text_info else typical_h, typical_h, 2.0)
                    dist_x_tol = max(ah * 70.0, 240.0)
                    dist_y_tol = max(ah * 60.0, 200.0)
                    placed = False
                    for cl in clusters:
                        cx = sum((x.bbox[0] + x.bbox[2]) * 0.5 for x in cl) / len(cl)
                        cy = sum((x.bbox[1] + x.bbox[3]) * 0.5 for x in cl) / len(cl)
                        if abs(ax - cx) <= dist_x_tol and abs(ay - cy) <= dist_y_tol:
                            cl.append(a)
                            placed = True
                            break
                    if not placed:
                        clusters.append([a])

                valid_clusters = [
                    cl for cl in clusters
                    if len(cl) >= 2 or any(e.block_info is not None for e in cl)
                ]
                uncovered_clusters = [
                    cl for cl in valid_clusters
                    if not any(
                        _bbox_contains_center(bx, cl[0].bbox)
                        for bx, _ in deduped
                    )
                    and not any(
                        _bbox_contains_center(s.bbox, cl[0].bbox)
                        for s in existing_frames
                    )
                ]
                if len(valid_clusters) == 1 and not deduped and not existing_frames and uncovered_clusters:
                    all_xs = [e.bbox[0] for e in ents] + [e.bbox[2] for e in ents]
                    all_ys = [e.bbox[1] for e in ents] + [e.bbox[3] for e in ents]
                    if all_xs and all_ys:
                        deduped.append(((min(all_xs), min(all_ys), max(all_xs), max(all_ys)), None))
                elif uncovered_clusters:
                    # 同空间存在多张无外框图幅：以邻接图签簇中线切分各自完整图幅范围，避免顶部目录行被截断漏归属
                    layout_min_x = min(e.bbox[0] for e in ents) - 10.0
                    layout_min_y = min(e.bbox[1] for e in ents) - 10.0
                    layout_max_x = max(e.bbox[2] for e in ents) + 10.0
                    layout_max_y = max(e.bbox[3] for e in ents) + 10.0
                    all_cl_centers = [
                        (
                            sum((x.bbox[0] + x.bbox[2]) * 0.5 for x in cl) / len(cl),
                            sum((x.bbox[1] + x.bbox[3]) * 0.5 for x in cl) / len(cl),
                        )
                        for cl in valid_clusters
                    ]
                    for cl in uncovered_clusters:
                        cx0 = min(x.bbox[0] for x in cl)
                        cy0 = min(x.bbox[1] for x in cl)
                        cx1 = max(x.bbox[2] for x in cl)
                        cy1 = max(x.bbox[3] for x in cl)
                        cw = max(cx1 - cx0, 80.0)
                        ch = max(cy1 - cy0, 100.0)
                        bx0 = layout_min_x
                        by0 = max(layout_min_y, cy0 - ch * 0.35)
                        bx1 = min(layout_max_x, cx1 + cw * 0.35)
                        by1 = layout_max_y
                        c_mid_x = (cx0 + cx1) * 0.5
                        c_mid_y = (cy0 + cy1) * 0.5
                        # 按邻接图签簇位置裁剪左/右/下/上边界，互不吞并
                        for ox, oy in all_cl_centers:
                            if abs(ox - c_mid_x) < 1.0 and abs(oy - c_mid_y) < 1.0:
                                continue
                            if abs(oy - c_mid_y) <= ch * 3.0:
                                if ox < c_mid_x:
                                    bx0 = max(bx0, (ox + c_mid_x) * 0.5 + 1.0)
                                elif ox > c_mid_x:
                                    bx1 = min(bx1, (ox + c_mid_x) * 0.5 - 1.0)
                            if abs(ox - c_mid_x) <= cw * 3.0:
                                if oy > c_mid_y:
                                    by1 = min(by1, (oy + c_mid_y) * 0.5 - 1.0)
                                elif oy < c_mid_y:
                                    by0 = max(by0, (oy + c_mid_y) * 0.5 + 1.0)
                        ref_blk = next((e for e in cl if e.block_info is not None), None)
                        deduped.append(((bx0, by0, bx1, by1), ref_blk))

            for idx, (bx, ref_ent) in enumerate(deduped):
                already_covered = any(
                    _bbox_contains_center(s.bbox, bx) or _bbox_contains_center(bx, s.bbox)
                    for s in existing_frames
                )
                if already_covered:
                    continue
                handle_tag = ref_ent.handle if ref_ent is not None else f"AUTO{idx + 1:02d}"
                frame = SheetFrame(
                    sheet_id=f"{layout_name}:{handle_tag}",
                    layout_name=layout_name,
                    title_block_uid=ref_ent.uid if ref_ent is not None else None,
                    bbox=bx,
                )
                snapshot.sheets.append(frame)
                existing_frames.append(frame)

    @staticmethod
    def _enrich_sheet_metadata_from_texts(snapshot: DrawingSnapshot) -> None:
        label_no_re = re.compile(r"^(?:图号|SHEETNO\.?|DWGNO\.?)[:：]?$", re.IGNORECASE)
        label_title_re = re.compile(r"^(?:图纸名称|图名|TITLE|DESCRIPTION)[:：]?$", re.IGNORECASE)
        any_label_re = re.compile(
            r"^(?:工程名称|工程编号|子项名称|图纸名称|图名|图号|图别|日期|审定|审核|校对|项目主持|专业负责|设计|制图|修正|图幅|备注|比例|序号|REVISION|DESCRIPTION|SHEET|REMARK|SCALE|DATE|NO\.?|SHEETNO\.?|DWGNO\.?)[:：]?$",
            re.IGNORECASE,
        )

        def _find_adjacent_value(label_ent: DrawingEntity, pool: list[DrawingEntity], max_dx: float) -> str | None:
            lx0, ly0, lx1, ly1 = label_ent.bbox
            lcy = (ly0 + ly1) * 0.5
            lcx = (lx0 + lx1) * 0.5
            lh = max(label_ent.text_info.height if label_ent.text_info else 3.0, 2.0)

            right_cands: list[tuple[float, str]] = []
            below_cands: list[tuple[float, str]] = []
            for cand in pool:
                if cand.uid == label_ent.uid or cand.text_info is None:
                    continue
                val = cand.text_info.plain_text.strip()
                if not val or any_label_re.match(re.sub(r"\s+", "", val)):
                    continue
                cx0, cy0, cx1, cy1 = cand.bbox
                ccy = (cy0 + cy1) * 0.5
                ccx = (cx0 + cx1) * 0.5
                if abs(ccy - lcy) <= max(lh * 1.8, 5.0) and cx0 >= lx1 - max(lh * 1.2, 5.0) and (cx0 - lx1) <= max_dx:
                    right_cands.append((cx0 - lx1, val))
                elif 0 < (lcy - ccy) <= max(lh * 3.5, 12.0) and abs(ccx - lcx) <= max(lh * 15.0, 60.0):
                    below_cands.append((lcy - ccy, val))

            if right_cands:
                right_cands.sort(key=lambda x: x[0])
                return right_cands[0][1]
            if below_cands:
                below_cands.sort(key=lambda x: x[0])
                return below_cands[0][1]
            return None

        texts_by_sheet: dict[str, list[DrawingEntity]] = {}
        blocks_by_sheet: dict[str, list[DrawingEntity]] = {}
        for ent in snapshot.entities:
            if not ent.sheet_id:
                continue
            if ent.text_info and ent.text_info.plain_text.strip():
                texts_by_sheet.setdefault(ent.sheet_id, []).append(ent)
            if ent.block_info and ent.block_info.attributes:
                blocks_by_sheet.setdefault(ent.sheet_id, []).append(ent)

        for sheet in snapshot.sheets:
            sheet_texts = texts_by_sheet.get(sheet.sheet_id, [])
            sheet_blocks = blocks_by_sheet.get(sheet.sheet_id, [])
            if not sheet_texts and not sheet_blocks:
                continue

            min_x, min_y, max_x, max_y = sheet.bbox
            w = max(max_x - min_x, 1.0)
            h = max(max_y - min_y, 1.0)

            # 优先搜索图框右侧/右下角图签区（x >= 50% 宽 或 y <= 35% 高）
            signoff_texts = [
                t for t in sheet_texts
                if ((t.bbox[0] + t.bbox[2]) * 0.5 >= min_x + 0.50 * w)
                or ((t.bbox[1] + t.bbox[3]) * 0.5 <= min_y + 0.35 * h)
            ]
            signoff_blocks = [
                b for b in sheet_blocks
                if ((b.bbox[0] + b.bbox[2]) * 0.5 >= min_x + 0.50 * w)
                or ((b.bbox[1] + b.bbox[3]) * 0.5 <= min_y + 0.35 * h)
                or any(k in (b.block_info.effective_name or b.block_info.block_name) for k in ("图名", "图号", "图签", "TITLE"))  # type: ignore[union-attr]
            ]
            search_pool = signoff_texts if signoff_texts else sheet_texts

            if not sheet.drawing_no:
                # 0. 先从右下角增强属性块提取（兼容标准标记与自定义标记如 IN-1-01 -> ML-02）
                for blk in signoff_blocks:
                    attrs = blk.block_info.attributes  # type: ignore[union-attr]
                    for ak, av in attrs.items():
                        val = av.strip()
                        if not val or val.isdigit() or PAPER_SIZE_RE.match(val):
                            continue
                        if ak.upper() in ("DRAWING_NO", "DWG_NO", "TUHAO", "图号", "SHEET_NO"):
                            sheet.drawing_no = val
                            break
                    if sheet.drawing_no:
                        break
                    for _, av in attrs.items():
                        val = av.strip()
                        if (
                            val
                            and not val.isdigit()
                            and not PAPER_SIZE_RE.match(val)
                            and not NON_DRAWING_NO_RE.match(val)
                            and any(c.isalpha() for c in val)
                            and any(c.isdigit() for c in val)
                            and all(ord(c) < 128 for c in val)
                            and DRAWING_NO_RE.match(val)
                        ):
                            sheet.drawing_no = val
                            break
                    if sheet.drawing_no:
                        break

            if not sheet.drawing_no:
                # 1. 优先按空间邻接配对："图号:" 单元格右侧或正下方格子的值（如 ML-02）
                for t in search_pool:
                    txt = t.text_info.plain_text.strip()  # type: ignore[union-attr]
                    compact = re.sub(r"\s+", "", txt)
                    if label_no_re.match(compact):
                        adj = _find_adjacent_value(t, search_pool, max_dx=max(w * 0.35, 160.0))
                        if adj and DRAWING_NO_RE.match(adj) and not adj.isdigit() and not PAPER_SIZE_RE.match(adj) and not NON_DRAWING_NO_RE.match(adj):
                            sheet.drawing_no = adj
                            break
                # 2. 同实体内带标签形式（"图号: ID-02"）或独立图号实体兜底
                if not sheet.drawing_no:
                    for t in search_pool:
                        txt = t.text_info.plain_text.strip()  # type: ignore[union-attr]
                        m_lbl = DRAWING_NO_LABELED_RE.search(txt)
                        if m_lbl and not m_lbl.group(1).strip().isdigit() and not PAPER_SIZE_RE.match(m_lbl.group(1).strip()) and not NON_DRAWING_NO_RE.match(m_lbl.group(1).strip()):
                            sheet.drawing_no = m_lbl.group(1).strip()
                            break
                        if DRAWING_NO_RE.match(txt) and not txt.isdigit() and not PAPER_SIZE_RE.match(txt) and not NON_DRAWING_NO_RE.match(txt):
                            sheet.drawing_no = txt
                            break

            if not sheet.drawing_title:
                # 0. 先从右下角增强属性块提取图名（兼容标准标记及类似 "家具平面..." 自定义标记）
                for blk in signoff_blocks:
                    attrs = blk.block_info.attributes  # type: ignore[union-attr]
                    bname = (blk.block_info.effective_name or blk.block_info.block_name) if blk.block_info else ""
                    for ak, av in attrs.items():
                        val = av.strip()
                        if len(val) >= 2 and ak.upper() in ("DRAWING_NAME", "DWG_TITLE", "TUMING", "图名", "图纸名称"):
                            sheet.drawing_title = val
                            break
                    if sheet.drawing_title:
                        break
                    for _, av in attrs.items():
                        val = av.strip()
                        if len(val) < 2 or DRAWING_NO_RE.match(val) or re.match(r"^\d{4}\s*年", val):
                            continue
                        if any(kw in val for kw in COMMON_SHEET_TITLES) or (
                            any(k in bname for k in ("图名", "图号", "图签"))
                            and not any(bad in val for bad in ("有限公司", "综合楼", "一期", "二期"))
                        ):
                            sheet.drawing_title = val
                            break
                    if sheet.drawing_title:
                        break

            if not sheet.drawing_title:
                # 1. 优先按空间邻接配对："图纸名称:" / "图名:" 单元格右侧或正下方格子的值（如 图纸目录一）
                for t in search_pool:
                    txt = t.text_info.plain_text.strip()  # type: ignore[union-attr]
                    compact = re.sub(r"\s+", "", txt)
                    if label_title_re.match(compact):
                        adj = _find_adjacent_value(t, search_pool, max_dx=max(w * 0.40, 220.0))
                        if adj and len(adj) >= 2:
                            sheet.drawing_title = adj
                            break
                # 2. 同实体内带标签形式（"图名: 一层平面图"）
                if not sheet.drawing_title:
                    for t in search_pool:
                        txt = t.text_info.plain_text.strip()  # type: ignore[union-attr]
                        m_title = DRAWING_TITLE_LABELED_RE.search(txt)
                        if m_title and len(m_title.group(1).strip()) >= 2:
                            sheet.drawing_title = m_title.group(1).strip()
                            break
                if not sheet.drawing_title:
                    for t in sheet_texts:
                        txt = t.text_info.plain_text.strip()  # type: ignore[union-attr]
                        if any(kw in txt for kw in COMMON_SHEET_TITLES) and len(txt) <= 28:
                            sheet.drawing_title = txt
                            break
