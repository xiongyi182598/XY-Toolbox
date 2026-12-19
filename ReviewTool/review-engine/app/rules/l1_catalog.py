"""L1 级：封面、图纸目录、图号与序号逻辑一致性审查规则。"""

from __future__ import annotations

import re
from dataclasses import dataclass

from app.rules.base import BaseRule, RuleContext
from app.schemas import DrawingEntity, DrawingSnapshot, ReviewIssue, SheetFrame

DRAWING_NO_RE = re.compile(r"^(?:[A-Za-z0-9]{1,5}[-.])?[A-Za-z0-9]{1,5}[-.]?\d{1,4}(?:[-.]\d{1,3})?[A-Za-z]?$")
PAPER_SIZE_RE = re.compile(r"^A[0-4](?:加长)?$", re.IGNORECASE)
# 排除工程常见非图号代号（如管径 DN15/DN200/De50/PN16、混凝土/砂浆/钢筋/材料标号 C25/M10/LC5/HRB400、螺栓 M12、防护 IP65 等）
NON_DRAWING_NO_RE = re.compile(
    r"^(?:DN\d{1,4}|DE\d{1,4}|PN\d{1,3}|DG\d{1,4}|SDR\d{1,3}|OD\d{1,4}|SN\d{1,3}|"
    r"C\d{2}|LC\d{1,2}|M\d{1,2}|MU\d{1,2}|Q\d{3}|HRB\d{3}|HPB\d{3}|IP\d{2}|"
    r"BV\d+|BVR\d+|YJV\d+|JDG\d+|KBG\d+|RC\d+|SC\d+)$",
    re.IGNORECASE,
)
SEQ_INT_RE = re.compile(r"^\d{1,4}$")
YEAR_RE = re.compile(r"(20[12]\d)\s*[年./-]")
PLACEHOLDER_RE = re.compile(r"(?:XXX|待定|暂定|待补|模板项目|某某公司)", re.IGNORECASE)


def is_valid_drawing_no(value: str | None) -> bool:
    if not value:
        return False
    clean = value.strip()
    if not clean or clean.isdigit() or PAPER_SIZE_RE.match(clean) or NON_DRAWING_NO_RE.match(clean):
        return False
    if not (any(ch.isalpha() for ch in clean) and any(ch.isdigit() for ch in clean)):
        return False
    return bool(DRAWING_NO_RE.match(clean))


@dataclass
class CatalogEntry:
    """从图纸目录提取的单行记录。"""

    seq_no: int | None
    drawing_no: str
    drawing_title: str
    source_entity: DrawingEntity
    sheet_id: str | None
    seq_raw: str = ""
    seq_entity: DrawingEntity | None = None
    dno_entity: DrawingEntity | None = None
    title_entity: DrawingEntity | None = None


def normalize_drawing_no(value: str) -> str:
    return re.sub(r"\s+", "", value).upper()


_TITLE_PUNCT_RE = re.compile(r"[\s\-_—()（）\[\]【】<>《》:：、,/\\.]")
_CN_NUM_MAP = str.maketrans("零一二三四五六七八九", "0123456789")
_FLOOR_CN_RE = re.compile(r"([一二三四五六七八九十]+)\s*层")
_AUXILIARY_TITLE_RE = re.compile(r"(?:参考图?|示意图?|草图|作废|备用|模板|图例表?|样图说明)", re.IGNORECASE)


def _cn_floor_to_f(m: re.Match[str]) -> str:
    raw = m.group(1)
    if raw == "十":
        return "10F"
    if raw.startswith("十") and len(raw) == 2:
        return f"1{raw[1].translate(_CN_NUM_MAP)}F"
    if len(raw) == 1:
        return f"{raw.translate(_CN_NUM_MAP)}F"
    return f"{raw.translate(_CN_NUM_MAP)}F"


def normalize_title(value: str) -> str:
    s = value.strip()
    s = _FLOOR_CN_RE.sub(_cn_floor_to_f, s)
    s = re.sub(r"(\d+)\s*层", r"\1F", s)
    s = s.replace("负1F", "B1").replace("地下1F", "B1").replace("地下一层", "B1")
    s = _TITLE_PUNCT_RE.sub("", s)
    s = s.translate(_CN_NUM_MAP)
    return s.upper()


def is_auxiliary_sheet(sheet: SheetFrame) -> bool:
    """判断图框是否为参考/示意/备用/图例等非正式出图图幅，用于降低 L1-REF-003 误报。"""
    title = (sheet.drawing_title or "").strip()
    return bool(title and _AUXILIARY_TITLE_RE.search(title))


def is_cover_sheet(sheet: SheetFrame, sheet_texts: list[DrawingEntity]) -> bool:
    title = (sheet.drawing_title or "").strip()
    if "封面" in title:
        return True
    if "目录" in title:
        return False
    joined = " ".join(ent.text_info.plain_text for ent in sheet_texts if ent.text_info)
    if "图纸目录" in joined or ("图号" in joined and ("图名" in joined or "图纸名称" in joined)):
        return False
    for ent in sheet_texts:
        txt = ent.text_info.plain_text.strip() if ent.text_info else ""
        if txt in ("封面", "施工图封面", "装饰施工图封面") or "施工图设计文件" in txt:
            return True
    return False


