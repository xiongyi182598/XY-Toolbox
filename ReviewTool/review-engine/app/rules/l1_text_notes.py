"""L1 级：设计说明/施工说明基础文字错漏、条款连续性与作废国标审查。"""

from __future__ import annotations

import math
import re
from typing import Any

from app.core.llm_proofreader import (
    SectionAuditFinding,
    audit_sections,
    is_candidate_semantic_line,
    load_llm_config,
    proofread_lines,
)
from app.rules.base import BaseRule, RuleContext
from app.rules.scope_filter import detect_non_interior_sections
from app.schemas import DrawingEntity, ReviewIssue, SheetFrame, SourceAnchor

# 匹配单级条款编号：1、xxx / 1. xxx / 独立序号 "3、"（严格排除 6.0.4 / 4.10.11 / 3.0.4mm 等小数写法，后者交由上下文桥接判断）
CLAUSE_DOT_RE = re.compile(r"^\s*([1-9]\d{0,2})\s*(?:[、]\s*\S?|[.．](?!\d)\s*\S?)")
# 匹配点号后紧跟数字的条目（如 1.10厚 / 3.0.4mm / 6.0.4），仅在上下文连续成序列时才晋升为条款编号
AMBIGUOUS_DOT_RE = re.compile(r"^\s*([1-9]\d{0,2})\.(\d+)\S*")
# 匹配二级条款编号：7.1 xxx / 7.2、xxx（要求后面有空白或非数字分隔符，且严格排除 1.3厚/4.2.0mm 等厚度或计量写法）
SUB_CLAUSE_RE = re.compile(
    r"^\s*([1-9]\d{0,2})\.([1-9]\d{0,2})(?:\s+|[、.．](?!\d)\s*)(?!厚|mm|cm|dm|m\b|米|厘米|毫米|倍|%|℃|kg|KG)\S"
)
# 匹配三级及以上多级小节编号（如 "5.1.3 1. 给水水源..." / "1.5.1 《规范》" / "1.5.1《规范》"），绝不拆作单级 "1."/"5."
MULTI_LEVEL_SUB_RE = re.compile(
    r"^\s*([1-9]\d{0,2})\.([1-9]\d{0,2})\.(\d+)(?:\.\d+)*(?!\s*(?:厚|mm|cm|dm|m\b|米|厘米|毫米|倍|%|℃|kg|KG))(?:\s+|[、.．](?!\d)|(?=[^\d.a-zA-Z])|$)"
)
# 排除纯数值/表格间距/带纯英文单位的数值单元格（如 7.00 / 5.00 / 4.500 / 10.500 / 1.50m / 6.0.4）
PURE_DECIMAL_OR_MEASURE_RE = re.compile(r"^\s*\d+(?:\.\d+)+\s*(?:[a-zA-Z/%℃㎜]+)?\s*$")
CLAUSE_PAREN_RE = re.compile(r"^\s*[（(]([1-9]\d{0,2})[)）]\s*\S")
SECTION_HEADER_RE = re.compile(r"^\s*[一二三四五六七八九十]+[、.．]")
# 排除形如 1) 或 a) 的单右括号列表前缀
LIST_RIGHT_PAREN_PREFIX_RE = re.compile(r"^\s*[0-9A-Za-z]{1,2}\)")

# 施工图高频工程错别字与笔误字典：(错误词, 正确词)
ENGINEERING_TYPOS: list[tuple[str, str]] = [
    ("轻刚", "轻钢"),
    ("石高板", "石膏板"),
    ("阻然", "阻燃"),
    ("放火涂料", "防火涂料"),
    ("放火门", "防火门"),
    ("放火卷帘", "防火卷帘"),
    ("放火封堵", "防火封堵"),
    ("防永", "防水"),
    ("踢角线", "踢脚线"),
    ("掉筋", "吊筋"),
    ("膨账", "膨胀"),
    ("乳交漆", "乳胶漆"),
    ("门坎石", "门槛石"),
    ("找平城", "找平层"),
    ("防朝", "防潮"),
    ("防朝板", "防潮板"),
    ("石膏版", "石膏板"),
    ("阻燃夹版", "阻燃夹板"),
    ("不锈刚", "不锈钢"),
    ("镀辛", "镀锌"),
    ("混泥土", "混凝土"),
    ("乳胶期", "乳胶漆"),
    ("找坡城", "找坡层"),
    ("保护城", "保护层"),
    ("结合城", "结合层"),
    ("防水城", "防水层"),
    ("保温城", "保温层"),
    ("冷裤", "冷库"),
    ("消火拴", "消火栓"),
    ("膨胀螺拴", "膨胀螺栓"),
    ("化学锚拴", "化学锚栓"),
    ("穿墙螺拴", "穿墙螺栓"),
    ("配电向", "配电箱"),
    ("掉顶", "吊顶"),
    ("预留孔动", "预留孔洞"),
    ("喷林头", "喷淋头"),
    ("风官", "风管"),
    ("套官", "套管"),
    ("美逢", "美缝"),
    ("踢脚现", "踢脚线"),
    ("收口跳", "收口条"),
    ("粘接剂", "粘结剂"),
    ("既可", "即可"),
    ("千硬性", "干硬性"),
    ("千挂", "干挂"),
    ("千混砂浆", "干混砂浆"),
    ("千粉砂浆", "干粉砂浆"),
    ("千燥", "干燥"),
    ("千湿分离", "干湿分离"),
    ("千铺", "干铺"),
    ("水泥沙浆", "水泥砂浆"),
    ("混和砂浆", "混合砂浆"),
    ("聚合物沙浆", "聚合物砂浆"),
    ("抗裂沙浆", "抗裂砂浆"),
    ("界面记", "界面剂"),
    ("聚氨脂", "聚氨酯"),
    ("自流坪", "自流平"),
    ("找平成", "找平层"),
    ("结合成", "结合层"),
    ("保护成", "保护层"),
    ("素水泥酱", "素水泥浆"),
    ("擦逢", "擦缝"),
    ("勾逢", "勾缝"),
    ("填逢", "填缝"),
    ("密逢", "密缝"),
    ("钢丝往", "钢丝网"),
    ("玻纤往", "玻纤网"),
    ("彭胀", "膨胀"),
    ("膨涨", "膨胀"),
    ("抗列", "抗裂"),
    ("耐水尼子", "耐水腻子"),
    ("木纹专", "木纹砖"),
    ("抛光专", "抛光砖"),
    ("仿古专", "仿古砖"),
    ("硅酸盖板", "硅酸钙板"),
    ("玻美板", "玻镁板"),
    ("轻钢龙古", "轻钢龙骨"),
    ("防火涂科", "防火涂料"),
    ("乳胶涂科", "乳胶涂料"),
    ("防滑跳", "防滑条"),
    ("收边跳", "收边条"),
    ("压跳", "压条"),
    ("挡水跳", "挡水条"),
    ("档水条", "挡水条"),
    ("档水台", "挡水台"),
    ("门套现", "门套线"),
    ("阳角现", "阳角线"),
    ("阴角现", "阴角线"),
    ("地露", "地漏"),
    ("二次排永", "二次排水"),
    ("同层排永", "同层排水"),
]

# 重复标点与未替换草稿占位词
REPEAT_PUNCT_RE = re.compile(r"(。。|，，|；；|、、)")
DRAFT_WORD_RE = re.compile(r"(?:XXX|待定|暂定|详见后补|\?\?\?)", re.IGNORECASE)

