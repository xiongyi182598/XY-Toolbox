"""非本专业独立专篇（如抗震、结构、给排水、暖通、电气、人防、节能）识别与作用域过滤。"""

from __future__ import annotations

import re

from app.rules.base import RuleContext
from app.schemas import DrawingEntity

# 独立非室内精装专业的专篇标题关键词
NON_INTERIOR_SECTION_RE = re.compile(
    r"^(?:[\d一二三四五六七八九十]+[、.．\s]*)?"
    r"(?:建筑)?(?:机电)?(?:抗震|结构|给排水|给水排水|暖通|空调|防排烟|电气|强电|弱电|智能化|人防|建筑节能|绿色建筑|绿建|幕墙|钢结构)"
    r"(?:工程)?(?:设计)?(?:总)?(?:说明|专篇)\s*$"
)

INTERIOR_INCLUDE_RE = re.compile(r"(?:装修|精装|装饰|室内)")


def detect_non_interior_sections(
    ctx: RuleContext,
) -> tuple[set[str], list[tuple[str, DrawingEntity]]]:
    """
    当审查模式为 interior（室内精装）时，识别属于其他专业的独立专篇区域，
    返回 (需跳过逐条审查的实体 UID 集合, [(专篇名称, 标题锚点实体), ...])。
    """
    if ctx.profile is None or ctx.profile.discipline != "interior":
        return set(), []

    excluded_uids: set[str] = set()
    detected_sections: list[tuple[str, DrawingEntity]] = []

    # 1. 若有 SheetFrame 且图名明确为非本专业专篇，跳过整页
    excluded_sheet_ids: set[str] = set()
    for sf in ctx.snapshot.sheets:
        title = (sf.drawing_title or "").strip()
        if title and NON_INTERIOR_SECTION_RE.match(title) and not INTERIOR_INCLUDE_RE.search(title):
            excluded_sheet_ids.add(sf.sheet_id)

    if excluded_sheet_ids:
        seen_sheet: set[str] = set()
        for ent in ctx.snapshot.entities:
            if ent.sheet_id in excluded_sheet_ids:
                excluded_uids.add(ent.uid)
                if ent.sheet_id not in seen_sheet and ent.text_info is not None:
                    seen_sheet.add(ent.sheet_id)
                    sf_title = next(
                        (s.drawing_title or "非本专业专篇" for s in ctx.snapshot.sheets if s.sheet_id == ent.sheet_id),
                        "非本专业专篇",
                    )
                    detected_sections.append((sf_title, ent))

    # 2. 若未识别图框（或同页内拼贴了独立专篇大标题），按标题空间范围聚类跳过
    text_ents = [e for e in ctx.snapshot.entities if e.text_info is not None and e.text_info.plain_text.strip()]
    if not text_ents:
        return excluded_uids, detected_sections

    heights = sorted(e.text_info.height for e in text_ents if e.text_info and e.text_info.height > 0)
    median_h = heights[len(heights) // 2] if heights else 3.0

    # 找所有非本专业大标题（字高大于等于中位字高 1.25 倍，且内容匹配专篇标题）
    title_candidates: list[tuple[str, DrawingEntity]] = []
    for ent in text_ents:
        if ent.uid in excluded_uids:
            continue
        ti = ent.text_info
        assert ti is not None
        txt = ti.plain_text.strip()
        if len(txt) > 24:
            continue
        if NON_INTERIOR_SECTION_RE.match(txt) and not INTERIOR_INCLUDE_RE.search(txt):
            if ti.height >= median_h * 1.2 or "专篇" in txt or "设计说明" in txt:
                title_candidates.append((txt, ent))

    for title_txt, title_ent in title_candidates:
        tx0, ty0, tx1, ty1 = title_ent.bbox
        th = max(title_ent.text_info.height if title_ent.text_info else median_h, median_h)
        tcx = (tx0 + tx1) * 0.5

        # 收集该标题下方专篇区内的文字：
        # 水平范围以标题中心左右各扩 45 * th（若存在图框矩形文本簇，能完整覆盖专篇说明与大样标注），
        # 垂直范围在标题下方 220 * th 内（直到遇到另一个非本专篇大标题为止）
        zone_left = tcx - max(th * 55.0, (tx1 - tx0) * 3.0)
        zone_right = tcx + max(th * 55.0, (tx1 - tx0) * 3.0)
        zone_bottom = ty1 - th * 220.0
        zone_top = ty1 + th * 2.0

        # 若下方存在其他大标题，则截断在下一个大标题之上
        for other_ent in text_ents:
            if other_ent.uid == title_ent.uid or other_ent.layout_name != title_ent.layout_name:
                continue
            oti = other_ent.text_info
            if oti is None:
                continue
            if oti.height >= th * 0.9 and len(oti.plain_text.strip()) <= 24 and ("说明" in oti.plain_text or "专篇" in oti.plain_text):
                ocx = (other_ent.bbox[0] + other_ent.bbox[2]) * 0.5
                ocy = (other_ent.bbox[1] + other_ent.bbox[3]) * 0.5
                if zone_left <= ocx <= zone_right and zone_bottom < ocy < ty0:
                    zone_bottom = max(zone_bottom, other_ent.bbox[3] + th)

        matched_count = 0
        for ent in text_ents:
            if ent.layout_name != title_ent.layout_name:
                continue
            ecx = (ent.bbox[0] + ent.bbox[2]) * 0.5
            ecy = (ent.bbox[1] + ent.bbox[3]) * 0.5
            if zone_left <= ecx <= zone_right and zone_bottom <= ecy <= zone_top:
                excluded_uids.add(ent.uid)
                matched_count += 1

        if matched_count >= 2:
            detected_sections.append((title_txt, title_ent))

    return excluded_uids, detected_sections