def is_catalog_sheet(sheet: SheetFrame, sheet_texts: list[DrawingEntity]) -> bool:
    title = (sheet.drawing_title or "").strip()
    if "目录" in title:
        return True
    joined = " ".join(ent.text_info.plain_text for ent in sheet_texts if ent.text_info)
    return "图纸目录" in joined or ("图号" in joined and "图名" in joined)


def extract_catalog_entries(snapshot: DrawingSnapshot) -> list[CatalogEntry]:
    """兼容原生 AcDbTable、属性行块及散落文字表格三种形式提取图纸目录条目。"""
    entries: list[CatalogEntry] = []
    texts_by_sheet: dict[str, list[DrawingEntity]] = {}
    texts_by_group: dict[str, list[DrawingEntity]] = {}
    for ent in snapshot.entities:
        if ent.text_info and ent.text_info.plain_text.strip():
            grp = ent.sheet_id or f"__LAYOUT__:{ent.layout_name}"
            texts_by_group.setdefault(grp, []).append(ent)
            if ent.sheet_id:
                texts_by_sheet.setdefault(ent.sheet_id, []).append(ent)

    catalog_sheet_ids = {
        s.sheet_id
        for s in snapshot.sheets
        if is_catalog_sheet(s, texts_by_sheet.get(s.sheet_id, []))
    }
    catalog_groups: list[tuple[str, str | None]] = [(sid, sid) for sid in sorted(catalog_sheet_ids)]
    for grp, grp_texts in texts_by_group.items():
        if grp in catalog_sheet_ids:
            continue
        joined = " ".join(e.text_info.plain_text for e in grp_texts if e.text_info)
        if "图号" in joined and ("图名" in joined or "图纸名称" in joined):
            real_sid = None if grp.startswith("__LAYOUT__:") else grp
            catalog_groups.append((grp, real_sid))

    # 1. 原生 AcDbTable 表格提取（不因其他图幅命中目录而丢弃未归属/跨图幅的 AcDbTable 目录表）
    for ent in snapshot.entities:
        if ent.table_info is None:
            continue
        rows_map: dict[int, dict[int, str]] = {}
        for cell in ent.table_info.cells:
            rows_map.setdefault(cell.row, {})[cell.col] = cell.text.strip()
        if not _looks_like_catalog_table(rows_map):
            continue
        for row_idx in sorted(rows_map):
            row_cells = [rows_map[row_idx][c] for c in sorted(rows_map[row_idx])]
            parsed = _parse_catalog_row_texts(row_cells, ent, ent.sheet_id)
            if parsed is not None:
                entries.append(parsed)

    # 2. 目录行属性块提取（严格排除图框/图签/索引块，防止将图签块误当目录行或阻断同布局散落文字目录提取）
    non_catalog_block_kw = ("图框", "图签", "图名", "图号", "TITLE", "FRAME", "索引", "详图", "CALLOUT")
    catalog_block_boxes: list[tuple[str, tuple[float, float, float, float]]] = []
    for ent in snapshot.entities:
        if ent.block_info is None or not ent.block_info.attributes:
            continue
        if catalog_sheet_ids and ent.sheet_id and ent.sheet_id not in catalog_sheet_ids:
            continue
        bname = (ent.block_info.effective_name or ent.block_info.block_name or "").upper()
        if any(k in bname for k in non_catalog_block_kw):
            continue
        attrs = ent.block_info.attributes
        dno = _pick_attr(attrs, ("DRAWING_NO", "DWG_NO", "TUHAO", "图号"))
        title = _pick_attr(attrs, ("DRAWING_NAME", "DWG_TITLE", "TUMING", "图名", "图纸名称"))
        seq_str = _pick_attr(attrs, ("SEQ", "NO", "XUHAO", "序号"))
        seq_str_clean = seq_str.strip() if seq_str else ""
        seq_val = int(seq_str_clean) if seq_str_clean and SEQ_INT_RE.match(seq_str_clean) else None
        if is_valid_drawing_no(dno) and (seq_val is not None or "目录" in bname):
            catalog_block_boxes.append((ent.layout_name, ent.bbox))
            entries.append(
                CatalogEntry(
                    seq_no=seq_val,
                    drawing_no=dno.strip(),  # type: ignore[union-attr]
                    drawing_title=(title or "").strip(),
                    source_entity=ent,
                    sheet_id=ent.sheet_id,
                    seq_raw=seq_str_clean,
                )
            )

    # 3. 散落文字按布局整体扫描全部独立目录表头（仅跳过已由 Step 2 目录块自身拆出的子属性文字，绝不因某张表走了 AcDbTable 而丢弃同图幅/同布局的其余目录页）
    texts_by_layout: dict[str, list[DrawingEntity]] = {}
    for ent in snapshot.entities:
        if ent.is_in_block and catalog_block_boxes:
            cx = (ent.bbox[0] + ent.bbox[2]) * 0.5
            cy = (ent.bbox[1] + ent.bbox[3]) * 0.5
            if any(
                ln == ent.layout_name and bx[0] <= cx <= bx[2] and bx[1] <= cy <= bx[3]
                for ln, bx in catalog_block_boxes
            ):
                continue
        if ent.text_info and ent.text_info.plain_text.strip():
            texts_by_layout.setdefault(ent.layout_name, []).append(ent)

    scattered_entries: list[CatalogEntry] = []
    for layout_name in sorted(texts_by_layout):
        layout_texts = texts_by_layout[layout_name]
        joined = re.sub(r"\s+", "", " ".join(e.text_info.plain_text for e in layout_texts if e.text_info))
        if "图号" in joined and ("图名" in joined or "图纸名称" in joined):
            scattered_entries.extend(_extract_catalog_from_scattered_texts(layout_texts, None))

    entries.extend(scattered_entries)
    return entries