# 国内建筑/室内作废或已由全文强制通用规范替代的常见旧国标清单：(正则, 完整替换建议, 说明, 一键替换目标编号)
OBSOLETE_STANDARDS: list[tuple[re.Pattern[str], str, str, str]] = [
    (
        re.compile(r"GB\s*50222[-－](?:95|1995|2001)(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑内部装修设计防火规范》GB 50222-2017 及《建筑防火通用规范》GB 55037-2022（装修防火章节）",
        "GB 50222 旧版（95/2001）已作废；现行应改引《建筑内部装修设计防火规范》GB 50222-2017（如顶棚/墙面/地面材料燃烧性能分级规定）及全文强制规范 GB 55037-2022",
        "GB 50222-2017",
    ),
    (
        re.compile(r"GB\s*50325[-－](?:2001|2006|2010|2014)(?![0-9A-Za-z])", re.IGNORECASE),
        "《民用建筑工程室内环境污染控制标准》GB 50325-2020（含2023局部修订）",
        "GB 50325 旧版已废止；现行应改引《民用建筑工程室内环境污染控制标准》GB 50325-2020（涵盖Ⅰ/Ⅱ类民用建筑污染物限量及材料检测验收规定）",
        "GB 50325-2020",
    ),
    (
        re.compile(r"GB\s*50352[-－]2005(?![0-9A-Za-z])", re.IGNORECASE),
        "《民用建筑设计统一标准》GB 50352-2019 及《民用建筑通用规范》GB 55031-2022",
        "《民用建筑设计通则》GB 50352-2005 已废止；原强制性通用要求已转由《民用建筑通用规范》GB 55031-2022 替代，配套标准请更新为 GB 50352-2019",
        "GB 50352-2019",
    ),
    (
        re.compile(r"GB\s*50210[-－]2001(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑装饰装修工程质量验收标准》GB 50210-2018",
        "GB 50210-2001 已废止；现行施工与质量验收应改引《建筑装饰装修工程质量验收标准》GB 50210-2018 对应分项工程章节",
        "GB 50210-2018",
    ),
    (
        re.compile(r"GB\s*50300[-－]2001(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑工程施工质量验收统一标准》GB 50300-2013",
        "GB 50300-2001 已废止；现行请改引《建筑工程施工质量验收统一标准》GB 50300-2013",
        "GB 50300-2013",
    ),
    (
        re.compile(r"GB\s*50763[-－]2012(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑与市政工程无障碍通用规范》GB 55019-2021",
        "无障碍通用强条已由全文强制工程建设规范《建筑与市政工程无障碍通用规范》GB 55019-2021 统一替代，设计说明须补列正确来源",
        "GB 55019-2021",
    ),
    (
        re.compile(r"JGJ\s*16[-－]2008(?![0-9A-Za-z])", re.IGNORECASE),
        "《民用建筑电气设计标准》GB 51348-2019 及《建筑电气与智能化通用规范》GB 55024-2022",
        "JGJ 16-2008 已废止；现行应改引《民用建筑电气设计标准》GB 51348-2019 与全文强制规范《建筑电气与智能化通用规范》GB 55024-2022",
        "GB 51348-2019",
    ),
    (
        re.compile(r"GB\s*50096[-－]2011(?![0-9A-Za-z])", re.IGNORECASE),
        "《住宅项目规范》GB 55038-2025",
        "住宅项目通用强制指标已整合提升，应核对并改引《住宅项目规范》GB 55038-2025 对应条款",
        "GB 55038-2025",
    ),
    (
        re.compile(r"GB\s*50016[-－](?:2006|2014)(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑防火通用规范》GB 55037-2022 +《建筑设计防火规范》GB 50016-2014（2018年版）",
        "《建筑设计防火规范》GB 50016 原强制性条文已被全文强制规范《建筑防火通用规范》GB 55037-2022 替代，设计依据中须配套引用 GB 55037-2022",
        "GB 55037-2022 及 GB 50016-2014（2018年版）",
    ),
    (
        re.compile(r"GB\s*50045[-－]95(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑防火通用规范》GB 55037-2022 及《建筑设计防火规范》GB 50016-2014（2018年版）",
        "《高层民用建筑设计防火规范》GB 50045-95 已废止并整合进 GB 50016 与全文强制规范 GB 55037-2022",
        "GB 55037-2022 及 GB 50016-2014（2018年版）",
    ),
    (
        re.compile(r"GB\s*50034[-－](?:2004|2013)(?![0-9A-Za-z])", re.IGNORECASE),
        "《建筑照明设计标准》GB/T 50034-2024",
        "GB 50034 旧版已废止；现行应改引《建筑照明设计标准》GB/T 50034-2024",
        "GB/T 50034-2024",
    ),
    (
        re.compile(r"GB\s*50116[-－]98(?![0-9A-Za-z])", re.IGNORECASE),
        "《火灾自动报警系统设计规范》GB 50116-2013",
        "GB 50116-98 已废止；现行应改引《火灾自动报警系统设计规范》GB 50116-2013",
        "GB 50116-2013",
    ),
    (
        re.compile(r"GB\s*50189[-－]2005(?![0-9A-Za-z])", re.IGNORECASE),
        "《公共建筑节能设计标准》GB 50189-2015 及《建筑节能与可再生能源利用通用规范》GB 55015-2021",
        "GB 50189-2005 已废止；现行应改引 GB 50189-2015 及全文强制规范 GB 55015-2021",
        "GB 50189-2015",
    ),
]


def _is_notes_sheet(sheet: SheetFrame, texts: list[DrawingEntity]) -> bool:
    title = (sheet.drawing_title or "").strip()
    if any(k in title for k in ("说明", "总则", "做法")):
        return True
    joined = " ".join(t.text_info.plain_text for t in texts[:20] if t.text_info)
    return "设计说明" in joined or "施工说明" in joined


def _iter_text_lines(entity: DrawingEntity) -> list[str]:
    if entity.text_info is None:
        return []
    return [ln.strip() for ln in entity.text_info.plain_text.splitlines() if ln.strip()]


_FULLWIDTH_DIGITS = str.maketrans("０１２３４５６７８９", "0123456789")
_LEADING_NOISE_RE = re.compile(r"^(?:[\ufeff\u200b-\u200d\u00a0\u3000\s]|%%[uUoO])+")


def _normalize_clause_line(line: str) -> str:
    """清理行首不可见字符、DBText 下划线控制码并将全角数字转为半角，便于统一识别序号。"""
    cleaned = _LEADING_NOISE_RE.sub("", line).translate(_FULLWIDTH_DIGITS)
    return cleaned.strip()


def _line_sub_bbox(
    bbox: tuple[float, float, float, float],
    line_idx: int,
    total_lines: int,
) -> tuple[float, float, float, float]:
    """针对多行 MText，按行号切分紧致高亮包围盒，避免框住整张大表或整段大说明。"""
    if total_lines <= 1:
        return bbox
    min_x, min_y, max_x, max_y = bbox
    height = max_y - min_y
    if height <= 0:
        return bbox
    row_h = height / total_lines
    y_top = max_y - line_idx * row_h
    y_bot = max(min_y, y_top - row_h)
    return (min_x, y_bot, max_x, y_top)


def _extract_snippet(line: str, match_start: int, match_end: int, radius: int = 16) -> str:
    s = max(0, match_start - radius)
    e = min(len(line), match_end + radius)
    prefix = "..." if s > 0 else ""
    suffix = "..." if e < len(line) else ""
    return f"{prefix}{line[s:e]}{suffix}"


class NotesClauseSequenceRule(BaseRule):
    """L1-TXT-001: 设计说明条款序号跳号、重号与错序检查。"""

    rule_id = "L1-TXT-001"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        texts_by_sheet: dict[str, list[DrawingEntity]] = {}
        for ent in ctx.snapshot.entities:
            if ent.text_info and ent.text_info.plain_text.strip():
                key = ent.sheet_id or f"__LAYOUT__:{ent.layout_name}"
                texts_by_sheet.setdefault(key, []).append(ent)

        issues: list[ReviewIssue] = []
        sheets_by_id = {s.sheet_id: s for s in ctx.snapshot.sheets}

        for sid, ents in texts_by_sheet.items():
            sheet = sheets_by_id.get(sid)
            if sheet is not None and not _is_notes_sheet(sheet, ents):
                continue

            # 统一展开所有单行文本与多行 MText 的每一行，按 X 坐标自适应分栏，
            # 避免因某条说明含硬回车换行（多行 MText）或轻微格式前缀而被漏掉导致假跳号
            all_text_lines: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]] = []
            all_clause_lines: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]] = []
            for ent in ents:
                # 排除竖排/旋转 ~90° 文字实体，避免竖条标签或旋转标注被误当成水平条款栏
                if ent.text_info and abs(math.sin(ent.text_info.rotation)) > 0.7:
                    continue
                lines = _iter_text_lines(ent)
                total = len(lines)
                for idx, raw_ln in enumerate(lines):
                    ln = _normalize_clause_line(raw_ln)
                    if not ln:
                        continue
                    box = _line_sub_bbox(ent.bbox, idx, total)
                    all_text_lines.append((ln, ent, box))
                    if PURE_DECIMAL_OR_MEASURE_RE.match(ln):
                        continue
                    if (
                        CLAUSE_DOT_RE.match(ln)
                        or AMBIGUOUS_DOT_RE.match(ln)
                        or SUB_CLAUSE_RE.match(ln)
                        or SECTION_HEADER_RE.match(ln)
                        or MULTI_LEVEL_SUB_RE.match(ln)
                    ):
                        all_clause_lines.append((ln, ent, box))

            columns: list[list[tuple[str, DrawingEntity, tuple[float, float, float, float]]]] = []
            for txt, ent, box in sorted(all_clause_lines, key=lambda p: p[2][0]):
                h = max(ent.text_info.height if ent.text_info else 3.0, 1.5)
                # 链式对比同栏上一条 X 坐标（容差 10 倍字高），避免轻微缩进的条款被挤出本栏
                col_tol = max(h * 10.0, 20.0)
                if columns and abs(box[0] - columns[-1][-1][2][0]) <= col_tol:
                    columns[-1].append((txt, ent, box))
                else:
                    columns.append([(txt, ent, box)])

            real_sheet_id = None if sid.startswith("__LAYOUT__:") else sid
            for col in columns:
                if len(col) < 2:
                    continue
                col.sort(key=lambda p: -((p[2][1] + p[2][3]) * 0.5))
                col_min_x = min(p[2][0] for p in col)
                col_max_x = max(p[2][0] for p in col)
                col_h = max(max((p[1].text_info.height if p[1].text_info else 3.0) for p in col), 1.5)
                col_search_tol = max(col_h * 14.0, 35.0)
                resolved = self._resolve_ambiguous_clauses(col)
                issues.extend(
                    self._check_sequence_in_lines(
                        ctx,
                        resolved,
                        real_sheet_id,
                        all_text_lines=all_text_lines,
                        col_x_range=(col_min_x - col_search_tol, col_max_x + col_search_tol * 2.0),
                    )
                )

        return issues

    @staticmethod
    def _extract_candidate_num(line: str) -> tuple[str, int | None]:
        if SECTION_HEADER_RE.match(line) or MULTI_LEVEL_SUB_RE.match(line):
            return ("header", None)
        if PURE_DECIMAL_OR_MEASURE_RE.match(line):
            return ("other", None)
        m_strict = CLAUSE_DOT_RE.match(line)
        if m_strict:
            return ("strict", int(m_strict.group(1)))
        if SUB_CLAUSE_RE.match(line):
            return ("sub", None)
        m_amb = AMBIGUOUS_DOT_RE.match(line)
        if m_amb:
            return ("ambiguous", int(m_amb.group(1)))
        return ("other", None)

    @staticmethod
    def _has_subheading_in_gap(
        prev_box: tuple[float, float, float, float],
        curr_box: tuple[float, float, float, float],
        all_text_lines: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]] | None,
        col_x_anchor: float,
        col_h: float,
    ) -> bool:
        """检测上下两条款之间是否存在未带汉字编号的小节子标题（如‘管道支吊架材质：’、‘预留套管及孔洞：’），命中则切换新小节。"""
        if not all_text_lines:
            return False
        top_y = (prev_box[1] + prev_box[3]) * 0.5
        bot_y = (curr_box[1] + curr_box[3]) * 0.5
        if top_y <= bot_y:
            return False
        x_tol = max(col_h * 5.0, 20.0)
        for txt, _, tbox in all_text_lines:
            mid_y = (tbox[1] + tbox[3]) * 0.5
            if not (bot_y < mid_y < top_y):
                continue
            if abs(tbox[0] - col_x_anchor) > x_tol:
                continue
            if (
                CLAUSE_DOT_RE.match(txt)
                or AMBIGUOUS_DOT_RE.match(txt)
                or SUB_CLAUSE_RE.match(txt)
                or CLAUSE_PAREN_RE.match(txt)
                or PURE_DECIMAL_OR_MEASURE_RE.match(txt)
            ):
                continue
            clean = txt.strip()
            if (clean.endswith((":", "：")) and len(clean) <= 24) or MULTI_LEVEL_SUB_RE.match(clean):
                return True
        return False

    @staticmethod
    def _has_tight_sequence_ahead(
        idx: int,
        target_num: int,
        col: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]],
        classified: list[tuple[str, int | None]],
    ) -> bool:
        """向后跳过紧密排列的同号条目，检查紧接其后是否衔接 target_num + 1（支持 1, 1.3厚, 1.3厚, 2.25厚 等无空格重号链）。"""
        prev_box = col[idx][2]
        for j in range(idx + 1, len(col)):
            kind_j, num_j = classified[j]
            if kind_j == "header" or num_j is None:
                return False
            _, ent_j, box_j = col[j]
            h_j = max(ent_j.text_info.height if ent_j.text_info else 3.0, 1.5)
            if (prev_box[1] - box_j[3]) > max(h_j * 4.5, 18.0):
                return False
            if num_j == target_num + 1:
                return True
            if num_j != target_num:
                return False
            prev_box = box_j
        return False

    def _resolve_ambiguous_clauses(
        self,
        col: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]],
    ) -> list[tuple[str, DrawingEntity, tuple[float, float, float, float]]]:
        """过滤非条款小数（如 1.3厚、2.0mm），仅保留在上下文中构成连续或连续重号序列的省略空格条款（如 1.10厚->2.20厚、1.->1.3厚->1.3厚->2.25厚）。"""
        classified = [self._extract_candidate_num(ln) for ln, _, _ in col]
        resolved: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]] = []
        last_num: int | None = None

        for i, (item, (kind, num)) in enumerate(zip(col, classified)):
            if kind == "header":
                last_num = None
                resolved.append(item)
            elif kind == "sub":
                resolved.append(item)
            elif kind == "strict" and num is not None:
                last_num = num
                resolved.append(item)
            elif kind == "ambiguous" and num is not None and 1 <= num <= 100:
                next_num = classified[i + 1][1] if i + 1 < len(classified) else None
                # 排除紧跟纯量纲倍率/百分比等非构造条目数值（如 1.5倍、1.5%）
                is_scalar_unit = bool(
                    re.match(r"^\s*\d+\.\d+\s*(?:倍|%|℃|kg|KG|h|小时)(?![0-9A-Za-z])", item[0])
                )
                # 情况 A：新段落起点 1.xx 且紧跟（或跳过紧密重号 1.xx 后）出现 2.xx
                is_seq_start = num == 1 and (
                    next_num == 2
                    or (not is_scalar_unit and self._has_tight_sequence_ahead(i, 1, col, classified))
                )
                # 情况 B：承接上一条 last_num == num - 1
                is_seq_cont = last_num is not None and num == last_num + 1
                # 情况 C：紧密连排重号（如 2. -> 2.3厚 -> 2.3厚 -> 3.）且后面仍接续 num + 1
                is_dup_cont = (
                    not is_scalar_unit
                    and last_num is not None
                    and num == last_num
                    and i > 0
                    and (
                        col[i - 1][2][1] - item[2][3]
                    ) <= max(max(item[1].text_info.height if item[1].text_info else 3.0, 1.5) * 4.5, 18.0)
                    and self._has_tight_sequence_ahead(i, num, col, classified)
                )
                if is_seq_start or is_seq_cont or is_dup_cont:
                    last_num = num
                    resolved.append(item)
        return resolved

    @staticmethod
    def _has_intermediate_clauses_in_gap(
        prev_num: int,
        curr_num: int,
        prev_box: tuple[float, float, float, float],
        curr_box: tuple[float, float, float, float],
        all_text_lines: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]] | None,
        col_x_range: tuple[float, float] | None,
    ) -> bool:
        """在疑似跳号的上下条款纵向间距内检索同栏附近所有文本，避免微缩进/拆分的第3条被漏判成2跳4。"""
        if not all_text_lines or curr_num <= prev_num + 1:
            return False
        top_y = (prev_box[1] + prev_box[3]) * 0.5
        bot_y = (curr_box[1] + curr_box[3]) * 0.5
        if top_y <= bot_y:
            return False

        needed = set(range(prev_num + 1, curr_num))
        found: set[int] = set()
        for txt, _, box in all_text_lines:
            mid_y = (box[1] + box[3]) * 0.5
            if not (bot_y < mid_y < top_y):
                continue
            if col_x_range is not None and not (col_x_range[0] <= box[0] <= col_x_range[1]):
                continue
            m = CLAUSE_DOT_RE.match(txt) or re.match(r"^\s*([1-9]\d{0,2})\s*(?:$|[、)）]|[.．](?!\d))", txt)
            if m:
                val = int(m.group(1))
                if val in needed:
                    found.add(val)
        return needed.issubset(found)

    @staticmethod
    def _make_clause_renumber_action(
        ctx: RuleContext,
        ent: DrawingEntity,
        line: str,
        new_num: int,
        reason: str,
    ) -> list[Any]:
        """构造保留原前缀文字的条款号精准替换指令，避免误改正文里的数字。"""
        m = re.match(r"^(\s*)(\d+)([、.．])(\s*\S{0,10})", line)
        if not m:
            return []
        old_slice = f"{m.group(2)}{m.group(3)}{m.group(4)}"
        new_slice = f"{new_num}{m.group(3)}{m.group(4)}"
        return ctx.make_fix_action(
            "replace_text",
            ent,
            params={"old_text": old_slice, "new_text": new_slice},
            description=f"{reason}：将 \"{m.group(2)}{m.group(3)}\" 改为 \"{new_num}{m.group(3)}\"",
        )

    def _check_sequence_in_lines(
        self,
        ctx: RuleContext,
        items: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]],
        sheet_id: str | None,
        all_text_lines: list[tuple[str, DrawingEntity, tuple[float, float, float, float]]] | None = None,
        col_x_range: tuple[float, float] | None = None,
    ) -> list[ReviewIssue]:
        issues: list[ReviewIssue] = []
        prev_dot: tuple[int, str, tuple[float, float, float, float], DrawingEntity] | None = None
        prev_before_dot: int | None = None
        prev_was_dup = False
        prev_sub: tuple[int, int, str] | None = None
        prev_paren: tuple[int, str] | None = None

        for idx_item, (line, ent, box) in enumerate(items):
            if SECTION_HEADER_RE.match(line):
                prev_dot = None
                prev_before_dot = None
                prev_was_dup = False
                prev_sub = None
                prev_paren = None
                continue

            m_multi = MULTI_LEVEL_SUB_RE.match(line)
            if m_multi:
                m_maj, m_min = int(m_multi.group(1)), int(m_multi.group(2))
                # 若属于当前二级条款下的三级子条（如 1.5 -> 1.5.1..1.5.4），保留外层 1. / 1.5 上下文不断链；若为独立三级标题（如 5.1.3），则重置序列
                if not (prev_sub is not None and prev_sub[0] == m_maj and prev_sub[1] == m_min):
                    prev_dot = None
                    prev_before_dot = None
                    prev_was_dup = False
                    prev_sub = None
                prev_paren = None
                continue

            if PURE_DECIMAL_OR_MEASURE_RE.match(line):
                continue

            # 1. 优先识别带小数的单级条款（如 3.0.4mm / 4.2.0mm），再识别二级小数条款 7.1 / 7.2
            m_strict_first = CLAUSE_DOT_RE.match(line)
            if not m_strict_first and SUB_CLAUSE_RE.match(line):
                m_sub = SUB_CLAUSE_RE.match(line)
                assert m_sub is not None
                maj, min_num = int(m_sub.group(1)), int(m_sub.group(2))
                if maj <= 100 and min_num <= 100:
                    if prev_sub is not None and prev_sub[0] == maj:
                        prev_min, prev_line = prev_sub[1], prev_sub[2]
                        if min_num == prev_min:
                            issues.append(
                                ctx.build_issue(
                                    rule_id=self.rule_id,
                                    rule_layer=self.rule_layer,
                                    discipline=self.discipline,
                                    default_severity="warning",
                                    sheet_id=sheet_id,
                                    title="设计说明子条款编号重复",
                                    description=f"子编号 [{maj}.{min_num}] 与上一条编号相同（上条：\"{prev_line[:24]}\" -> 本条：\"{line[:24]}\"）",
                                    entities=[ent],
                                    highlight_bboxes=[box],
                                )
                            )
                        elif min_num > prev_min + 1:
                            issues.append(
                                ctx.build_issue(
                                    rule_id=self.rule_id,
                                    rule_layer=self.rule_layer,
                                    discipline=self.discipline,
                                    default_severity="warning",
                                    sheet_id=sheet_id,
                                    title="设计说明子条款编号跳号",
                                    description=f"子编号从 [{maj}.{prev_min}] 跳至 [{maj}.{min_num}]（\"{line[:36]}\"）",
                                    entities=[ent],
                                    highlight_bboxes=[box],
                                )
                            )
                    prev_sub = (maj, min_num, line)
                    prev_paren = None
                continue

            # 2. 单级条款编号（含严格匹配及已通过连续性验证的省略空格条目）
            m_dot = CLAUSE_DOT_RE.match(line) or AMBIGUOUS_DOT_RE.match(line)
            if m_dot:
                num = int(m_dot.group(1))
                if 1 <= num <= 100:
                    h_curr = max(ent.text_info.height if ent.text_info else 3.0, 1.5)
                    if prev_dot is not None and self._has_subheading_in_gap(
                        prev_dot[2], box, all_text_lines, prev_dot[2][0], h_curr
                    ):
                        prev_dot = None
                        prev_before_dot = None
                        prev_was_dup = False

                    is_tight_dup_one = (
                        num == 1
                        and prev_dot is not None
                        and prev_dot[0] == 1
                        and abs(box[0] - prev_dot[2][0]) <= max(h_curr * 3.0, 15.0)
                        and (prev_dot[2][1] - box[3]) <= max(h_curr * 2.8, 14.0)
                    )
                    if num == 1 and not is_tight_dup_one:
                        prev_before_dot = None
                        prev_was_dup = False
                        prev_dot = (1, line, box, ent)
                        prev_sub = None
                        prev_paren = None
                        continue

                    curr_was_dup = False
                    if prev_dot is not None:
                        prev_num, prev_line, prev_box, prev_ent = prev_dot
                        if num == prev_num:
                            curr_was_dup = True
                            # 若当前属于同一连续重号串的第 3 条及以上（如 1.,1.,1. 或 2.,2.,2.），已在首个重号处合并生成整段级联修复并全部高亮，此处不重复发单
                            if not prev_was_dup:
                                # 向后顺延收集需连带递推的后续条款（例如 3, 3, 4..9 或 1, 1, 1, 2..9），按逆序生成替换避免编号碰撞
                                cascade: list[tuple[DrawingEntity, str, int]] = []
                                dup_ents: list[DrawingEntity] = []
                                dup_boxes: list[tuple[float, float, float, float]] = []
                                dup_lines: list[str] = []
                                expected_num = prev_num + 1
                                last_k_box = prev_box
                                in_dup_run = True
                                for k_line, k_ent, k_box in items[idx_item:]:
                                    if SECTION_HEADER_RE.match(k_line):
                                        break
                                    mk = CLAUSE_DOT_RE.match(k_line) or AMBIGUOUS_DOT_RE.match(k_line)
                                    if not mk:
                                        continue
                                    k_num = int(mk.group(1))
                                    kh = max(k_ent.text_info.height if k_ent.text_info else 3.0, 1.5)
                                    is_tight_k = (last_k_box[1] - k_box[3]) <= max(kh * 4.5, 18.0)
                                    if in_dup_run and k_num == prev_num and (prev_num != 1 or is_tight_k):
                                        dup_ents.append(k_ent)
                                        dup_boxes.append(k_box)
                                        dup_lines.append(k_line)
                                    else:
                                        in_dup_run = False
                                        if k_num == 1:
                                            break
                                        if k_num >= expected_num:
                                            break
                                    cascade.append((k_ent, k_line, expected_num))
                                    expected_num += 1
                                    last_k_box = k_box
                                actions: list[Any] = []
                                for c_ent, c_line, c_new in reversed(cascade):
                                    actions.extend(
                                        self._make_clause_renumber_action(
                                            ctx,
                                            c_ent,
                                            c_line,
                                            c_new,
                                            "重号自动顺延",
                                        )
                                    )
                                total_dups = 1 + len(dup_ents)
                                cascade_tip = f"（一键顺延后续 {len(cascade)} 条至 {expected_num - 1}、）" if len(cascade) > 1 else ""
                                if total_dups >= 3:
                                    desc = (
                                        f"连续 {total_dups} 条开头编号同为 [{num}、]{cascade_tip}"
                                        f"（首条：\"{prev_line[:22]}\" -> 重号末条：\"{dup_lines[-1][:22]}\"）"
                                    )
                                else:
                                    desc = f"开头编号 [{num}、] 与上一条相同{cascade_tip}（上条：\"{prev_line[:22]}\" -> 本条：\"{line[:22]}\"）"
                                issues.append(
                                    ctx.build_issue(
                                        rule_id=self.rule_id,
                                        rule_layer=self.rule_layer,
                                        discipline=self.discipline,
                                        default_severity="warning",
                                        sheet_id=sheet_id,
                                        title="设计说明条款编号重复",
                                        description=desc,
                                        entities=dup_ents or [ent],
                                        highlight_bboxes=dup_boxes or [box],
                                        fix_actions=actions,
                                    )
                                )
                        elif num < prev_num:
                            actions = []
                            # 相邻两条编号对调（例如 14 -> 16 -> 15）：一次性生成双向互换指令
                            if prev_num == num + 1 and (prev_before_dot is None or num == prev_before_dot + 1):
                                actions.extend(
                                    self._make_clause_renumber_action(
                                        ctx,
                                        prev_ent,
                                        prev_line,
                                        num,
                                        "编号对调互换",
                                    )
                                )
                                actions.extend(
                                    self._make_clause_renumber_action(
                                        ctx,
                                        ent,
                                        line,
                                        prev_num,
                                        "编号对调互换",
                                    )
                                )
                            issues.append(
                                ctx.build_issue(
                                    rule_id=self.rule_id,
                                    rule_layer=self.rule_layer,
                                    discipline=self.discipline,
                                    default_severity="warning",
                                    sheet_id=sheet_id,
                                    title="设计说明条款编号顺序倒挂",
                                    description=f"开头编号从 [{prev_num}、] 倒退至 [{num}、]（上条：\"{prev_line[:20]}\" -> 本条：\"{line[:20]}\"）",
                                    entities=[prev_ent, ent] if actions else [ent],
                                    highlight_bboxes=[prev_box, box] if actions else [box],
                                    fix_actions=actions,
                                )
                            )
                        elif num > prev_num + 1:
                            if not self._has_intermediate_clauses_in_gap(
                                prev_num,
                                num,
                                prev_box,
                                box,
                                all_text_lines,
                                col_x_range,
                            ):
                                # 若下一条正好是 prev_num + 1（即典型的 14->16->15 对调），统一合并由下一条“顺序倒挂”一次性双向互换，不额外拆出一条无修复指令的“跳号”残留问题
                                next_is_swap = False
                                if idx_item + 1 < len(items):
                                    n_line = items[idx_item + 1][0]
                                    mn = CLAUSE_DOT_RE.match(n_line) or AMBIGUOUS_DOT_RE.match(n_line)
                                    if mn and int(mn.group(1)) == prev_num + 1:
                                        next_is_swap = True
                                if not next_is_swap:
                                    actions = self._make_clause_renumber_action(
                                        ctx,
                                        ent,
                                        line,
                                        prev_num + 1,
                                        "跳号补正",
                                    )
                                    issues.append(
                                        ctx.build_issue(
                                            rule_id=self.rule_id,
                                            rule_layer=self.rule_layer,
                                            discipline=self.discipline,
                                            default_severity="warning",
                                            sheet_id=sheet_id,
                                            title="设计说明条款编号跳号",
                                            description=f"开头编号从 [{prev_num}、] 跳至 [{num}、]（上条：\"{prev_line[:20]}\" -> 本条：\"{line[:20]}\"）",
                                            entities=[ent],
                                            highlight_bboxes=[box],
                                            fix_actions=actions,
                                        )
                                    )
                    prev_before_dot = prev_dot[0] if prev_dot else None
                    prev_was_dup = curr_was_dup
                    prev_dot = (num, line, box, ent)
                    prev_sub = None
                    prev_paren = None
                continue

            m_par = CLAUSE_PAREN_RE.match(line)
            if m_par:
                pnum = int(m_par.group(1))
                if pnum == 1:
                    prev_paren = (1, line)
                    continue
                if pnum <= 50 and prev_paren is not None:
                    prev_pnum, prev_pline = prev_paren
                    if pnum == prev_pnum or pnum > prev_pnum + 1:
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="warning",
                                sheet_id=sheet_id,
                                title="设计说明子条序号异常",
                                description=f"子序号从 ({prev_pnum}) 变为 ({pnum})（上条：\"{prev_pline[:20]}\" -> 本条：\"{line[:20]}\"）",
                                entities=[ent],
                                highlight_bboxes=[box],
                            )
                        )
                prev_paren = (pnum, line)
        return issues


class NotesBasicTextCheckRule(BaseRule):
    """L1-TXT-002: 设计说明基础错别字、占位符、重复标点与括号闭合检查（支持行级高亮与一键改字）。"""

    rule_id = "L1-TXT-002"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []
        for ent in ctx.snapshot.entities:
            if ent.text_info is None:
                continue
            lines = _iter_text_lines(ent)
            if not lines:
                continue

            total = len(lines)
            for idx, line in enumerate(lines):
                line_box = _line_sub_bbox(ent.bbox, idx, total)
                line_tag = f"第 {idx + 1} 行" if total > 1 else "文字"

                # 1. 工程高频错别字（提供一键替换）
                for wrong, right in ENGINEERING_TYPOS:
                    pos = line.find(wrong)
                    if pos >= 0:
                        snippet = _extract_snippet(line, pos, pos + len(wrong))
                        actions = ctx.make_fix_action(
                            "replace_text",
                            ent,
                            params={"old_text": wrong, "new_text": right},
                            description=f"将错别字 \"{wrong}\" 一键替换为 \"{right}\"",
                        )
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="warning",
                                title=f"发现工程错别字：{wrong} -> {right}",
                                description=f"{line_tag} \"{snippet}\" 中的 \"{wrong}\" 疑似错写，建议改为 \"{right}\"",
                                entities=[ent],
                                highlight_bboxes=[line_box],
                                fix_actions=actions,
                            )
                        )

                # 2. 连续重复标点（排除省略号等合理符号，精确展示前后文）
                m_punct = REPEAT_PUNCT_RE.search(line)
                if m_punct:
                    dup = m_punct.group(1)
                    snippet = _extract_snippet(line, m_punct.start(1), m_punct.end(1))
                    actions = ctx.make_fix_action(
                        "replace_text",
                        ent,
                        params={"old_text": dup, "new_text": dup[0]},
                        description=f"合并重复标点 \"{dup}\" 为 \"{dup[0]}\"",
                    )
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="info",
                            title="存在连续重复标点符号",
                            description=f"{line_tag}发现重复标点 \"{dup}\"：\"{snippet}\"",
                            entities=[ent],
                            highlight_bboxes=[line_box],
                            fix_actions=actions,
                        )
                    )

                # 3. 占位符/草稿字眼（人工确认）
                m_draft = DRAFT_WORD_RE.search(line)
                if m_draft:
                    snippet = _extract_snippet(line, m_draft.start(), m_draft.end())
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            title="说明或标注含未定占位文字",
                            description=f"{line_tag}发现未定占位词 \"{m_draft.group(0)}\"：\"{snippet}\"",
                            entities=[ent],
                            highlight_bboxes=[line_box],
                        )
                    )

        # 4. 上下文联合括号配对检查：
        #    先将同一水平行（同 Y）以及同一纵栏紧邻换行（|dx_left| <= 16*h, dy <= 3.5*h）的文字碎块合并为“上下文段落”，
        #    在上下文区块内部合并配对 ()/（） 与 【】；同时忽略孤立短碎块与左1右0的轻微不对称，仅当整段明确缺失某一边时提示
        text_ents = [e for e in ctx.snapshot.entities if e.text_info and e.text_info.plain_text.strip()]
        context_blocks = self._build_text_context_blocks(text_ents)

        block_stats: list[dict[str, Any]] = []
        for block in context_blocks:
            block_texts = [e.text_info.plain_text for e in block if e.text_info]  # type: ignore[union-attr]
            joined = "\n".join(block_texts)
            cleaned_lines = [LIST_RIGHT_PAREN_PREFIX_RE.sub("", ln.strip()) for ln in joined.splitlines() if ln.strip()]
            cleaned_full = "\n".join(cleaned_lines)
            op = cleaned_full.count("(") + cleaned_full.count("（")
            cp = cleaned_full.count(")") + cleaned_full.count("）")
            oc = joined.count("【")
            cc = joined.count("】")
            block_stats.append(
                {
                    "block": block,
                    "layout": block[0].layout_name,
                    "bbox": (
                        min(e.bbox[0] for e in block),
                        min(e.bbox[1] for e in block),
                        max(e.bbox[2] for e in block),
                        max(e.bbox[3] for e in block),
                    ),
                    "h": max(max((e.text_info.height if e.text_info else 3.0) for e in block), 1.5),
                    "cleaned_lines": cleaned_lines,
                    "cleaned_full": cleaned_full,
                    "op": op,
                    "cp": cp,
                    "oc": oc,
                    "cc": cc,
                }
            )

        reconciled_indices: set[int] = set()
        for idx_b, st in enumerate(block_stats):
            if idx_b in reconciled_indices:
                continue
            op, cp, oc, cc = st["op"], st["cp"], st["oc"], st["cc"]
            paren_missing_side = (op > 0 and cp == 0) or (cp > 0 and op == 0)
            bracket_missing_side = (oc > 0 and cc == 0) or (cc > 0 and oc == 0)
            if not (paren_missing_side or bracket_missing_side):
                continue

            # 若紧邻下方/同列存在互补残缺括号块（如跨多行拆分或中间夹杂其它图元导致未归并），先执行跨块合并配对校验
            bx0, by0, bx1, by1 = st["bbox"]
            bh = st["h"]
            paired_externally = False
            for idx_other, other in enumerate(block_stats):
                if idx_other == idx_b or other["layout"] != st["layout"]:
                    continue
                ox0, oy0, ox1, oy1 = other["bbox"]
                oh = other["h"]
                ref_h = max(bh, oh)
                x_aligned = abs(ox0 - bx0) <= max(ref_h * 18.0, 60.0) or (min(bx1, ox1) >= max(bx0, ox0))
                v_dist = max(by0 - oy1, oy0 - by1, 0.0)
                if x_aligned and v_dist <= max(ref_h * 6.0, 30.0):
                    if paren_missing_side and (op + other["op"]) > 0 and (cp + other["cp"]) > 0 and (op + other["op"]) == (cp + other["cp"]):
                        reconciled_indices.add(idx_other)
                        paired_externally = True
                        break
                    if bracket_missing_side and (oc + other["oc"]) > 0 and (cc + other["cc"]) > 0 and (oc + other["oc"]) == (cc + other["cc"]):
                        reconciled_indices.add(idx_other)
                        paired_externally = True
                        break
            if paired_externally:
                continue

            # 过滤纯短碎块（如孤立的 "(3" / ")" / "("），避免被局部截断或未识别归组的短标签误报
            if len(st["cleaned_full"].strip()) < 8:
                continue

            block = st["block"]
            cleaned_lines = st["cleaned_lines"]
            # 定位区块内首个出现不平衡符号的实体与行
            target_ent = block[0]
            bad_idx = 0
            bad_line = cleaned_lines[0] if cleaned_lines else ""
            for ent_b in block:
                eb_lines = _iter_text_lines(ent_b)
                for b_i, raw_ln in enumerate(eb_lines):
                    cln = LIST_RIGHT_PAREN_PREFIX_RE.sub("", raw_ln)
                    if (cln.count("(") + cln.count("（")) != (cln.count(")") + cln.count("）")) or raw_ln.count("【") != raw_ln.count("】"):
                        target_ent = ent_b
                        bad_idx = b_i
                        bad_line = raw_ln
                        break
                else:
                    continue
                break

            b_total = max(len(_iter_text_lines(target_ent)), 1)
            bad_box = _line_sub_bbox(target_ent.bbox, bad_idx, b_total)
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="info",
                    title="文字中括号缺失配对边",
                    description=f"上下文段落内括号缺失另一边（左 {op + oc} vs 右 {cp + cc}）：\"{bad_line[:44]}\"",
                    entities=[target_ent],
                    highlight_bboxes=[bad_box],
                )
            )

        return issues

    @staticmethod
    def _build_text_context_blocks(entities: list[DrawingEntity]) -> list[list[DrawingEntity]]:
        """按 (layout_name, 纵栏/水平同行) 将拆分的单行文字与紧邻换行文字聚合为语义上下文块。"""
        if not entities:
            return []

        # 第一步：按 (layout_name, 中心Y, 水平邻接X) 合并同一水平行上的文字碎片，严禁跨房间/跨图幅远距离合并同 Y 文字
        rows: list[list[DrawingEntity]] = []
        for ent in sorted(entities, key=lambda e: (e.layout_name, -((e.bbox[1] + e.bbox[3]) * 0.5), e.bbox[0])):
            cy = (ent.bbox[1] + ent.bbox[3]) * 0.5
            h = max(ent.text_info.height if ent.text_info else 3.0, 1.5)
            if rows and rows[-1][0].layout_name == ent.layout_name:
                prev_ent = rows[-1][-1]
                prev_cy = (rows[-1][0].bbox[1] + rows[-1][0].bbox[3]) * 0.5
                prev_h = max(rows[-1][0].text_info.height if rows[-1][0].text_info else 3.0, 1.5)
                x_gap = ent.bbox[0] - prev_ent.bbox[2]
                if (
                    abs(prev_cy - cy) <= max(max(h, prev_h) * 1.15, 2.5)
                    and x_gap <= max(max(h, prev_h) * 10.0, 40.0)
                ):
                    rows[-1].append(ent)
                    continue
            rows.append([ent])

        for r in rows:
            r.sort(key=lambda e: e.bbox[0])

        # 第二步：将同一纵栏内紧邻的上下行（如 "（氡、甲醛..." 与下一行 "苯、甲苯）..."）合并为上下文块
        # 注意：若下一行本身以独立条款编号（如 "1、"、"2."、"1)"、"一、"）开头，则说明是新条款，不与上一条合并
        new_clause_start_re = re.compile(r"^\s*(?:\d{1,2}(?!\.\d)\s*[、.．\)]|[一二三四五六七八九十]{1,3}\s*、)")
        blocks: list[list[DrawingEntity]] = []
        block_meta: list[tuple[str, float, float, float, float]] = []  # (layout, min_x, max_x, bottom_y, height)

        for row in rows:
            row_layout = row[0].layout_name
            row_min_x = min(e.bbox[0] for e in row)
            row_max_x = max(e.bbox[2] for e in row)
            row_top_y = max(e.bbox[3] for e in row)
            row_bot_y = min(e.bbox[1] for e in row)
            row_h = max(max(e.text_info.height if e.text_info else 3.0 for e in row), 1.5)
            row_lead_text = row[0].text_info.plain_text if row[0].text_info else ""
            starts_new_clause = bool(new_clause_start_re.match(row_lead_text))

            matched_idx: int | None = None
            if not starts_new_clause:
                for idx in range(len(blocks) - 1, -1, -1):
                    b_layout, b_min_x, b_max_x, b_bot_y, b_h = block_meta[idx]
                    if b_layout != row_layout:
                        break
                    v_gap = b_bot_y - row_top_y
                    # 同一纵栏紧邻换行：允许轻微缩进、或者上一行拆成左右两半且与下一行在水平跨度上重叠
                    x_close = abs(row_min_x - b_min_x) <= max(row_h * 18.0, 40.0)
                    x_overlap = min(b_max_x, row_max_x) >= max(b_min_x, row_min_x) and abs(row_min_x - b_min_x) <= max(row_h * 35.0, 120.0)
                    if -max(row_h, b_h) * 1.5 <= v_gap <= max(row_h, b_h) * 4.0 and (x_close or x_overlap):
                        matched_idx = idx
                        break

            if matched_idx is not None:
                blocks[matched_idx].extend(row)
                _, b_min_x, b_max_x, _, b_h = block_meta[matched_idx]
                block_meta[matched_idx] = (
                    row_layout,
                    min(b_min_x, row_min_x),
                    max(b_max_x, row_max_x),
                    row_bot_y,
                    max(b_h, row_h),
                )
            else:
                blocks.append(list(row))
                block_meta.append((row_layout, row_min_x, row_max_x, row_bot_y, row_h))

        return blocks