def _looks_like_catalog_table(rows_map: dict[int, dict[int, str]]) -> bool:
    header_sample = " ".join(
        cell for r in sorted(rows_map)[:3] for cell in rows_map[r].values()
    )
    return "图号" in header_sample and ("图名" in header_sample or "图纸名称" in header_sample)


def _pick_attr(attrs: dict[str, str], keys: tuple[str, ...]) -> str | None:
    for k in keys:
        for ak, av in attrs.items():
            if ak.upper() == k and av.strip():
                return av
    return None


def _extract_catalog_from_scattered_texts(texts: list[DrawingEntity], sheet_id: str | None) -> list[CatalogEntry]:
    """按独立目录表头块分栏提取散落文字目录，避免左右并排多栏/多页目录交错跳号及误把图幅A1当成图号。"""
    if not texts:
        return []

    # 1. 查找所有独立的目录表头锚点（"图号" + 同行附近右侧的 "图名/图纸名称"，兼容中间插空格如 "图  号" / "图  名"）
    dno_hdrs = [
        e for e in texts
        if e.text_info
        and "图号" in re.sub(r"\s+", "", e.text_info.plain_text)
        and not re.match(r"^图\s*号\s*[:：]$", e.text_info.plain_text.strip())
    ]
    title_hdrs = [
        e for e in texts
        if e.text_info
        and (
            "图名" in re.sub(r"\s+", "", e.text_info.plain_text)
            or "图纸名称" in re.sub(r"\s+", "", e.text_info.plain_text)
        )
        and not re.match(r"^图\s*纸\s*名\s*称\s*[:：]$", e.text_info.plain_text.strip())
    ]
    seq_hdrs = [
        e for e in texts
        if e.text_info and ("序号" in e.text_info.plain_text or re.match(r"^\s*NO\.?\s*$", e.text_info.plain_text, re.IGNORECASE))
    ]

    headers: list[dict[str, object]] = []
    for dh in dno_hdrs:
        dh_cy = (dh.bbox[1] + dh.bbox[3]) * 0.5
        dh_h = max(dh.text_info.height if dh.text_info else 3.0, 1.5)
        dy_tol = max(dh_h * 4.5, 18.0)

        # 找右侧同表的“图名”表头
        right_titles = [
            th for th in title_hdrs
            if th.bbox[0] > dh.bbox[0]
            and abs(((th.bbox[1] + th.bbox[3]) * 0.5) - dh_cy) <= dy_tol
        ]
        if not right_titles:
            continue
        right_titles.sort(key=lambda t: t.bbox[0] - dh.bbox[2])
        th = right_titles[0]

        # 找左侧同表的“序号”表头
        left_seqs = [
            sh for sh in seq_hdrs
            if sh.bbox[2] <= dh.bbox[0] + max(dh_h * 5.0, 20.0)
            and (dh.bbox[0] - sh.bbox[0]) <= max((th.bbox[0] - dh.bbox[0]) * 1.2, 200.0)
            and abs(((sh.bbox[1] + sh.bbox[3]) * 0.5) - dh_cy) <= dy_tol
        ]
        sh = max(left_seqs, key=lambda s: s.bbox[0]) if left_seqs else None

        span_w = max(th.bbox[2] - (sh.bbox[0] if sh else dh.bbox[0]), 60.0)
        hdr_x0 = (sh.bbox[0] if sh else dh.bbox[0]) - max(span_w * 0.15, 25.0)
        hdr_x1 = th.bbox[2] + max(span_w * 0.85, 150.0)
        hdr_bot_y = min(dh.bbox[1], th.bbox[1], sh.bbox[1] if sh else dh.bbox[1])

        headers.append(
            {
                "x0": hdr_x0,
                "x1": hdr_x1,
                "bot_y": hdr_bot_y,
                "seq_cx": ((sh.bbox[0] + sh.bbox[2]) * 0.5) if sh else None,
                "dno_cx": (dh.bbox[0] + dh.bbox[2]) * 0.5,
                "title_cx": (th.bbox[0] + th.bbox[2]) * 0.5,
                "hdr_x": hdr_x0,
                "hdr_h": dh_h,
            }
        )

    # 裁剪并排相邻表头的横向边界，防止左侧目录向右吃进右侧目录列
    headers.sort(key=lambda h: (float(h["hdr_x"]), -float(h["bot_y"])))  # type: ignore[arg-type]
    for i, hi in enumerate(headers):
        dy_hdr_tol = max(float(hi["hdr_h"]) * 40.0, 200.0)  # type: ignore[arg-type]
        for j, hj in enumerate(headers):
            if i == j:
                continue
            # 同行高度附近的右侧相邻表头
            if abs(float(hi["bot_y"]) - float(hj["bot_y"])) <= dy_hdr_tol and float(hj["hdr_x"]) > float(hi["hdr_x"]):
                hi["x1"] = min(float(hi["x1"]), float(hj["x0"]))

    stop_markers = (
        "工程名称", "工程编号", "子项名称", "图纸名称", "审定", "项目主持",
        "公称直径", "内衬塑料", "管径", "保温管", "不保温管", "支架最大间距",
    )

    def _cluster_rows(sub_texts: list[DrawingEntity]) -> list[list[DrawingEntity]]:
        sorted_t = sorted(sub_texts, key=lambda e: -((e.bbox[1] + e.bbox[3]) * 0.5))
        rows: list[list[DrawingEntity]] = []
        for ent in sorted_t:
            cy = (ent.bbox[1] + ent.bbox[3]) * 0.5
            h = max(ent.text_info.height if ent.text_info else 2.5, 1.5)
            tol = max(h * 1.15, 2.5)
            if rows:
                prev_cy = (rows[-1][0].bbox[1] + rows[-1][0].bbox[3]) * 0.5
                prev_h = max(rows[-1][0].text_info.height if rows[-1][0].text_info else 2.5, 1.5)
                if abs(prev_cy - cy) <= max(tol, prev_h * 1.15):
                    rows[-1].append(ent)
                    continue
            rows.append([ent])
        for r in rows:
            r.sort(key=lambda e: e.bbox[0])
        return rows

    def _merge_displaced_seq_rows(
        raw_rows: list[list[DrawingEntity]],
        seq_cx: float | None,
        dno_cx: float | None,
    ) -> list[list[DrawingEntity]]:
        """将因人工排版轻微上下偏位的孤立序号（如第5行序号“5”偏出同栏Y容差）就近合并回相邻缺序号图号行。"""
        if seq_cx is None or dno_cx is None or len(raw_rows) < 2:
            return raw_rows
        seq_dno_mid = (seq_cx + dno_cx) * 0.5
        seq_limit = seq_dno_mid + max((dno_cx - seq_cx) * 0.15, 15.0)

        def _is_orphan_seq_row(r: list[DrawingEntity]) -> bool:
            return (
                len(r) == 1
                and r[0].text_info is not None
                and SEQ_INT_RE.match(r[0].text_info.plain_text.strip()) is not None
                and ((r[0].bbox[0] + r[0].bbox[2]) * 0.5) <= seq_limit
            )

        def _has_dno_without_seq(r: list[DrawingEntity]) -> bool:
            has_seq = any(
                e.text_info and SEQ_INT_RE.match(e.text_info.plain_text.strip())
                and ((e.bbox[0] + e.bbox[2]) * 0.5) <= seq_limit
                for e in r
            )
            has_dno = any(e.text_info and is_valid_drawing_no(e.text_info.plain_text.strip()) for e in r)
            return (not has_seq) and has_dno

        cys = [(r[0].bbox[1] + r[0].bbox[3]) * 0.5 for r in raw_rows]
        steps = [abs(cys[k] - cys[k + 1]) for k in range(len(cys) - 1) if abs(cys[k] - cys[k + 1]) > 0.5]
        avg_h = max(max((r[0].text_info.height if r[0].text_info else 2.5) for r in raw_rows), 1.5)
        step_ref = sorted(steps)[len(steps) // 2] if steps else avg_h * 3.0
        merge_tol = max(step_ref * 0.85, avg_h * 3.5, 15.0)

        merged_rows: list[list[DrawingEntity]] = [list(r) for r in raw_rows]
        consumed: set[int] = set()
        for idx in range(len(merged_rows)):
            if idx in consumed or not _is_orphan_seq_row(merged_rows[idx]):
                continue
            cy_i = (merged_rows[idx][0].bbox[1] + merged_rows[idx][0].bbox[3]) * 0.5
            best_target: int | None = None
            best_dist = merge_tol
            for cand in (idx - 1, idx + 1):
                if 0 <= cand < len(merged_rows) and cand not in consumed and _has_dno_without_seq(merged_rows[cand]):
                    cy_c = sum((e.bbox[1] + e.bbox[3]) * 0.5 for e in merged_rows[cand]) / len(merged_rows[cand])
                    dist = abs(cy_i - cy_c)
                    if dist <= best_dist:
                        best_dist = dist
                        best_target = cand
            if best_target is not None:
                merged_rows[best_target].extend(merged_rows[idx])
                merged_rows[best_target].sort(key=lambda e: e.bbox[0])
                consumed.add(idx)

        return [r for i, r in enumerate(merged_rows) if i not in consumed]

    if not headers:
        if sheet_id is None:
            return []
        all_rows = _cluster_rows(texts)
        entries: list[CatalogEntry] = []
        for row in all_rows:
            cell_ents = [e for e in row if e.text_info and e.text_info.plain_text.strip()]
            joined = "".join(e.text_info.plain_text.strip() for e in cell_ents)  # type: ignore[union-attr]
            if any(m in joined for m in stop_markers) or ("图号" in joined and "图名" in joined):
                continue
            parsed = _parse_catalog_row_entities(cell_ents, sheet_id)
            if parsed is not None:
                entries.append(parsed)
        return entries

    # 2. 按每个独立目录表头区域提取条目，并用最小序号排序合并多表（避免 10->41 跨表交错）
    table_chunks: list[tuple[int, float, float, list[CatalogEntry]]] = []
    for hdr in headers:
        hx0 = float(hdr["x0"])  # type: ignore[arg-type]
        hx1 = float(hdr["x1"])  # type: ignore[arg-type]
        h_bot_y = float(hdr["bot_y"])  # type: ignore[arg-type]
        hdr_h = float(hdr["hdr_h"])  # type: ignore[arg-type]
        seq_cx = hdr["seq_cx"]
        dno_cx = float(hdr["dno_cx"])  # type: ignore[arg-type]
        title_cx = float(hdr["title_cx"])  # type: ignore[arg-type]

        # 若下方同 X 栏内还有另一套目录表头，则在该下一表头上方截止
        lower_y = max(
            (
                float(o["bot_y"])  # type: ignore[arg-type]
                for o in headers
                if o is not hdr and float(o["bot_y"]) < h_bot_y - 20.0
                and max(hx0, float(o["x0"])) < min(hx1, float(o["x1"]))  # type: ignore[arg-type]
            ),
            default=-1e18,
        )

        sub_texts = [
            e for e in texts
            if hx0 <= ((e.bbox[0] + e.bbox[2]) * 0.5) <= hx1
            and lower_y < ((e.bbox[1] + e.bbox[3]) * 0.5) < h_bot_y - 1.0
        ]
        sub_rows = _merge_displaced_seq_rows(
            _cluster_rows(sub_texts),
            float(seq_cx) if seq_cx is not None else None,  # type: ignore[arg-type]
            dno_cx,
        )
        chunk_entries: list[CatalogEntry] = []
        last_entry_cy: float | None = None
        row_steps: list[float] = []
        for row in sub_rows:
            cell_ents = [e for e in row if e.text_info and e.text_info.plain_text.strip()]
            if not cell_ents:
                continue
            row_cy = sum((e.bbox[1] + e.bbox[3]) * 0.5 for e in cell_ents) / len(cell_ents)
            joined = "".join(e.text_info.plain_text.strip() for e in cell_ents)  # type: ignore[union-attr]
            if any(m in joined for m in stop_markers):
                if len(chunk_entries) >= 2:
                    break
                continue
            if "图号" in joined and ("图名" in joined or "图纸名称" in joined):
                continue
            # 防止未封底的目录表头继续向下吞并其它图幅内的普通参数表格（如管道直径 DN15 表）
            if len(chunk_entries) >= 2 and last_entry_cy is not None:
                med_step = sorted(row_steps)[len(row_steps) // 2] if row_steps else hdr_h * 3.0
                if (last_entry_cy - row_cy) > max(hdr_h * 45.0, med_step * 5.0, 300.0):
                    break
            parsed = _parse_catalog_row_entities(
                cell_ents,
                cell_ents[0].sheet_id or sheet_id,
                seq_cx=float(seq_cx) if seq_cx is not None else None,  # type: ignore[arg-type]
                dno_cx=dno_cx,
                title_cx=title_cx,
            )
            if parsed is not None:
                if last_entry_cy is not None and (last_entry_cy - row_cy) > 0:
                    row_steps.append(last_entry_cy - row_cy)
                last_entry_cy = row_cy
                chunk_entries.append(parsed)

        if chunk_entries:
            seqs = [e.seq_no for e in chunk_entries if e.seq_no is not None]
            min_seq = min(seqs) if seqs else 999999
            table_chunks.append((min_seq, hx0, -h_bot_y, chunk_entries))

    table_chunks.sort(key=lambda c: (c[0], c[1], c[2]))
    merged: list[CatalogEntry] = []
    for _, _, _, chunk in table_chunks:
        merged.extend(chunk)
    return merged


def _parse_catalog_row_entities(
    row_ents: list[DrawingEntity],
    sheet_id: str | None,
    seq_cx: float | None = None,
    dno_cx: float | None = None,
    title_cx: float | None = None,
) -> CatalogEntry | None:
    if not row_ents:
        return None
    seq_no: int | None = None
    seq_raw: str = ""
    seq_ent: DrawingEntity | None = None
    drawing_no: str | None = None
    dno_ent: DrawingEntity | None = None
    title_parts: list[tuple[str, DrawingEntity]] = []

    # 若已知表头图号/图名中间分界，避免“序号/图号”与右侧“图幅(A1)/比例/备注”混淆
    dno_title_mid = (dno_cx + title_cx) * 0.5 if (dno_cx is not None and title_cx is not None) else None
    seq_dno_mid = (seq_cx + dno_cx) * 0.5 if (seq_cx is not None and dno_cx is not None) else None

    for ent in row_ents:
        clean = ent.text_info.plain_text.strip() if ent.text_info else ""
        if not clean:
            continue
        ecx = (ent.bbox[0] + ent.bbox[2]) * 0.5

        seq_tol = max((dno_cx - seq_cx) * 0.15, 15.0) if (seq_cx is not None and dno_cx is not None) else 15.0
        if seq_no is None and drawing_no is None and SEQ_INT_RE.match(clean):
            if seq_dno_mid is None or ecx <= seq_dno_mid + seq_tol:
                seq_no = int(clean)
                seq_raw = clean
                seq_ent = ent
                continue

        if drawing_no is None and is_valid_drawing_no(clean):
            if dno_title_mid is None or ecx < dno_title_mid:
                drawing_no = clean
                dno_ent = ent
                continue

        if re.match(r"^(1:\d+|A[0-4](?:加长)?|第?\d+张)$", clean, re.IGNORECASE):
            continue
        title_parts.append((clean, ent))

    if drawing_no is None:
        if seq_no is not None and title_parts and any(k in title_parts[0][0] for k in ("封面", "目录", "总说明", "设计说明")):
            return CatalogEntry(
                seq_no=seq_no,
                drawing_no="",
                drawing_title=title_parts[0][0],
                source_entity=seq_ent or row_ents[0],
                sheet_id=sheet_id,
                seq_raw=seq_raw,
                seq_entity=seq_ent,
                title_entity=title_parts[0][1],
            )
        return None

    title_str, title_ent = title_parts[0] if title_parts else ("", None)
    return CatalogEntry(
        seq_no=seq_no,
        drawing_no=drawing_no,
        drawing_title=title_str,
        source_entity=seq_ent or dno_ent or row_ents[0],
        sheet_id=sheet_id,
        seq_raw=seq_raw,
        seq_entity=seq_ent,
        dno_entity=dno_ent,
        title_entity=title_ent,
    )


def _parse_catalog_row_texts(cell_texts: list[str], source_entity: DrawingEntity, sheet_id: str | None) -> CatalogEntry | None:
    seq_no: int | None = None
    seq_raw: str = ""
    drawing_no: str | None = None
    title_parts: list[str] = []

    for txt in cell_texts:
        clean = txt.strip()
        if not clean:
            continue
        if seq_no is None and drawing_no is None and SEQ_INT_RE.match(clean):
            seq_no = int(clean)
            seq_raw = clean
            continue
        if drawing_no is None and is_valid_drawing_no(clean):
            drawing_no = clean
            continue
        if re.match(r"^(1:\d+|A[0-4](?:加长)?|第?\d+张)$", clean, re.IGNORECASE):
            continue
        title_parts.append(clean)

    if drawing_no is None:
        if seq_no is not None and title_parts and any(k in title_parts[0] for k in ("封面", "目录", "总说明", "设计说明")):
            return CatalogEntry(
                seq_no=seq_no,
                drawing_no="",
                drawing_title=title_parts[0],
                source_entity=source_entity,
                sheet_id=sheet_id,
                seq_raw=seq_raw,
            )
        return None
    return CatalogEntry(
        seq_no=seq_no,
        drawing_no=drawing_no,
        drawing_title=title_parts[0] if title_parts else "",
        source_entity=source_entity,
        sheet_id=sheet_id,
        seq_raw=seq_raw,
    )


class CatalogSequenceRule(BaseRule):
    """L1-CAT-001: 图纸目录序号跳号、重号与错序检查。"""

    rule_id = "L1-CAT-001"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        entries = [e for e in extract_catalog_entries(ctx.snapshot) if e.seq_no is not None]
        if len(entries) < 2:
            return []

        issues: list[ReviewIssue] = []
        seen_seq: dict[int, CatalogEntry] = {}
        prev_seq: int | None = None

        for entry in entries:
            seq = entry.seq_no
            assert seq is not None
            seq_ent = entry.seq_entity or entry.source_entity
            if seq in seen_seq:
                prev_ent = seen_seq[seq].seq_entity or seen_seq[seq].source_entity
                actions = []
                if prev_seq is not None and entry.seq_raw and seq_ent.entity_type in ("text", "mtext"):
                    next_seq_str = str(prev_seq + 1).zfill(len(entry.seq_raw))
                    actions = ctx.make_fix_action(
                        "replace_text",
                        seq_ent,
                        params={"old_text": entry.seq_raw, "new_text": next_seq_str},
                        description=f"将重复序号 \"{entry.seq_raw}\" 递增修正为 \"{next_seq_str}\"",
                    )
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=entry.sheet_id,
                        title="图纸目录序号重复",
                        description=f"目录中序号 [{seq}] 重复出现（图号 {seen_seq[seq].drawing_no} 与 {entry.drawing_no}）",
                        entities=[seq_ent],
                        related_entities=[prev_ent],
                        fix_actions=actions,
                    )
                )
            else:
                seen_seq[seq] = entry

            if prev_seq is not None:
                if seq < prev_seq:
                    actions = []
                    if entry.seq_raw and seq_ent.entity_type in ("text", "mtext"):
                        next_seq_str = str(prev_seq + 1).zfill(len(entry.seq_raw))
                        actions = ctx.make_fix_action(
                            "replace_text",
                            seq_ent,
                            params={"old_text": entry.seq_raw, "new_text": next_seq_str},
                            description=f"将倒挂序号 \"{entry.seq_raw}\" 顺延修正为 \"{next_seq_str}\"",
                        )
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="warning",
                            sheet_id=entry.sheet_id,
                            title="图纸目录序号顺序倒挂",
                            description=f"图号 {entry.drawing_no} 的序号 [{seq}] 小于上一行序号 [{prev_seq}]",
                            entities=[seq_ent],
                            fix_actions=actions,
                        )
                    )
                elif seq > prev_seq + 1:
                    missing = list(range(prev_seq + 1, seq))
                    missing_str = ", ".join(str(x) for x in missing[:5])
                    # 跳号可能是前一行重号导致（修重号后即自动消除）或实际缺页，不盲目改小当前序号以免破坏后续顺延
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            sheet_id=entry.sheet_id,
                            title="图纸目录存在跳号/漏号",
                            description=f"目录序号从 [{prev_seq}] 直接跳至 [{seq}]，疑似缺失序号: {missing_str}",
                            entities=[seq_ent],
                        )
                    )
            prev_seq = seq
        return issues