class ObsoleteStandardReferenceRule(BaseRule):
    """L1-TXT-003: 设计说明引用作废/过时国标规范审查。"""

    rule_id = "L1-TXT-003"
    rule_layer = "L1"
    discipline = "arch"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []
        all_text_joined = "\n".join(
            ent.text_info.plain_text
            for ent in ctx.snapshot.entities
            if ent.text_info is not None
        )
        has_gb55037 = bool(re.search(r"GB\s*55037[-－]2022", all_text_joined, re.IGNORECASE))
        excluded_uids, _ = detect_non_interior_sections(ctx)

        for ent in ctx.snapshot.entities:
            if ent.text_info is None or ent.uid in excluded_uids:
                continue
            lines = _iter_text_lines(ent)
            if not lines:
                continue

            total = len(lines)
            for idx, line in enumerate(lines):
                for pat, replacement, reason, new_code in OBSOLETE_STANDARDS:
                    m = pat.search(line)
                    if not m:
                        continue
                    if "50016" in m.group(0) and has_gb55037:
                        continue

                    line_box = _line_sub_bbox(ent.bbox, idx, total)
                    snippet = _extract_snippet(line, m.start(), m.end())
                    old_code = m.group(0)
                    actions = ctx.make_fix_action(
                        "replace_text",
                        ent,
                        params={"old_text": old_code, "new_text": new_code},
                        description=f"将过时规范编号 \"{old_code}\" 替换为 \"{new_code}\"",
                    )
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            sheet_id=ent.sheet_id,
                            title=f"疑似引用作废或需配套更新的国家规范：{old_code}",
                            description=f"{reason}（原文：\"{snippet}\"）",
                            code_reference=replacement,
                            suggestion=f"建议核查并更新为：{replacement}",
                            entities=[ent],
                            highlight_bboxes=[line_box],
                            source_anchors=[
                                SourceAnchor(label="原规范引用", excerpt=line, uid=ent.uid, bbox=line_box)
                            ],
                            fix_actions=actions,
                        )
                    )

        return issues


class SemanticTextProofreadRule(BaseRule):
    """L1-TXT-004: 基于大模型的施工图文字错别字与语义逻辑校对（需本地配置启用后生效，默认兼容 Agnes）。"""

    rule_id = "L1-TXT-004"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        cfg = load_llm_config()
        if not cfg.enabled or not cfg.api_key.strip():
            return []

        excluded_uids, _ = detect_non_interior_sections(ctx)
        occurrences: list[tuple[DrawingEntity, int, int, str]] = []
        unique_lines: list[str] = []
        seen_lines: set[str] = set()

        for ent in ctx.snapshot.entities:
            if ent.text_info is None or ent.uid in excluded_uids:
                continue
            lines = _iter_text_lines(ent)
            if not lines:
                continue
            total = len(lines)
            for idx, line in enumerate(lines):
                if not is_candidate_semantic_line(line):
                    continue
                # 已被确定性词典或占位符规则命中的行不再重复送审
                if any(wrong in line for wrong, _ in ENGINEERING_TYPOS) or DRAFT_WORD_RE.search(line):
                    continue
                occurrences.append((ent, idx, total, line))
                if line not in seen_lines:
                    seen_lines.add(line)
                    unique_lines.append(line)

        if not unique_lines:
            return []

        findings_by_line = proofread_lines(unique_lines, cfg=cfg)
        if not findings_by_line:
            return []

        issues: list[ReviewIssue] = []
        for ent, idx, total, line in occurrences:
            findings = findings_by_line.get(line)
            if not findings:
                continue
            line_box = _line_sub_bbox(ent.bbox, idx, total)
            for f in findings:
                if f.wrong not in line:
                    continue
                actions = ctx.make_fix_action(
                    "replace_text",
                    ent,
                    params={"old_text": f.wrong, "new_text": f.right},
                    description=f"AI 语义修正：将 \"{f.wrong}\" 替换为 \"{f.right}\"",
                )
                is_typo = f.category == "typo"
                title = (
                    f"AI语义校对：疑似错词（{f.wrong} -> {f.right}）"
                    if is_typo
                    else f"AI语义校对：疑似语义或逻辑异常"
                )
                pos = line.find(f.wrong)
                snippet = _extract_snippet(line, pos, pos + len(f.wrong))
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent.sheet_id,
                        title=title,
                        description=f"{f.reason}（原文：\"{snippet}\"；建议改为：\"{f.right}\"）",
                        code_reference=f.code_reference or None,
                        suggestion=f"建议将 \"{f.wrong}\" 改为 \"{f.right}\"",
                        entities=[ent],
                        highlight_bboxes=[line_box],
                        source_anchors=[
                            SourceAnchor(label="原文出处", excerpt=line, uid=ent.uid, bbox=line_box)
                        ],
                        fix_actions=actions,
                    )
                )

        return issues