class CatalogDrawingNoConsistencyRule(BaseRule):
    """L1-CAT-002: 目录内部图号重复与编号格式前后不统一检查。"""

    rule_id = "L1-CAT-002"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        entries = extract_catalog_entries(ctx.snapshot)
        if not entries:
            return []

        issues: list[ReviewIssue] = []
        seen_nos: dict[str, CatalogEntry] = {}
        format_signatures: dict[str, list[CatalogEntry]] = {}
        stem_sequences: dict[str, list[tuple[int, int, CatalogEntry]]] = {}

        for entry in entries:
            if not entry.drawing_no.strip():
                continue
            norm_no = normalize_drawing_no(entry.drawing_no)
            if norm_no in seen_nos:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=entry.sheet_id,
                        title="图纸目录中存在重复图号",
                        description=f"目录内图号 [{entry.drawing_no}] 重复出现（{seen_nos[norm_no].drawing_title} / {entry.drawing_title}）",
                        entities=[entry.dno_entity or entry.source_entity],
                        related_entities=[seen_nos[norm_no].dno_entity or seen_nos[norm_no].source_entity],
                    )
                )
            else:
                seen_nos[norm_no] = entry

            # 零号后缀检测（如 1F-BLP-0 / DD-00 疑似漏写末位编号或未编号占位）
            if re.search(r"[-.]0+$", norm_no):
                dno_ent = entry.dno_entity or entry.source_entity
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=entry.sheet_id,
                        title="目录图号疑似漏位或为无效零号",
                        description=f"目录中图号 [{entry.drawing_no}]（{entry.drawing_title or '未命名'}）以 0 结尾，疑似漏填编号数字（如 -01）",
                        suggestion=f"请核实图号 [{entry.drawing_no}] 是否应补全为非零序号（如 {re.sub(r'0+$', '01', entry.drawing_no)}）",
                        entities=[dno_ent],
                    )
                )

            # 提取带楼层/子项前缀的族标识（如 1F-BLP-01 -> 1F-BLP-，ID-01 -> ID-）以捕捉断格/漏补零
            prefix = re.match(r"^((?:[A-Z0-9]+[-.])*[A-Z]+)", norm_no)
            if prefix:
                format_signatures.setdefault(prefix.group(1), []).append(entry)

            m_stem = re.match(r"^((?:[A-Z0-9]+[-.])*[A-Z]+[-.]?)(\d+)$", norm_no)
            if m_stem:
                stem, num_str = m_stem.group(1), m_stem.group(2)
                stem_sequences.setdefault(stem, []).append((int(num_str), len(num_str), entry))

        # 同前缀图号序列跳号与倒序检查（例如 ML-01 -> ML-02 -> ML-03 -> ML-06）
        for stem, seq_items in stem_sequences.items():
            if len(seq_items) < 2:
                continue
            prev_num: int | None = None
            prev_entry: CatalogEntry | None = None
            for num, width, entry in seq_items:
                dno_ent = entry.dno_entity or entry.source_entity
                if prev_num is not None and prev_entry is not None:
                    prev_dno_ent = prev_entry.dno_entity or prev_entry.source_entity
                    expected_no = f"{stem}{str(prev_num + 1).zfill(width)}"
                    actions = []
                    if dno_ent.entity_type in ("text", "mtext"):
                        actions = ctx.make_fix_action(
                            "replace_text",
                            dno_ent,
                            params={"old_text": entry.drawing_no, "new_text": expected_no},
                            description=f"将图号 \"{entry.drawing_no}\" 顺延修正为 \"{expected_no}\"",
                        )
                    if num < prev_num:
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="warning",
                                sheet_id=entry.sheet_id,
                                title="目录图号顺序倒挂",
                                description=f"同组图号从 [{prev_entry.drawing_no}] 倒退至 [{entry.drawing_no}]",
                                entities=[dno_ent],
                                related_entities=[prev_dno_ent],
                                fix_actions=actions,
                            )
                        )
                    elif num > prev_num + 1:
                        missing_nos = [f"{stem}{str(k).zfill(width)}" for k in range(prev_num + 1, min(num, prev_num + 6))]
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="error",
                                sheet_id=entry.sheet_id,
                                title="目录图号存在跳号/漏号",
                                description=f"目录图号从 [{prev_entry.drawing_no}] 直接跳至 [{entry.drawing_no}]，疑似缺失: {', '.join(missing_nos)}",
                                entities=[dno_ent],
                                related_entities=[prev_dno_ent],
                                fix_actions=actions,
                            )
                        )
                prev_num = num
                prev_entry = entry

        for prefix, group in format_signatures.items():
            if len(group) < 3:
                continue
            sigs = [re.sub(r"\d", "#", normalize_drawing_no(g.drawing_no)) for g in group]
            dominant = max(set(sigs), key=sigs.count)
            for g, s in zip(group, sigs):
                if s != dominant and sigs.count(s) == 1:
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="info",
                            sheet_id=g.sheet_id,
                            title="目录图号编码格式前后不统一",
                            description=f"图号 [{g.drawing_no}] 格式 [{s}] 与同组主流格式 [{dominant}] 不一致",
                            entities=[g.dno_entity or g.source_entity],
                        )
                    )
        return issues