_REFERENCED_STD_RE = re.compile(
    r"(?<![A-Za-z0-9])((?:GB/?T?|JGJ/?T?|CJJ/?T?|CECS|DB\d+/?T?)\s*[-－]?\s*\d{3,6}(?:\.\d+)?(?:\s*[-－]\s*\d{2,4})?)(?![0-9A-Za-z.\-])",
    re.IGNORECASE,
)
_GLOBAL_DIGEST_KEYWORD_RE = re.compile(
    r"严禁|禁止|不得|必须|冷库|洁净|机房|气体灭火|防水|防潮|防火|耐火|疏散|龙骨|石膏板|防滑|无障碍|GB|JGJ|DB\d+"
)


def _extract_referenced_standards(entities: list[DrawingEntity]) -> list[str]:
    """提取全图已明确提及的国家/行业标准编号，供大模型过滤已覆盖规范，避免重复误报漏项。"""
    found: list[str] = []
    seen: set[str] = set()
    for ent in entities:
        if ent.text_info is None:
            continue
        for m in _REFERENCED_STD_RE.finditer(ent.text_info.plain_text):
            raw = re.sub(r"\s+", " ", m.group(1)).strip().upper()
            norm = re.sub(r"[\s\-－/]+", "", raw)
            if norm not in seen:
                seen.add(norm)
                found.append(raw)
    return found


class SemanticSectionAuditRule(BaseRule):
    """L1-TXT-005: 基于大模型的整段/跨区块说明逻辑冲突与现行规范/做法漏项审校。"""

    rule_id = "L1-TXT-005"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        cfg = load_llm_config()
        if not cfg.enabled or not cfg.api_key.strip():
            return []

        excluded_uids, _ = detect_non_interior_sections(ctx)
        text_entities = [e for e in ctx.snapshot.entities if e.text_info is not None and e.uid not in excluded_uids]
        if not text_entities:
            return []

        existing_standards = _extract_referenced_standards(text_entities)
        blocks = NotesBasicTextCheckRule._build_text_context_blocks(text_entities)

        # 将同一空间页/布局内的相邻语义块合并为 10~45 行一组的审校片段，保留完整前后文联系
        grouped_items: dict[tuple[str, str], list[tuple[DrawingEntity, int, int, str]]] = {}
        for blk in blocks:
            for ent in blk:
                lines = _iter_text_lines(ent)
                total = len(lines)
                for idx, line in enumerate(lines):
                    if not is_candidate_semantic_line(line):
                        continue
                    key = (ent.layout_name or "", ent.sheet_id or "")
                    grouped_items.setdefault(key, []).append((ent, idx, total, line))

        if not grouped_items:
            return []

        section_records: list[list[tuple[DrawingEntity, int, int, str]]] = []
        max_lines_per_sec = 45
        for key in sorted(grouped_items.keys()):
            items = grouped_items[key]
            for start in range(0, len(items), max_lines_per_sec):
                chunk = items[start : start + max_lines_per_sec]
                if len(chunk) >= 2 or sum(len(x[3]) for x in chunk) >= 18:
                    section_records.append(chunk)

        # 若整图拆分出多个片段，额外组装一份跨片段关键摘要，专门捕捉总说明与分项做法之间的跨段矛盾
        if len(section_records) > 1:
            digest_items: list[tuple[DrawingEntity, int, int, str]] = []
            seen_digest: set[str] = set()
            for chunk in section_records:
                for rec in chunk:
                    txt = rec[3]
                    if txt in seen_digest or not _GLOBAL_DIGEST_KEYWORD_RE.search(txt):
                        continue
                    seen_digest.add(txt)
                    digest_items.append(rec)
                    if len(digest_items) >= 60:
                        break
                if len(digest_items) >= 60:
                    break
            if len(digest_items) >= 3:
                section_records.append(digest_items)

        if not section_records:
            return []

        sections_text = [[rec[3] for rec in chunk] for chunk in section_records]
        findings_by_sec = audit_sections(
            sections_text,
            existing_standards=existing_standards,
            cfg=cfg,
        )
        if not findings_by_sec:
            return []

        issues: list[ReviewIssue] = []
        seen_issue_keys: set[tuple[str, str, str]] = set()
        for sec_idx, findings in sorted(findings_by_sec.items()):
            chunk = section_records[sec_idx]
            for f in findings:
                if not (0 <= f.anchor_id < len(chunk)):
                    continue
                anchor_ent, a_idx, a_total, a_line = chunk[f.anchor_id]
                anchor_box = _line_sub_bbox(anchor_ent.bbox, a_idx, a_total)

                entities_hit: list[DrawingEntity] = [anchor_ent]
                boxes: list[tuple[float, float, float, float]] = [anchor_box]
                anchors = [
                    SourceAnchor(label="涉及条文", excerpt=a_line, uid=anchor_ent.uid, bbox=anchor_box)
                ]
                rel_uid = ""
                if f.related_id is not None and 0 <= f.related_id < len(chunk):
                    rel_ent, r_idx, r_total, r_line = chunk[f.related_id]
                    rel_box = _line_sub_bbox(rel_ent.bbox, r_idx, r_total)
                    if rel_ent.uid != anchor_ent.uid:
                        entities_hit.append(rel_ent)
                    boxes.append(rel_box)
                    anchors.append(
                        SourceAnchor(label="对照条文", excerpt=r_line, uid=rel_ent.uid, bbox=rel_box)
                    )
                    rel_uid = f"{rel_ent.uid}:{r_idx}"
                    extra_rel = f"；对照条文：\"{r_line[:42]}\""
                else:
                    extra_rel = ""

                # 跨片段总览摘要与单段审校可能命中同一冲突，按 (category, anchor_uid_line, rel_uid, title) 去重
                dedup_sig = (f.category, f"{anchor_ent.uid}:{a_idx}", rel_uid or f.title)
                if dedup_sig in seen_issue_keys:
                    continue
                seen_issue_keys.add(dedup_sig)

                actions = []
                if f.wrong and f.right and f.wrong in a_line:
                    actions = ctx.make_fix_action(
                        "replace_text",
                        anchor_ent,
                        params={"old_text": f.wrong, "new_text": f.right},
                        description=f"AI 修正冲突表述：将 \"{f.wrong}\" 替换为 \"{f.right}\"",
                    )

                prefix_map = {
                    "conflict": "AI逻辑冲突",
                    "omission": "AI规范/做法漏项",
                    "logic": "AI工程逻辑异常",
                }
                prefix = prefix_map.get(f.category, "AI深度审校")
                severity = "error" if f.category == "conflict" else "warning"

                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity=severity,
                        sheet_id=anchor_ent.sheet_id,
                        title=f"{prefix}：{f.title}",
                        description=f"{f.reason}（涉及：\"{a_line[:44]}\"{extra_rel}）",
                        code_reference=f.code_reference,
                        suggestion=f.suggestion,
                        entities=entities_hit,
                        highlight_bboxes=boxes,
                        source_anchors=anchors,
                        fix_actions=actions,
                    )
                )

        return issues