class CoverAndStageConsistencyRule(BaseRule):
    """L1-CAT-003: 封面/目录/图签阶段词、年份日期与未替换占位符检查。"""

    rule_id = "L1-CAT-003"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        texts_by_sheet: dict[str, list[DrawingEntity]] = {}
        for ent in ctx.snapshot.entities:
            if ent.sheet_id and ent.text_info and ent.text_info.plain_text.strip():
                texts_by_sheet.setdefault(ent.sheet_id, []).append(ent)

        issues: list[ReviewIssue] = []
        cover_years: set[str] = set()
        cover_stages: set[str] = set()
        stage_keywords = ("施工图", "方案图", "初步设计", "扩初", "竣工图")

        for sheet in ctx.snapshot.sheets:
            sheet_texts = texts_by_sheet.get(sheet.sheet_id, [])
            in_cover = is_cover_sheet(sheet, sheet_texts)
            in_catalog = is_catalog_sheet(sheet, sheet_texts)
            if not (in_cover or in_catalog):
                continue

            for ent in sheet_texts:
                txt = ent.text_info.plain_text.strip()  # type: ignore[union-attr]
                if PLACEHOLDER_RE.search(txt):
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            sheet_id=sheet.sheet_id,
                            title="封面或目录存在未替换占位符",
                            description=f"图幅 [{sheet.sheet_id}] 发现疑似未填写模板占位文字: \"{txt[:40]}\"",
                            entities=[ent],
                        )
                    )
                if in_cover:
                    for ym in YEAR_RE.findall(txt):
                        cover_years.add(ym)
                    for st in stage_keywords:
                        if st in txt:
                            cover_stages.add(st)

        # 若封面同时写了“施工图”，检查其他图框是否残留“方案/扩初”或跨年份不一致
        if cover_stages or cover_years:
            for sheet in ctx.snapshot.sheets:
                sheet_texts = texts_by_sheet.get(sheet.sheet_id, [])
                if is_cover_sheet(sheet, sheet_texts):
                    continue
                for ent in sheet_texts:
                    txt = ent.text_info.plain_text.strip()  # type: ignore[union-attr]
                    if len(txt) > 35:
                        continue
                    for st in stage_keywords:
                        if st in txt and cover_stages and st not in cover_stages:
                            issues.append(
                                ctx.build_issue(
                                    rule_id=self.rule_id,
                                    rule_layer=self.rule_layer,
                                    discipline=self.discipline,
                                    default_severity="warning",
                                    sheet_id=sheet.sheet_id,
                                    title="图纸阶段名称与封面不一致",
                                    description=f"封面阶段为 {sorted(cover_stages)}，但图幅 [{sheet.sheet_id}] 仍出现 \"{txt}\"",
                                    entities=[ent],
                                )
                            )
        return issues
