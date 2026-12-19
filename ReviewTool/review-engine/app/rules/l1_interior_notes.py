"""L1/L2 级：室内精装设计说明专审（业态识别、规范适用性、条文缺失/多余、消防与燃烧性能、构造做法）。"""

from __future__ import annotations

import re
from dataclasses import dataclass, field

from app.rules.base import BaseRule, RuleContext
from app.rules.scope_filter import detect_non_interior_sections
from app.schemas import DrawingEntity, ReviewIssue, SourceAnchor

# ---------------------------------------------------------------------------
# 1. 项目业态与场景特征识别
# ---------------------------------------------------------------------------

PROJECT_TYPE_KEYWORDS: list[tuple[str, str, tuple[str, ...]]] = [
    ("residential", "住宅精装", ("住宅", "精装房", "样板房", "商品房", "公寓", "主卧", "次卧", "客厅", "阳台", "户内")),
    ("office", "办公精装", ("办公", "写字楼", "办公室", "会议室", "茶水间", "总经理室", "总裁室", "工位", "接待大厅")),
    ("commercial_dining", "商业/餐饮精装", ("餐饮", "餐厅", "厨房", "后厨", "包厢", "营业厅", "收银", "商场", "店铺", "商铺", "美食")),
    ("hotel", "酒店精装", ("酒店", "宾馆", "客房", "套房", "布草间", "大堂吧", "全日制餐厅")),
    ("medical", "医疗空间精装", ("医院", "门诊", "诊室", "病房", "护士站", "手术室", "医疗", "口腔", "医美")),
    ("education", "教育空间精装", ("学校", "教室", "实验室", "图书馆", "幼儿园", "培训")),
]

SCENE_TAG_KEYWORDS: dict[str, tuple[str, ...]] = {
    "wet_area": ("卫生间", "洗手间", "公卫", "男卫", "女卫", "淋浴", "浴室", "开水间", "茶水间"),
    "kitchen": ("厨房", "后厨", "备餐间", "烹饪", "操作间"),
    "cold_storage": ("冷库", "冷冻库", "冷藏库"),
    "underground": ("地下室", "地下一层", "地下二层", "B1", "B2", "负一层", "负二层", "半地下"),
    "high_rise": ("高层", "超高层", "裙房"),
    "alteration": ("拆改", "拆除", "砌体定位", "隔墙定位", "改造", "二次装修", "二次装修改造"),
    "accessible": ("无障碍", "无障碍卫生间", "残卫", "盲道", "轮椅"),
}

_DIRECT_PROJECT_NAME_RE = re.compile(
    r"(?:工程名称|项目名称|工程概况|项目概况)\s*[:：]?\s*([^\n]{2,60})"
)


@dataclass
class InteriorProjectProfile:
    project_type: str = "general_public"
    project_type_label: str = "通用公建精装"
    scene_tags: set[str] = field(default_factory=set)
    all_text: str = ""
    notes_entities: list[DrawingEntity] = field(default_factory=list)
    catalog_and_room_text: str = ""


def _detect_interior_project(ctx: RuleContext) -> InteriorProjectProfile:
    """从图纸目录、图框、说明与图面文字自动识别业态类型与场景标签。"""
    sheets_text_parts: list[str] = []
    for sf in ctx.snapshot.sheets:
        if sf.drawing_title:
            sheets_text_parts.append(sf.drawing_title)

    all_texts: list[str] = []
    notes_ents: list[DrawingEntity] = []
    room_or_block_parts: list[str] = []
    excluded_uids, _ = detect_non_interior_sections(ctx)

    for ent in ctx.snapshot.entities:
        if ent.uid in excluded_uids:
            continue
        if ent.text_info is not None and ent.text_info.plain_text.strip():
            txt = ent.text_info.plain_text.strip()
            all_texts.append(txt)
            # 长说明或带条款编号的文本归入说明实体
            if len(txt) >= 12 or re.match(r"^\s*(?:[一二三四五六七八九十]+[、.．]|\d+[\.、])", txt):
                notes_ents.append(ent)
            if len(txt) <= 24 and not re.match(r"^\s*(?:[一二三四五六七八九十]+[、.．]|\d+[\.、])", txt):
                room_or_block_parts.append(txt)
        if ent.block_info is not None:
            if ent.block_info.effective_name:
                room_or_block_parts.append(ent.block_info.effective_name)
            for v in ent.block_info.attributes.values():
                if v:
                    room_or_block_parts.append(v)

    joined_all = "\n".join(all_texts)
    catalog_room_joined = "\n".join(sheets_text_parts + room_or_block_parts)

    # 优先从工程名称/图框标题/房间名判定业态（避免被总说明里乱套的模板词带偏）
    header_hint = "\n".join(sheets_text_parts)
    m_name = _DIRECT_PROJECT_NAME_RE.search(joined_all)
    if m_name:
        header_hint += "\n" + m_name.group(1)
    score_source = header_hint + "\n" + catalog_room_joined

    best_type = "general_public"
    best_label = "通用公建精装"
    best_score = 0
    for ptype, plabel, kws in PROJECT_TYPE_KEYWORDS:
        sc = sum(3 if k in header_hint else (1 if k in score_source else 0) for k in kws)
        if sc > best_score:
            best_score = sc
            best_type = ptype
            best_label = plabel

    tags: set[str] = set()
    for tag, kws in SCENE_TAG_KEYWORDS.items():
        if any(k in score_source or k in joined_all for k in kws):
            tags.add(tag)

    return InteriorProjectProfile(
        project_type=best_type,
        project_type_label=best_label,
        scene_tags=tags,
        all_text=joined_all,
        notes_entities=notes_ents,
        catalog_and_room_text=catalog_room_joined,
    )


def _first_notes_anchor(ctx: RuleContext, profile: InteriorProjectProfile) -> DrawingEntity | None:
    if profile.notes_entities:
        return profile.notes_entities[0]
    for ent in ctx.snapshot.entities:
        if ent.text_info is not None and ent.text_info.plain_text.strip():
            return ent
    return None


# ---------------------------------------------------------------------------
# 2. 规范适用性审查（适用规范漏引 / 不适用规范误引）
# ---------------------------------------------------------------------------

def _has_std(text: str, code_digits: str) -> bool:
    return bool(re.search(rf"(?:GB|JGJ|CJJ|CECS)\s*/?T?\s*[-－]?\s*{code_digits}\b", text, re.IGNORECASE))


class InteriorStandardApplicabilityRule(BaseRule):
    """L1-INT-001: 自动识别项目业态，审查适用规范漏引与不适用规范误引。"""

    rule_id = "L1-INT-001"
    rule_layer = "L1"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []
        profile = _detect_interior_project(ctx)
        _, excluded_sections = detect_non_interior_sections(ctx)
        for sec_title, sec_ent in excluded_sections:
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="warning",
                    sheet_id=sec_ent.sheet_id,
                    title=f"非本项目范围专篇：《{sec_title}》，建议移除",
                    description=f"检测到专篇《{sec_title}》不属于当前【{profile.project_type_label}】室内精装范围（疑似套用或拼贴了其他专业说明/底图），易导致专业边界不清。",
                    suggestion=f"建议将《{sec_title}》从本套室内精装设计说明/图纸中移除（若确属机电/建筑专业配套内容，请归入对应专业图纸）。",
                    entities=[sec_ent],
                    highlight_bboxes=[sec_ent.bbox],
                )
            )
        if len(profile.notes_entities) < 2 and len(profile.all_text) < 80:
            return issues

        anchor = _first_notes_anchor(ctx, profile)
        if anchor is None:
            return issues

        txt = profile.all_text

        # A. 适用规范漏引检查
        required_stds: list[tuple[str, str, str]] = [
            ("50222", "《建筑内部装修设计防火规范》GB 50222-2017", "室内精装核心防火强制依据"),
            ("55037", "《建筑防火通用规范》GB 55037-2022", "全文强制建筑防火通用规范（第6章含室内装修）"),
            ("50325", "《民用建筑工程室内环境污染控制标准》GB 50325-2020（含2023局部修订）", "室内精装环保与污染物控制依据"),
            ("50210", "《建筑装饰装修工程质量验收标准》GB 50210-2018", "装饰装修施工质量验收依据"),
        ]
        if profile.project_type == "residential":
            required_stds.append(("55038", "《住宅项目规范》GB 55038-2025", "识别为住宅精装，须补充最新全文强制《住宅项目规范》"))
        if "wet_area" in profile.scene_tags:
            required_stds.append(("55030", "《建筑与市政工程防水通用规范》GB 55030-2022", "项目含卫生间/湿区，须补充防水通用规范"))
        if "accessible" in profile.scene_tags or profile.project_type in ("commercial_dining", "hotel", "medical", "office"):
            required_stds.append(("55019", "《建筑与市政工程无障碍通用规范》GB 55019-2021", "公建/无障碍区域须引用全文强制无障碍通用规范"))

        missing_stds = [name for digits, name, _reason in required_stds if not _has_std(txt, digits)]
        if missing_stds:
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="warning",
                    sheet_id=anchor.sheet_id,
                    title=f"[{profile.project_type_label}] 设计依据漏引 {len(missing_stds)} 项适用现行规范",
                    description=f"系统自动识别本项目为【{profile.project_type_label}】，但设计说明中未见引用以下适用现行规范：{'；'.join(missing_stds)}。",
                    code_reference="；".join(missing_stds),
                    suggestion=f"建议在《设计依据》中补充引用：\n" + "\n".join(f"• {s}" for s in missing_stds),
                    entities=[anchor],
                    highlight_bboxes=[anchor.bbox],
                    source_anchors=[SourceAnchor(label="设计说明", excerpt=anchor.text_info.plain_text[:80] if anchor.text_info else "", uid=anchor.uid, bbox=anchor.bbox)],
                )
            )

        # B. 不适用规范误引检查（套用历史模板典型错误）
        inappropriate_checks: list[tuple[re.Pattern[str], bool, str, str]] = [
            (
                re.compile(r"(?:GB\s*50096|住宅设计规范|住宅建筑规范|GB\s*50368)", re.IGNORECASE),
                profile.project_type in ("office", "commercial_dining", "hotel", "medical"),
                "非住宅项目误引住宅类规范",
                f"当前识别项目为【{profile.project_type_label}】，说明中却引用了住宅类规范，疑似套用住宅项目总说明模板。",
            ),
            (
                re.compile(r"(?:GB\s*50072|冷库设计标准|冷库设计规范)", re.IGNORECASE),
                "cold_storage" not in profile.scene_tags,
                "无冷库空间却引用《冷库设计规范》",
                "图纸目录与平面空间中未检测到冷库区域，说明中引用冷库规范疑似模板残留。",
            ),
            (
                re.compile(r"(?:GB\s*50073|洁净厂房设计规范|GB\s*50591|洁净室施工及验收规范)", re.IGNORECASE),
                profile.project_type != "medical" and "洁净" not in profile.catalog_and_room_text,
                "非医疗/洁净项目误引洁净室规范",
                "当前图纸未见洁净室/手术室空间，引用洁净室规范疑似模板残留。",
            ),
            (
                re.compile(r"(?:JGJ\s*94|建筑桩基技术规范|GB\s*50007|建筑地基基础设计规范|GB\s*55003)", re.IGNORECASE),
                True,
                "室内精装项目误引地基/桩基土建规范",
                "室内精装设计说明通常不涉及主体地基与桩基施工，引用此类土建结构规范疑似误套总工说明。",
            ),
        ]

        for ent in profile.notes_entities:
            if ent.text_info is None:
                continue
            for pat, cond, title, desc in inappropriate_checks:
                if not cond:
                    continue
                m = pat.search(ent.text_info.plain_text)
                if m:
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="warning",
                            sheet_id=ent.sheet_id,
                            title=f"不适用规范误引：{title}（{m.group(0)}）",
                            description=desc,
                            suggestion=f"请核实本项目是否确实需要 \"{m.group(0)}\"，若为套用模板残留建议删除。",
                            entities=[ent],
                            highlight_bboxes=[ent.bbox],
                            source_anchors=[SourceAnchor(label="误引规范", excerpt=ent.text_info.plain_text[:100], uid=ent.uid, bbox=ent.bbox)],
                        )
                    )

        return issues
        return issues


# ---------------------------------------------------------------------------
# 3. 条文缺失 & 多余模板残留检查
# ---------------------------------------------------------------------------

REQUIRED_CLAUSE_GROUPS: list[tuple[str, tuple[str, ...], str, str]] = [
    (
        "材料燃烧性能等级要求",
        ("燃烧性能", "A级", "B1级", "不燃材料", "难燃材料"),
        "设计说明未明确顶棚/墙面/地面装修材料的燃烧性能等级要求（GB 50222-2017）。",
        "各部位装修材料燃烧性能等级应符合《建筑内部装修设计防火规范》GB 50222-2017 及《建筑防火通用规范》GB 55037-2022 的规定：疏散走道、楼梯间、前室及重要机房顶棚/墙面采用 A 级不燃材料，其余区域按规范限值执行。",
    ),
    (
        "室内环保及有害物质限量要求",
        ("环境污染", "甲醛", "TVOC", "E0", "E1", "ENF", "环保", "50325"),
        "设计说明缺失室内装修材料环保及有害物质限量控制要求（GB 50325-2020）。",
        "所有室内装修材料（人造木板、涂料、胶粘剂、石材等）的游离甲醛、苯、TVOC 等有害物质限量须符合《民用建筑工程室内环境污染控制标准》GB 50325-2020（含2023局部修订）及国家现行环保标准，竣工后须进行室内空气质量检测验收。",
    ),
    (
        "隐蔽工程验收与成品保护要求",
        ("隐蔽工程", "隐蔽验收", "成品保护"),
        "设计说明缺失隐蔽工程验收或成品保护管理条款。",
        "吊顶龙骨、隔墙内管线、防水基层及预埋件等隐蔽工程在封闭前，须经建设、监理及设计等相关方共同验收合格并留存影像资料后方可隐蔽；面层完工区域应做好成品保护。",
    ),
]

REDUNDANT_TEMPLATE_CLAUSES: list[tuple[str, tuple[str, ...], tuple[str, ...], str]] = [
    (
        "泳池/水景防水做法",
        ("游泳池", "泳池防水", "恒温泳池"),
        ("泳池", "游泳池", "水景"),
        "说明中出现“游泳池/泳池防水”条款，但全图目录及平面房间中未见泳池空间，疑似套用模板残留。",
    ),
    (
        "大型冷库防冻胀条款",
        ("冷库地面", "防冻胀", "冷库保温", "冷库门"),
        ("冷库", "冷冻库", "冷藏库"),
        "说明中出现“冷库地面/防冻胀/冷库门”专项条款，但全图未见冷库区域，疑似套用餐饮/冷链模板残留。",
    ),
    (
        "人防工程密闭门条款",
        ("人防门", "人防密闭", "战时封堵"),
        ("人防", "战时", "防空"),
        "说明中出现“人防门/战时封堵”条款，但图纸目录与平面中未见人防区域，疑似套用土建/地下人防模板残留。",
    ),
    (
        "室外石材干挂幕墙条款",
        ("室外石材幕墙", "外墙幕墙", "抗风压", "幕墙四性试验"),
        ("幕墙", "外立面", "外墙"),
        "说明中出现“外墙幕墙/四性试验”条款，室内精装项目通常不含外墙幕墙施工，疑似多余条款。",
    ),
]


class InteriorClauseCompletenessRule(BaseRule):
    """L1-INT-002: 室内精装设计说明必含条文缺失检查与多余模板残留检查。"""

    rule_id = "L1-INT-002"
    rule_layer = "L1"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []

        profile = _detect_interior_project(ctx)
        if len(profile.notes_entities) < 2 and len(profile.all_text) < 80:
            return issues

        anchor = _first_notes_anchor(ctx, profile)
        if anchor is None:
            return issues

        txt = profile.all_text

        # A. 必含条文缺失检查
        checks = list(REQUIRED_CLAUSE_GROUPS)
        if "wet_area" in profile.scene_tags:
            checks.append(
                (
                    "湿区防水与24小时蓄水试验",
                    ("蓄水试验", "闭水试验", "防水层", "止水反坎", "涂膜防水"),
                    "项目包含卫生间/湿区，但设计说明中缺失防水做法或24小时蓄水（闭水）试验条款。",
                    "卫生间、茶水间等有水房间轻质隔墙底部须做 ≥200mm 高 C20 素混凝土止水反坎；地面及墙面防水层完工并保护后，必须进行不少于 24 小时蓄水（闭水）试验且无渗漏方可进行下道工序。",
                )
            )
        if "alteration" in profile.scene_tags:
            checks.append(
                (
                    "拆改结构安全与消防报审提示",
                    ("严禁破坏承重", "承重结构", "消防报审", "结构安全"),
                    "项目涉及墙体拆改或二次装修，但设计说明缺失严禁破坏主体承重结构或消防报审确认条款。",
                    "本工程拆改施工严禁拆改原建筑主体承重墙、梁、柱及剪力墙结构；涉及隔墙调整及天花点位变更须经原消防设计复核或消防报审合格后方可施工。",
                )
            )

        for label, keywords, desc, std_template in checks:
            if not any(k in txt for k in keywords):
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=anchor.sheet_id,
                        title=f"[{profile.project_type_label}] 设计说明缺失关键条文：{label}",
                        description=desc,
                        suggestion=f"建议在设计说明中补充以下标准条文（可直接复制使用）：\n{std_template}",
                        entities=[anchor],
                        highlight_bboxes=[anchor.bbox],
                    )
                )

        # B. 多余模板残留检查（说明写了但全图无对应空间）
        for clause_name, note_kws, room_kws, reason in REDUNDANT_TEMPLATE_CLAUSES:
            if any(rk in profile.catalog_and_room_text for rk in room_kws):
                continue
            for ent in profile.notes_entities:
                if ent.text_info is None:
                    continue
                if any(nk in ent.text_info.plain_text for nk in note_kws):
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="info",
                            sheet_id=ent.sheet_id,
                            title=f"疑似模板残留多余条文：{clause_name}",
                            description=reason,
                            suggestion="请核对本项目是否确实包含该专项内容，若无建议删除该条文以保持说明严谨。",
                            entities=[ent],
                            highlight_bboxes=[ent.bbox],
                            source_anchors=[SourceAnchor(label="疑似多余条文", excerpt=ent.text_info.plain_text[:100], uid=ent.uid, bbox=ent.bbox)],
                        )
                    )
                    break

        return issues
        return issues


# ---------------------------------------------------------------------------
# 4. 消防拆改交叉印证 & 材料耐火/燃烧性能合规校验
# ---------------------------------------------------------------------------

_TERM_CONFUSION_RE = re.compile(r"材料(?:的)?耐火等级\s*(?:为|应达到|不低于)?\s*([AB]\d?级)")
_NO_FIRE_CHANGE_RE = re.compile(r"(?:不改变|未改变|不改动|维持原).{0,12}(?:防火分区|消防设施|安全疏散|消防)")
_CRITICAL_ZONE_LOW_GRADE_RE = re.compile(
    r"(楼梯间|前室|安全出口|消防控制室|疏散走道|避难走道|地下室).{0,25}(?:顶棚|吊顶|顶面).{0,15}(B1级|B2级|难燃|木饰面|木龙骨)"
)
_GB50222_TBL_MISMATCH_RULES: list[tuple[re.Pattern[str], str, str]] = [
    (
        re.compile(r"表\s*5\.1\.1[^；。，,;\n]{0,12}(高层|地下)", re.IGNORECASE),
        "表5.1.1 与“高层/地下”建筑类别不匹配",
        "《建筑内部装修设计防火规范》GB 50222-2017 中，表5.1.1 为“单、多层民用建筑”；高层民用建筑应引用“表5.2.1”，地下民用建筑应引用“表5.3.1”。",
    ),
    (
        re.compile(r"表\s*5\.2\.1[^；。，,;\n]{0,12}(单层|多层|地下)", re.IGNORECASE),
        "表5.2.1 与“单多层/地下”建筑类别不匹配",
        "《建筑内部装修设计防火规范》GB 50222-2017 中，表5.2.1 为“高层民用建筑”；单、多层应为“表5.1.1”，地下应为“表5.3.1”。",
    ),
    (
        re.compile(r"表\s*5\.3\.1[^；。，,;\n]{0,12}(单层|多层|高层)", re.IGNORECASE),
        "表5.3.1 与“单多层/高层”建筑类别不匹配",
        "《建筑内部装修设计防火规范》GB 50222-2017 中，表5.3.1 为“地下民用建筑”；单、多层应为“表5.1.1”，高层应为“表5.2.1”。",
    ),
]

_OVERVIEW_CAT_RE = re.compile(
    r"(?:建筑分类(?:和耐火等级)?|建筑类别|工程概况|建设概况|建筑性质)[^。\n]{0,40}?"
    r"(单层公共建筑|多层公共建筑|单、?多层民用建筑|单层民用建筑|多层民用建筑|单层建筑|多层建筑|"
    r"一类高层|二类高层|高层公共建筑|高层民用建筑|超高层)"
)


class InteriorFireAndMaterialGradeRule(BaseRule):
    """L1-INT-003: 消防/防火分区改动交叉印证与材料燃烧性能合规校验。"""

    rule_id = "L1-INT-003"
    rule_layer = "L1"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        profile = _detect_interior_project(ctx)
        if not profile.notes_entities:
            return []

        issues: list[ReviewIssue] = []

        # 1. 纠偏专业术语错误：“材料耐火等级 A/B1级” -> “材料燃烧性能等级”
        for ent in profile.notes_entities:
            if ent.text_info is None:
                continue
            txt = ent.text_info.plain_text
            m_term = _TERM_CONFUSION_RE.search(txt)
            if m_term:
                wrong = m_term.group(0)
                right = wrong.replace("耐火等级", "燃烧性能等级")
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent.sheet_id,
                        title="专业术语误用：“材料耐火等级”应为“材料燃烧性能等级”",
                        description=f"建筑构件才称耐火等级（一/二级），依据 GB 50222-2017 装修材料应称为“燃烧性能等级”（原文：\"{wrong}\"）。",
                        code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第3章",
                        suggestion=f"建议将 \"{wrong}\" 修改为 \"{right}\"。",
                        entities=[ent],
                        highlight_bboxes=[ent.bbox],
                        fix_actions=ctx.make_fix_action(
                            "replace_text",
                            ent,
                            params={"old_text": wrong, "new_text": right},
                            description=f"修正术语：\"{wrong}\" -> \"{right}\"",
                        ),
                    )
                )

            # 2. 高危场所顶棚材料燃烧性能低于 A 级（GB 50222-2017 硬性底线）
            m_low = _CRITICAL_ZONE_LOW_GRADE_RE.search(txt)
            if m_low:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=ent.sheet_id,
                        title=f"疑似违反强条：[{m_low.group(1)}] 顶棚未采用 A 级不燃材料",
                        description=f"依据《建筑内部装修设计防火规范》GB 50222-2017 及《建筑防火通用规范》GB 55037-2022，{m_low.group(1)}顶棚必须采用 A 级不燃材料，不得采用 {m_low.group(2)}。",
                        code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第4/5章；《建筑防火通用规范》GB 55037-2022",
                        suggestion=f"建议明确要求 {m_low.group(1)} 顶棚（含基层龙骨与饰面）全部采用 A 级不燃材料。",
                        entities=[ent],
                        highlight_bboxes=[ent.bbox],
                    )
                )

            # 3. 声明“未改动消防/防火分区”但图纸实际包含隔墙拆改/防火门调整
            if _NO_FIRE_CHANGE_RE.search(txt) and "alteration" in profile.scene_tags:
                has_fire_door = bool(re.search(r"(?:FM|防火门|防火墙|防火卷帘)", profile.catalog_and_room_text, re.IGNORECASE))
                if has_fire_door or "拆改" in profile.catalog_and_room_text:
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="warning",
                            sheet_id=ent.sheet_id,
                            title="消防声明与图面拆改存在潜在冲突，需复核防火分区与末端点位",
                            description="说明中声明未改变原建筑防火分区或消防设施，但全图存在墙体拆改或防火门/隔墙调整，隔墙变化可能影响原有疏散距离及喷淋/烟感覆盖。",
                            code_reference="《建筑防火通用规范》GB 55037-2022；《消防设施通用规范》GB 55036-2022",
                            suggestion="建议核对拆改后新隔墙对疏散宽度、喷淋/烟感保护半径的影响，并在说明中明确“消防末端点位随新隔墙与吊顶调整并报消防复核”。",
                            entities=[ent],
                            highlight_bboxes=[ent.bbox],
                        )
                    )

            # 4. GB 50222 表号（5.1.1单多层 / 5.2.1高层 / 5.3.1地下）与建筑类别错误匹配检查
            for pat_tbl, tbl_title, tbl_desc in _GB50222_TBL_MISMATCH_RULES:
                m_tbl = pat_tbl.search(txt)
                if m_tbl:
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            sheet_id=ent.sheet_id,
                            title=f"规范表号引用错误：{tbl_title}",
                            description=f"{tbl_desc}（原文：\"{m_tbl.group(0)}\"）",
                            code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第5章",
                            suggestion="请核实本项目真实建筑类别（高层/多层/地下），修正对应表号（表5.1.1 / 表5.2.1 / 表5.3.1）及文字描述。",
                            entities=[ent],
                            highlight_bboxes=[ent.bbox],
                        )
                    )

        # 5. 以《工程概况/建设概况》中明确的建筑类别作为全文基准，核对正文与表格是否前后矛盾
        overview_cat_kind = ""  # "single_multi" | "high_rise"
        overview_cat_label = ""
        for ent in ctx.snapshot.entities:
            if ent.text_info is None:
                continue
            m_ov = _OVERVIEW_CAT_RE.search(ent.text_info.plain_text)
            if m_ov:
                raw_ov = m_ov.group(1)
                overview_cat_label = raw_ov
                overview_cat_kind = "high_rise" if "高层" in raw_ov else "single_multi"
                break

        if overview_cat_kind == "single_multi":
            # 概况明确为单/多层建筑，全文不应出现把本项目称为“高层民用建筑 / 一类建筑”的表述（排除“按规范表5.1.1...；高层按表5.2.1...”这类纯规范列举句）
            for ent in profile.notes_entities:
                if ent.text_info is None:
                    continue
                t_plain = ent.text_info.plain_text
                if "单、多层民用建筑" in t_plain and "高层民用建筑按表" in t_plain:
                    continue
                m_hr = re.search(r"(高层民用建筑|一类高层|二类高层|一类建筑)", t_plain)
                if m_hr:
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            sheet_id=ent.sheet_id,
                            title=f"与工程概况矛盾：概况为“{overview_cat_label}”，正文却写为“{m_hr.group(1)}”",
                            description=f"工程概况已明确本项目为【{overview_cat_label}】，但此处条文却表述为“{m_hr.group(1)}”，疑似套用了高层建筑项目说明模板。",
                            code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第5.1节",
                            suggestion=f"请核对本项目真实建筑类别（{overview_cat_label}），将此处错误套用的“{m_hr.group(1)}”及对应表号修改一致。",
                            entities=[ent],
                            highlight_bboxes=[ent.bbox],
                        )
                    )
        elif overview_cat_kind == "high_rise":
            for ent in ctx.snapshot.entities:
                if ent.text_info is None:
                    continue
                t_strip = ent.text_info.plain_text.strip()
                if len(t_strip) <= 45 and "多层民用建筑" in t_strip and "燃烧性能等级" in t_strip:
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="error",
                            sheet_id=ent.sheet_id,
                            title=f"与工程概况矛盾：概况为“{overview_cat_label}”，表格却套用“多层民用建筑”",
                            description=f"工程概况已明确本项目为【{overview_cat_label}】，但材料燃烧等级表格标题却写为 \"{t_strip}\"，疑似错套多层建筑表格模板。",
                            code_reference="《建筑内部装修设计防火规范》GB 50222-2017 表5.2.1",
                            suggestion="请将表格替换为《表5.2.1 高层民用建筑内部各部位装修材料的燃烧性能等级》并提高对应部位等级要求。",
                            entities=[ent],
                            highlight_bboxes=[ent.bbox],
                        )
                    )
        else:
            # 概况未明确建筑类别时，仅对短表格标题与正文声明做对比
            has_high_rise_note = any(
                ent.text_info
                and ("高层民用建筑" in ent.text_info.plain_text or "一类建筑" in ent.text_info.plain_text)
                and not ("单、多层民用建筑" in ent.text_info.plain_text and "高层民用建筑按表" in ent.text_info.plain_text)
                for ent in profile.notes_entities
            )
            if has_high_rise_note:
                for ent in ctx.snapshot.entities:
                    if ent.text_info is None:
                        continue
                    t_strip = ent.text_info.plain_text.strip()
                    if len(t_strip) <= 45 and "多层民用建筑" in t_strip and "燃烧性能等级" in t_strip:
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="error",
                                sheet_id=ent.sheet_id,
                                title="图文前后矛盾：说明写“高层民用建筑”，表格却套用“多层民用建筑”",
                                description=f"设计说明正文注明本项目按“高层民用建筑”控制，但表格标题却写为 \"{t_strip}\"，疑似错套多层建筑表格模板。",
                                code_reference="《建筑内部装修设计防火规范》GB 50222-2017 表5.2.1",
                                suggestion="请确认项目属于高层还是多层民用建筑，若为高层民用建筑应替换为《表5.2.1 高层民用建筑内部各部位装修材料的燃烧性能等级》。",
                                entities=[ent],
                                highlight_bboxes=[ent.bbox],
                            )
                        )

        return issues
        return issues


# ---------------------------------------------------------------------------
# 5. 装修构造做法合理性审查（L2-INT-CONST）
# ---------------------------------------------------------------------------

_BAD_THICKNESS_CONCRETE_RE = re.compile(r"([1-9])\s*mm\s*厚?.{0,8}(?:细石混凝土|素混凝土|混凝土垫层)")
_BAD_THICKNESS_TILE_MORTAR_RE = re.compile(r"([1-4])\s*mm\s*厚?.{0,8}(?:水泥砂浆|干硬性砂浆).{0,10}(?:石材|大理石|花岗岩|地砖)")


class InteriorConstructionDetailRule(BaseRule):
    """L2-INT-CONST: 室内精装构造做法（防水反坎/潮湿吊顶选材/找平厚度常识）审查。"""

    rule_id = "L2-INT-CONST"
    rule_layer = "L2"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []
        for ent in ctx.snapshot.entities:
            if ent.text_info is None:
                continue
            txt = ent.text_info.plain_text.strip()
            if len(txt) < 6:
                continue

            # 1. 卫生间/潮湿区吊顶错用普通纸面石膏板
            if any(w in txt for w in ("卫生间", "洗手间", "浴室", "淋浴区", "泳池")) and "普通纸面石膏板" in txt:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=ent.sheet_id,
                        title="构造选材错误：潮湿区吊顶不应采用普通纸面石膏板",
                        description=f"潮湿区域直接采用普通纸面石膏板极易吸潮变形发霉（原文：\"{txt[:60]}\"）。",
                        suggestion="建议将潮湿区吊顶基层面材替换为耐水/防潮石膏板、硅酸钙板或铝扣板。",
                        entities=[ent],
                        highlight_bboxes=[ent.bbox],
                        fix_actions=ctx.make_fix_action(
                            "replace_text",
                            ent,
                            params={"old_text": "普通纸面石膏板", "new_text": "防潮纸面石膏板"},
                            description="将 \"普通纸面石膏板\" 替换为 \"防潮纸面石膏板\"",
                        ),
                    )
                )

            # 2. 细石混凝土垫层厚度过薄（<10mm 违背施工常识）
            m_conc = _BAD_THICKNESS_CONCRETE_RE.search(txt)
            if m_conc:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent.sheet_id,
                        title=f"构造参数异常：{m_conc.group(0)} 厚度过薄",
                        description=f"细石混凝土垫层一般不小于 30~40mm，原文标注 \"{m_conc.group(0)}\" 违背施工工艺常识。",
                        suggestion="请核对构造厚度是否为笔误（如 30mm / 40mm），或应改为聚合物砂浆找平层。",
                        entities=[ent],
                        highlight_bboxes=[ent.bbox],
                    )
                )

            # 3. 湿贴石材/地砖砂浆找平厚度过薄（<5mm）
            m_mor = _BAD_THICKNESS_TILE_MORTAR_RE.search(txt)
            if m_mor:
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent.sheet_id,
                        title=f"构造参数异常：{m_mor.group(0)} 粘结砂浆厚度过薄",
                        description=f"普通水泥砂浆湿贴石材/地砖一般需 20~30mm（薄贴专用瓷砖胶通常 ≥5~8mm），原文 \"{m_mor.group(0)}\" 易造成空鼓。",
                        suggestion="请核对粘结层材料与厚度（若为薄贴工艺请明确写明采用瓷砖粘结剂）。",
                        entities=[ent],
                        highlight_bboxes=[ent.bbox],
                    )
                )

        return issues


# ---------------------------------------------------------------------------
# 6. 材料表：材料名称与燃烧性能等级一致性校验（L2-MAT-GRADE）
# ---------------------------------------------------------------------------

_GRADE_CELL_RE = re.compile(r"^(A|A1|A2|B1|B2|B3|B|C|D)\s*(?:级)?$", re.IGNORECASE)
_INORGANIC_A_GRADE_MAT_RE = re.compile(
    r"(?:大理石|花岗岩|芝麻灰|黑白根|爵士白|鱼肚白|洞石|文化石|人造石|石英石|微晶石|岩板|水磨石|"
    r"瓷砖|地砖|墙砖|抛光砖|通体砖|马赛克|陶土板|玻化砖|"
    r"不锈钢|铝合金|铝板|铝单板|铝扣板|铝方通|镀锌钢|铜板|金属|"
    r"钢化玻璃|超白玻璃|夹胶玻璃|烤漆玻璃|背漆玻璃|玉砂玻璃|长虹玻璃|玻璃|银镜|镜面|"
    r"纸面石膏板|耐水石膏板|防潮石膏板|硅酸钙板|水泥纤维板|玻镁板|轻钢龙骨|无机涂料|矿棉|泡沫玻璃)"
)
_COLOR_SIZE_PREFIX_RE = re.compile(
    r"^(?:[\d\.]+(?:mm|cm|厚|\+|×|\*)+|深灰色|浅灰色|浅蓝色|深蓝色|米黄色|米白色|"
    r"白色|黑色|灰色|蓝色|红色|黄色|绿色|银色|金色|香槟色|古铜色|超白|哑光|亮光|镜面|防滑|防水)+"
)
_GRADE_RANK = {"A": 4, "A1": 4, "A2": 4, "B1": 3, "B2": 2, "B3": 1, "B": 1, "C": 0, "D": 0}
_NAME_EMBEDDED_GRADE_RE = re.compile(r"(A1|A2|A|B1|B2|B3)\s*级", re.IGNORECASE)
_LOC_CEILING_RE = re.compile(r"(?:顶棚|天花|吊顶|顶面|裸顶)")
_LOC_WALL_RE = re.compile(r"(?:墙面|柱面|隔断)")
_LOC_FLOOR_RE = re.compile(r"(?:地面|地坪|地板|踏步)")
_LOC_STRICT_A_ZONE_RE = re.compile(r"(?:楼梯间|前室|安全出口|消防控制室|避难走道|设备机房)")
_HZ_PART_HDR_RE = re.compile(r"^(顶棚|顶面|天花|墙面|地面|隔断|固定家具|装饰织物|窗帘|帷幕|其他材料|其他装修装饰材料)$")
_COMBUSTIBLE_NOT_A_RE = re.compile(
    r"(?:实木|木饰面|科技木|多层板|胶合板|密度板|纤维板|刨花板|欧松板|细木工板|木地板|强化地板|"
    r"地毯|墙布|壁纸|壁布|皮革|硬包|软包|布艺|海绵|亚克力|有机玻璃|PVC)"
)
_COMBUSTIBLE_EXCLUDE_A_RE = re.compile(r"(?:木纹铝|仿木纹|木纹砖|木纹石|无机|A级)")
_MAT_CODE_PREFIX_RE = re.compile(r"^[A-Z]{1,4}[-－]?\d{1,3}[A-Za-z]?$")

_HDR_CODE_RE = re.compile(r"^(?:材料编号|物料编号|饰面编号|图例编号|编号|代号|NO\.?|CODE)$", re.IGNORECASE)
_HDR_NAME_RE = re.compile(r"^(?:材料名称|物料名称|材质名称|材料及做法|品名|名称|材质|主材|DESCRIPTION)$", re.IGNORECASE)
_HDR_GRADE_RE = re.compile(r"(?:燃烧性能等级|燃烧性能|燃烧等级|防火等级|耐火等级|燃烧级别|FIRE\s*RATING)", re.IGNORECASE)
_HDR_LOC_RE = re.compile(r"(?:使用部位|应用部位|使用空间|适用空间|使用区域|适用区域|使用位置|部位|位置|空间|区域|POSITION|LOCATION)", re.IGNORECASE)
_HDR_OTHER_RE = re.compile(r"^(?:种类|分类|类别|规格|尺寸|颜色|色号|品牌|厂家|补充说明|说明|备注|品类代码|厚度|REMARK|NOTE|SPEC|COLOR)$", re.IGNORECASE)
_CATEGORY_LINE_RE = re.compile(r"^(?:[\u4e00-\u9fa5]{2,8}(?:部分|类))$")


class MaterialCombustionGradeRule(BaseRule):
    """L2-MAT-GRADE: 支持多并排表格、表头列动态映射的材料名称与燃烧性能等级一致性校验。"""

    rule_id = "L2-MAT-GRADE"
    rule_layer = "L2"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        text_ents = [
            e for e in ctx.snapshot.entities
            if e.text_info is not None and e.text_info.plain_text.strip()
        ]
        if not text_ents:
            return []

        # 提取短文本单元格：(cy, cx, x0, x1, h, ent, txt)
        cells: list[tuple[float, float, float, float, float, DrawingEntity, str]] = []
        for ent in text_ents:
            txt = ent.text_info.plain_text.strip()  # type: ignore[union-attr]
            if len(txt) > 50:
                continue
            cx = (ent.bbox[0] + ent.bbox[2]) * 0.5
            cy = (ent.bbox[1] + ent.bbox[3]) * 0.5
            h = max(ent.text_info.height if ent.text_info else 3.0, 1.5)  # type: ignore[union-attr]
            cells.append((cy, cx, ent.bbox[0], ent.bbox[2], h, ent, txt))

        # 第一步：识别各独立表格的表头（通过“材料编号”或“燃烧性能等级”表头锚点区分表1/表2等并排表格）
        tables = self._detect_tables(cells)
        issues: list[ReviewIssue] = []
        seen_uids: set[str] = set()

        # 横向“各部位装修材料燃烧性能等级”汇总表检查，并提取各部位最低要求供下文材料表交叉比对
        part_requirements = self._evaluate_horizontal_part_tables(ctx, cells, seen_uids, issues)

        if tables:
            for tbl in tables:
                issues.extend(self._evaluate_single_table(ctx, tbl, cells, seen_uids, part_requirements))
        return issues

        # 兜底：若完全未找到表头文字，则按紧邻水平距离约束（最大水平跨度限制）单行匹配，防止跨表串行
        return issues + self._evaluate_fallback(ctx, cells, seen_uids, part_requirements)

    @staticmethod
    def _detect_tables(
        cells: list[tuple[float, float, float, float, float, DrawingEntity, str]]
    ) -> list[dict]:
        """将同一水平行上的表头列聚合为独立表格，并计算互不重叠的水平边界 [x_min, x_max]。"""
        grade_hdrs = [c for c in cells if _HDR_GRADE_RE.search(c[6])]
        if not grade_hdrs:
            return []

        raw_tables: list[dict] = []
        for gy, gx, gx0, gx1, gh, g_ent, _ in grade_hdrs:
            row_tol = max(gh * 2.5, 6.0)
            same_row = [
                c for c in cells
                if c[5].layout_name == g_ent.layout_name and abs(c[0] - gy) <= row_tol
            ]
            # 以燃烧等级表头为中心，只在相邻两张表之间寻找同行表头（遇到另一个燃烧等级表头或另一张表的起始列则截断）
            other_gx = [oc[1] for oc in grade_hdrs if oc[5].uid != g_ent.uid and oc[5].layout_name == g_ent.layout_name and abs(oc[0] - gy) <= row_tol]
            left_limit = max([ox for ox in other_gx if ox < gx], default=-1e12)
            right_limit = min([ox for ox in other_gx if ox > gx], default=1e12)

            col_anchors: list[tuple[float, str]] = [(gx, "grade")]
            code_x: float | None = None
            name_x: float | None = None
            loc_x: float | None = None
            min_x = gx0
            max_x = gx1

            # 仅按相对字高限制单表最大水平跨度（不依赖绝对像素，适配 1:1 / 1:100 任意比例图纸）
            max_span = max(gh * 320.0, 400.0)
            # 先按 X 排序同行表头，若左侧或右侧出现另一张表的起始列（如第2个“种类”或“编号”），则截断在它之前
            same_row_sorted = sorted(same_row, key=lambda c: c[1])
            seen_left_code = False
            seen_right_other = False
            # 向左扫描表头
            for _cy, cx, x0, x1, _h, _e, txt in reversed(same_row_sorted):
                if cx >= gx or cx <= left_limit or (gx - cx) > max_span:
                    continue
                if seen_left_code and (_HDR_CODE_RE.search(txt) or "种类" in txt):
                    left_limit = max(left_limit, cx + 1.0)
                    break
                if _HDR_CODE_RE.search(txt):
                    code_x = cx
                    seen_left_code = True
                    col_anchors.append((cx, "code"))
                    min_x = min(min_x, x0)
                elif _HDR_NAME_RE.search(txt):
                    name_x = cx
                    col_anchors.append((cx, "name"))
                    min_x = min(min_x, x0)
                elif _HDR_LOC_RE.search(txt):
                    loc_x = cx
                    col_anchors.append((cx, "loc"))
                    min_x = min(min_x, x0)
                elif _HDR_OTHER_RE.search(txt):
                    col_anchors.append((cx, "other"))
                    min_x = min(min_x, x0)

            # 向右扫描表头（如右侧的 位置/补充说明/备注）
            for _cy, cx, x0, x1, _h, _e, txt in same_row_sorted:
                if cx <= gx or cx >= right_limit or (cx - gx) > max_span:
                    continue
                if _HDR_CODE_RE.search(txt) or "种类" in txt:
                    right_limit = min(right_limit, cx - 1.0)
                    break
                if _HDR_LOC_RE.search(txt):
                    loc_x = cx
                    col_anchors.append((cx, "loc"))
                    max_x = max(max_x, x1)
                elif _HDR_NAME_RE.search(txt):
                    name_x = cx
                    col_anchors.append((cx, "name"))
                    max_x = max(max_x, x1)
                elif _HDR_OTHER_RE.search(txt) or "备注" in txt or "说明" in txt or "规格" in txt:
                    col_anchors.append((cx, "other"))
                    max_x = max(max_x, x1)
                    seen_right_other = True
                elif seen_right_other:
                    break

            if name_x is None and code_x is None:
                continue

            col_anchors.sort(key=lambda a: a[0])
            raw_tables.append({
                "layout": g_ent.layout_name,
                "header_y": gy,
                "header_h": gh,
                "grade_x": gx,
                "code_x": code_x,
                "name_x": name_x,
                "loc_x": loc_x,
                "col_anchors": col_anchors,
                "x_min": max(left_limit, min_x - gh * 12.0),
                "x_max": min(right_limit, max_x + gh * 18.0),
            })

        if not raw_tables:
            return []

        # 对同一 layout 下的并排表格，用相邻表的中点做严格水平分界，彻底杜绝串表
        raw_tables.sort(key=lambda t: (t["layout"], t["grade_x"]))
        for i in range(len(raw_tables) - 1):
            t1 = raw_tables[i]
            t2 = raw_tables[i + 1]
            if t1["layout"] == t2["layout"] and abs(t1["header_y"] - t2["header_y"]) <= max(t1["header_h"] * 10.0, 30.0):
                t1_right_anchor = t1["col_anchors"][-1][0]
                t2_left_anchor = t2["col_anchors"][0][0]
                split_x = (t1_right_anchor + t2_left_anchor) * 0.5
                t1["x_max"] = min(t1["x_max"], split_x)
                t2["x_min"] = max(t2["x_min"], split_x)

        return raw_tables

    def _evaluate_single_table(
        self,
        ctx: RuleContext,
        tbl: dict,
        cells: list[tuple[float, float, float, float, float, DrawingEntity, str]],
        seen_uids: set[str],
        part_requirements: dict[str, str],
    ) -> list[ReviewIssue]:
        layout = tbl["layout"]
        hy = tbl["header_y"]
        x_min = tbl["x_min"]
        x_max = tbl["x_max"]

        # 仅收集属于当前表格水平区间且在表头下方的单元格，自上而下按 Y 降序排列
        tbl_cells = [
            c for c in cells
            if c[5].layout_name == layout and x_min <= c[1] <= x_max and c[0] < hy - tbl["header_h"] * 0.5
        ]
        if not tbl_cells:
            return []

        tbl_cells.sort(key=lambda c: (-c[0], c[1]))

        # 按 Y 聚成表格行
        rows: list[list[tuple[float, float, float, float, float, DrawingEntity, str]]] = []
        for c in tbl_cells:
            if not rows or abs(c[0] - rows[-1][0][0]) > max(c[4] * 1.5, 3.5):
                rows.append([c])
            else:
                rows[-1].append(c)

        issues: list[ReviewIssue] = []
        current_category = ""
        col_anchors: list[tuple[float, str]] = tbl["col_anchors"]
        family_records: dict[str, list[tuple[str, str, str, DrawingEntity, str]]] = {}

        for row in rows:
            row.sort(key=lambda c: c[1])
            # 检测是否为表内分组标题行（如 “石材部分”、“布艺类”）
            if len(row) == 1 and _CATEGORY_LINE_RE.match(row[0][6]):
                current_category = row[0][6]
                continue

            # 按“最近表头列”动态归属每个单元格到对应语义列，彻底摆脱列宽和列序限制
            assigned: dict[str, list[tuple[float, float, float, float, float, DrawingEntity, str]]] = {}
            for c in row:
                nearest_col = min(col_anchors, key=lambda a: abs(c[1] - a[0]))[1]
                assigned.setdefault(nearest_col, []).append(c)

            grade_candidates = [c for c in assigned.get("grade", []) if _GRADE_CELL_RE.match(c[6])]
            if not grade_candidates:
                continue

            g_cell = grade_candidates[0]
            g_ent = g_cell[5]
            g_txt = g_cell[6]
            if g_ent.uid in seen_uids:
                continue

            code_str = ""
            for c in assigned.get("code", []):
                if _MAT_CODE_PREFIX_RE.match(c[6]):
                    code_str = c[6]
                    break

            mat_name = ""
            name_cells = assigned.get("name", [])
            if name_cells:
                mat_name = name_cells[0][6]

            if not mat_name or len(mat_name) > 28 or "。" in mat_name:
                continue

            loc_str = " ".join(c[6] for c in assigned.get("loc", []))

            # 收集左侧种类列作为分组补充（如本表第一列写“涂料类”“镜面类”“木制品类”）
            for c in assigned.get("other", []):
                if c[1] < g_cell[1] and _CATEGORY_LINE_RE.match(c[6]):
                    current_category = c[6]
                    break

            # 收集同类材质族（剥离颜色/厚度前缀，如 "白色防水乳胶漆" -> "防水乳胶漆"）
            norm_family = _COLOR_SIZE_PREFIX_RE.sub("", re.sub(r"\s+", "", mat_name)).strip()
            if len(norm_family) >= 3:
                m_g = _GRADE_CELL_RE.match(g_txt)
                if m_g:
                    family_records.setdefault(norm_family, []).append(
                        (m_g.group(1).upper(), g_txt, f"{code_str} {mat_name}".strip(), g_ent, current_category)
                    )

            self._check_grade_match(ctx, g_ent, g_txt, code_str, mat_name, current_category, loc_str, part_requirements, seen_uids, issues)

        # 同表同类材料内部矛盾检测：仅在存在严格唯一多数（>=2条且无平票）时才以多数派为基准，避免平票反指正确项
        for fam, recs in family_records.items():
            distinct_grades = sorted(set(r[0] for r in recs))
            if len(distinct_grades) <= 1 or len(recs) < 3:
                continue
            counts: dict[str, int] = {}
            for r in recs:
                counts[r[0]] = counts.get(r[0], 0) + 1
            ranked = sorted(counts.items(), key=lambda kv: (-kv[1], kv[0]))
            majority_grade, maj_cnt = ranked[0]
            second_cnt = ranked[1][1]
            if maj_cnt < 2 or maj_cnt == second_cnt:
                continue
            for gr, g_txt, disp, g_ent, cat in recs:
                if gr == majority_grade or g_ent.uid in seen_uids:
                    continue
                seen_uids.add(g_ent.uid)
                cat_prefix = f"[{cat}] " if cat else ""
                new_grade_text = majority_grade + ("级" if "级" in g_txt else "")
                issues.append(
                    ctx.build_issue(
                        rule_id="L2-MAT-GRADE",
                        rule_layer="L2",
                        discipline="interior",
                        default_severity="warning",
                        sheet_id=g_ent.sheet_id,
                        title=f"同类材料燃烧等级不一致：{cat_prefix}[{disp}] 标为 {g_txt}（同表同类多为 {majority_grade}）",
                        description=f"同一材料表中 \"{fam}\" 类材料存在不同燃烧性能等级（{', '.join(distinct_grades)}），其中 [{disp}] 标为 {g_txt}，与同表其余多数条目（{majority_grade}）不一致。",
                        code_reference="《建筑内部装修设计防火规范》GB 50222-2017",
                        suggestion=f"请核对 [{disp}] 的燃烧性能等级是否录入错误；若确认同其余条目一致，可一键修正为 \"{new_grade_text}\"。",
                        entities=[g_ent],
                        highlight_bboxes=[g_ent.bbox],
                        source_anchors=[
                            SourceAnchor(label="同类材料对比", excerpt=f"{cat_prefix}{disp} -> {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                        ],
                        fix_actions=ctx.make_fix_action(
                            "replace_text",
                            g_ent,
                            params={"old_text": g_txt, "new_text": new_grade_text},
                            description=f"将 [{disp}] 燃烧等级 \"{g_txt}\" 同步修正为 \"{new_grade_text}\"",
                        ),
                    )
                )

        return issues

    def _evaluate_horizontal_part_tables(
        self,
        ctx: RuleContext,
        cells: list[tuple[float, float, float, float, float, DrawingEntity, str]],
        seen_uids: set[str],
        issues: list[ReviewIssue],
    ) -> dict[str, str]:
        """校验“各部位装修材料的燃烧性能等级”横表（二维列区间 + 行语义），并返回各部位基准要求。"""
        part_hdrs: list[tuple[float, float, float, float, float, DrawingEntity, str]] = []
        for cy, cx, x0, x1, h, ent, txt in cells:
            norm = re.sub(r"[\s\u3000]+", "", txt)
            if _HZ_PART_HDR_RE.match(norm):
                part_hdrs.append((cy, cx, x0, x1, h, ent, norm))

        part_reqs: dict[str, str] = {}
        if len(part_hdrs) < 3:
            return part_reqs

        # 1. 按 layout + Y 聚类为独立的横向表头行，避免多张横表或不同高度文字混在一起
        part_hdrs.sort(key=lambda item: (item[5].layout_name, -item[0], item[1]))
        hdr_groups: list[list[tuple[float, float, float, float, float, DrawingEntity, str]]] = []
        for item in part_hdrs:
            cy, cx, _x0, _x1, h, ent, _pn = item
            placed = False
            for grp in hdr_groups:
                ref_y, _, _, _, ref_h, ref_ent, _ = grp[0]
                if ref_ent.layout_name == ent.layout_name and abs(cy - ref_y) <= max(max(h, ref_h) * 2.5, 6.0):
                    grp.append(item)
                    placed = True
                    break
            if not placed:
                hdr_groups.append([item])

        for grp in hdr_groups:
            # 同一行至少有 3 个不同部位列才视为横向部位等级表
            distinct_parts = {item[6] for item in grp}
            if len(distinct_parts) < 3:
                continue

            grp.sort(key=lambda item: item[1])  # 按 X 从左到右
            hdr_y = sum(item[0] for item in grp) / len(grp)
            hdr_h = max(item[4] for item in grp)
            layout_name = grp[0][5].layout_name

            # 计算相邻列中点作为严格不重叠的列 X 区间 [col_x0, col_x1]，杜绝跨列串台
            gaps = [grp[i + 1][1] - grp[i][1] for i in range(len(grp) - 1) if grp[i + 1][1] - grp[i][1] > 0.1]
            min_gap = min(gaps) if gaps else max(hdr_h * 4.0, 12.0)

            col_defs: list[tuple[float, float, float, str, str]] = []  # (col_x0, col_x1, col_cx, part_name, canonical_part)
            for idx, (_cy, cx, x0, x1, _h, _ent, p_name) in enumerate(grp):
                c_left = (grp[idx - 1][1] + cx) * 0.5 if idx > 0 else min(x0, cx - min_gap * 0.55)
                c_right = (cx + grp[idx + 1][1]) * 0.5 if idx < len(grp) - 1 else max(x1, cx + min_gap * 0.55)
                canon = "顶棚" if p_name in ("顶棚", "顶面", "天花") else p_name
                col_defs.append((c_left, c_right, cx, p_name, canon))

            table_x_left = col_defs[0][0]
            table_x_right = col_defs[-1][1]

            # 2. 精确提取表头上方最近的表格标题（优先匹配“表5.1.1 / 表5.2.1 / 表5.3.1”）
            title_candidates: list[tuple[int, float, str]] = []
            for cy, cx, _bx0, _bx1, _h, ent, txt in cells:
                if ent.layout_name != layout_name:
                    continue
                dy = cy - hdr_y
                if 0 < dy <= max(hdr_h * 16.0, 65.0) and ("燃烧性能等级" in txt or re.search(r"表\s*[456]\.\d+\.\d+", txt)):
                    prio = 0 if re.search(r"表\s*[456]\.\d+\.\d+", txt) else 1
                    title_candidates.append((prio, dy, txt))
            title_hint = "民用建筑"
            if title_candidates:
                title_candidates.sort(key=lambda t: (t[0], t[1]))
                title_hint = title_candidates[0][2]

            is_high_rise_tbl = "高层" in title_hint or "5.2.1" in title_hint
            is_underground_tbl = "地下" in title_hint or "5.3.1" in title_hint

            # 3. 收集表头下方属于本表的所有单元格，按 Y 聚类成行
            row_tol = max(hdr_h * 1.8, 4.0)
            max_scan_dy = max(hdr_h * 45.0, 180.0)
            body_cells: list[tuple[float, float, DrawingEntity, str]] = []
            for cy, cx, _bx0, _bx1, _h, ent, txt in cells:
                if ent.layout_name != layout_name:
                    continue
                dy = hdr_y - cy
                if not (0 < dy <= max_scan_dy):
                    continue
                # 水平范围：左侧行描述区（最多向左延伸 8 倍列距）到最右列边界
                if cx < table_x_left - min_gap * 10.0 or cx > table_x_right:
                    continue
                # 排除明显属于表外长段落的文本
                if len(txt) > 40 and "。" in txt:
                    continue
                body_cells.append((cy, cx, ent, txt))

            if not body_cells:
                continue

            body_cells.sort(key=lambda item: (-item[0], item[1]))
            rows: list[list[tuple[float, float, DrawingEntity, str]]] = []
            for item in body_cells:
                if not rows or abs(rows[-1][0][0] - item[0]) > row_tol:
                    # 若相邻两行垂直空白过大，说明已离开当前表格进入下一个区域，停止继续收集
                    if rows and (rows[-1][0][0] - item[0]) > max(hdr_h * 10.0, 35.0):
                        break
                    rows.append([item])
                else:
                    rows[-1].append(item)

            prev_place_desc = ""
            for row_items in rows:
                # 收集该行左侧描述文本（如“15 办公场所 设置送回风道（管）的集中空气调节系统” / “其他”）
                desc_parts = [
                    txt for _ry, rx, _ent, txt in sorted(row_items, key=lambda x: x[1])
                    if rx < table_x_left
                ]
                row_desc_raw = " ".join(desc_parts).strip()
                if row_desc_raw and not any(k in row_desc_raw for k in ("其他", "－", "-", "—")) and len(row_desc_raw) >= 2:
                    prev_place_desc = row_desc_raw
                row_desc = f"{prev_place_desc} {row_desc_raw}".strip() if row_desc_raw in ("其他", "其它") and prev_place_desc else row_desc_raw

                # 将本行等级单元格严格映射到对应列（按 [col_x0, col_x1] + 最近中心）
                row_cols_matched = 0
                for _ry, rx, g_ent, g_txt in row_items:
                    if rx < table_x_left or rx > table_x_right:
                        continue
                    clean_txt = re.sub(r"[\s\u3000]+", "", g_txt)
                    m_g = _GRADE_CELL_RE.match(clean_txt)
                    if not m_g:
                        continue

                    matched_col: tuple[float, float, float, str, str] | None = None
                    for c_def in col_defs:
                        if c_def[0] <= rx <= c_def[1]:
                            matched_col = c_def
                            break
                    if matched_col is None:
                        continue

                    row_cols_matched += 1
                    _, _, _, part_name, canonical_part = matched_col
                    actual_g = m_g.group(1).upper()

                    if canonical_part in ("顶棚", "墙面", "地面", "隔断"):
                        if canonical_part not in part_reqs or _GRADE_RANK.get(actual_g, 0) > _GRADE_RANK.get(part_reqs[canonical_part], 0):
                            part_reqs[canonical_part] = actual_g

                    if g_ent.uid in seen_uids:
                        continue

                    is_strict_ac_row = any(k in row_desc_raw for k in ("送回风道", "集中空气调节", "集中空调", "无窗", "消防控制", "楼梯间"))
                    is_other_relaxed_row = ("其他" in row_desc_raw or "其它" in row_desc_raw) and not is_strict_ac_row
                    row_label = f"（{row_desc_raw}）" if row_desc_raw else ""

                    # 1) 非法/残缺等级（如小写 "b"、缺少数字的 "B"、"C"）或小写标准等级（a, b1, b2）
                    if actual_g in ("B", "C", "D") or clean_txt in ("a", "b", "b1", "b2", "b3"):
                        is_illegal = actual_g in ("B", "C", "D")
                        if is_illegal:
                            if canonical_part == "顶棚" and (is_strict_ac_row or is_high_rise_tbl or is_underground_tbl):
                                target_g = "A"
                            else:
                                target_g = "B1"
                        else:
                            target_g = actual_g
                        new_grade = target_g + ("级" if "级" in g_txt else "")
                        seen_uids.add(g_ent.uid)
                        issues.append(
                            ctx.build_issue(
                                rule_id="L2-MAT-GRADE",
                                rule_layer="L2",
                                discipline="interior",
                                default_severity="error" if (is_illegal or canonical_part == "顶棚") else "warning",
                                sheet_id=g_ent.sheet_id,
                                title=f"燃烧等级标注不规范/有误：[{part_name}]{row_label} 标为 \"{g_txt}\"（应为 {target_g} 级）"
                                if is_illegal
                                else f"燃烧等级大小写不规范：[{part_name}]{row_label} 标为 \"{g_txt}\"（应大写为 {target_g}）",
                                description=f"在《{title_hint}》{row_label}中，[{part_name}] 填写为 \"{g_txt}\"。依据 GB 50222-2017，装修材料燃烧性能等级仅允许规范大写编号 A、B1、B2、B3，不得简写或误写为 \"{g_txt}\"。",
                                code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第3章",
                                suggestion=f"建议将 [{part_name}] 的燃烧性能等级修正为 \"{new_grade}\"。",
                                entities=[g_ent],
                                highlight_bboxes=[g_ent.bbox],
                                source_anchors=[
                                    SourceAnchor(label="部位燃烧等级表", excerpt=f"{title_hint} {row_label} -> {part_name}: {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                                ],
                                fix_actions=ctx.make_fix_action(
                                    "replace_text",
                                    g_ent,
                                    params={"old_text": g_txt, "new_text": new_grade},
                                    description=f"将 [{part_name}] \"{g_txt}\" 修正为 \"{new_grade}\"",
                                ),
                            )
                        )
                        continue

                    # 2) 按行性质与规范表5.1.1/5.2.1/5.3.1底线核查（“其他”/“其他公共场所”允许顶棚B1、地面B2，不误报）
                    if canonical_part not in ("顶棚", "墙面", "地面", "隔断"):
                        continue

                    expected_min: str | None = None
                    sev = "warning"
                    if is_high_rise_tbl or is_underground_tbl:
                        if canonical_part == "顶棚" and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["A"]:
                            expected_min = "A"
                            sev = "error"
                        elif canonical_part in ("墙面", "地面", "隔断") and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["B1"]:
                            expected_min = "B1"
                            sev = "error" if canonical_part in ("墙面", "隔断") else "warning"
                    elif is_strict_ac_row:
                        if canonical_part == "顶棚" and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["A"]:
                            expected_min = "A"
                            sev = "error"
                        elif canonical_part in ("墙面", "地面", "隔断") and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["B1"]:
                            expected_min = "B1"
                            sev = "error"
                    elif is_other_relaxed_row:
                        # 表5.1.1“其他”及“其他公共场所”：顶棚>=B1、墙面>=B1、地面>=B2、隔断>=B2
                        if canonical_part in ("顶棚", "墙面") and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["B1"]:
                            expected_min = "B1"
                            sev = "error"
                        elif canonical_part in ("地面", "隔断") and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["B2"]:
                            expected_min = "B2"
                            sev = "warning"
                    else:
                        # 未标明行条件的通用摘要行：仅作常规底线校验
                        if canonical_part == "顶棚" and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["A"]:
                            expected_min = "A"
                            sev = "warning"
                        elif canonical_part in ("墙面", "隔断") and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["B1"]:
                            expected_min = "B1"
                            sev = "error"
                        elif canonical_part == "地面" and _GRADE_RANK.get(actual_g, 0) < _GRADE_RANK["B2"]:
                            expected_min = "B2"
                            sev = "warning"

                    if expected_min is not None:
                        seen_uids.add(g_ent.uid)
                        new_grade = expected_min + ("级" if "级" in g_txt else "")
                        issues.append(
                            ctx.build_issue(
                                rule_id="L2-MAT-GRADE",
                                rule_layer="L2",
                                discipline="interior",
                                default_severity=sev,
                                sheet_id=g_ent.sheet_id,
                                title=f"各部位燃烧等级表偏低：[{part_name}]{row_label} 标为 {g_txt}（应不低于 {expected_min} 级）",
                                description=f"在《{title_hint}》{row_label}中，[{part_name}] 燃烧性能等级标注为 \"{g_txt}\"，低于 GB 50222-2017 对该行对应条件 [{part_name}] 不低于 {expected_min} 级的规范要求。",
                                code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第5章；《建筑防火通用规范》GB 55037-2022",
                                suggestion=f"请核对项目建筑性质与喷淋报警配置；建议将 [{part_name}] 修正为 \"{new_grade}\"。",
                                entities=[g_ent],
                                highlight_bboxes=[g_ent.bbox],
                                source_anchors=[
                                    SourceAnchor(label="部位燃烧等级表", excerpt=f"{title_hint} {row_label} -> {part_name}: {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                                ],
                                fix_actions=ctx.make_fix_action(
                                    "replace_text",
                                    g_ent,
                                    params={"old_text": g_txt, "new_text": new_grade},
                                    description=f"将汇总表 [{part_name}] 等级 \"{g_txt}\" 修正为 \"{new_grade}\"",
                                ),
                            )
                        )

        return part_reqs

    def _evaluate_fallback(
        self,
        ctx: RuleContext,
        cells: list[tuple[float, float, float, float, float, DrawingEntity, str]],
        seen_uids: set[str],
        part_requirements: dict[str, str],
    ) -> list[ReviewIssue]:
        grade_cells = [c for c in cells if _GRADE_CELL_RE.match(c[6])]
        issues: list[ReviewIssue] = []
        for gy, gx, _x0, _x1, gh, g_ent, g_txt in grade_cells:
            if g_ent.uid in seen_uids:
                continue
            row_tol = max(gh * 1.6, 4.0)
            # 限制水平距离不超过 60*gh，且只取短主材名称单元格（排除构造做法明细/长句）
            row_items = [
                (cx, ent, txt)
                for cy, cx, _bx0, _bx1, _h, ent, txt in cells
                if ent.layout_name == g_ent.layout_name
                and ent.uid != g_ent.uid
                and abs(cy - gy) <= row_tol
                and 0 < (gx - cx) <= max(gh * 60.0, 160.0)
                and len(txt) <= 24
                and "。" not in txt
                and not re.match(r"^\s*\d+[、.]", txt)
            ]
            if not row_items or len(row_items) > 4:
                continue
            row_items.sort(key=lambda x: x[0])
            code_str = ""
            mat_name = ""
            for _cx, _ent, txt in row_items:
                if not code_str and _MAT_CODE_PREFIX_RE.match(txt):
                    code_str = txt
                elif len(txt) >= 2 and not _MAT_CODE_PREFIX_RE.match(txt):
                    mat_name = txt  # 取主材名称列，不拼接多列做法
                    if code_str:
                        break
            if not mat_name:
                continue
            self._check_grade_match(ctx, g_ent, g_txt, code_str, mat_name, "", "", part_requirements, seen_uids, issues)
        return issues

    @staticmethod
    def _check_grade_match(
        ctx: RuleContext,
        g_ent: DrawingEntity,
        g_txt: str,
        code_str: str,
        mat_name: str,
        category: str,
        location: str,
        part_requirements: dict[str, str],
        seen_uids: set[str],
        issues: list[ReviewIssue],
    ) -> None:
        m_g = _GRADE_CELL_RE.match(g_txt)
        if not m_g:
            return
        grade = m_g.group(1).upper()
        cat_prefix = f"[{category}] " if category else ""
        display_label = f"{code_str} {mat_name}".strip() if code_str else mat_name

        if grade in ("B", "C", "D") or g_txt.strip() in ("a", "b", "b1", "b2", "b3"):
            is_illegal = grade in ("B", "C", "D")
            seen_uids.add(g_ent.uid)
            suggest_g = ("A" if _INORGANIC_A_GRADE_MAT_RE.search(mat_name) else "B1") if is_illegal else grade
            new_grade_text = suggest_g + ("级" if "级" in g_txt else "")
            issues.append(
                ctx.build_issue(
                    rule_id="L2-MAT-GRADE",
                    rule_layer="L2",
                    discipline="interior",
                    default_severity="error" if is_illegal else "warning",
                    sheet_id=g_ent.sheet_id,
                    title=f"材料燃烧等级标注有误：{cat_prefix}[{display_label}] 标为 \"{g_txt}\""
                    if is_illegal
                    else f"材料燃烧等级大小写不规范：{cat_prefix}[{display_label}] 标为 \"{g_txt}\"",
                    description=f"材料 [{display_label}] 燃烧等级填写为 \"{g_txt}\"，GB 50222-2017 仅允许标准大写等级 A、B1、B2、B3。",
                    code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第3章",
                    suggestion=f"请核实并将 [{display_label}] 的燃烧性能等级修正为 \"{new_grade_text}\"。",
                    entities=[g_ent],
                    highlight_bboxes=[g_ent.bbox],
                    source_anchors=[
                        SourceAnchor(label="材料表行", excerpt=f"{cat_prefix}{display_label} -> {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                    ],
                    fix_actions=ctx.make_fix_action(
                        "replace_text",
                        g_ent,
                        params={"old_text": g_txt, "new_text": new_grade_text},
                        description=f"将 [{display_label}] \"{g_txt}\" 修正为 \"{new_grade_text}\"",
                    ),
                )
            )
            return

        # 0. 材料名称本身自带燃烧等级声明（如“A级灯膜”“B1级阻燃板”），与等级列自相矛盾
        m_emb = _NAME_EMBEDDED_GRADE_RE.search(mat_name)
        if m_emb:
            emb_grade = m_emb.group(1).upper()
            if _GRADE_RANK.get(emb_grade) != _GRADE_RANK.get(grade):
                seen_uids.add(g_ent.uid)
                new_grade_text = emb_grade + ("级" if "级" in g_txt else "")
                issues.append(
                    ctx.build_issue(
                        rule_id="L2-MAT-GRADE",
                        rule_layer="L2",
                        discipline="interior",
                        default_severity="error",
                        sheet_id=g_ent.sheet_id,
                        title=f"材料名称与等级列自相矛盾：{cat_prefix}[{display_label}] 标为 {g_txt}",
                        description=f"材料名称明确为 \"{mat_name}\"（自带 {emb_grade} 级），但燃烧性能等级列却填为 \"{g_txt}\"，前后矛盾。",
                        code_reference="《建筑内部装修设计防火规范》GB 50222-2017",
                        suggestion=f"建议将 [{display_label}] 的燃烧性能等级修正为 \"{new_grade_text}\"（或核实材料名称）。",
                        entities=[g_ent],
                        highlight_bboxes=[g_ent.bbox],
                        source_anchors=[
                            SourceAnchor(label="名称与等级矛盾", excerpt=f"{cat_prefix}{display_label} -> {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                        ],
                        fix_actions=ctx.make_fix_action(
                            "replace_text",
                            g_ent,
                            params={"old_text": g_txt, "new_text": new_grade_text},
                            description=f"修正 [{display_label}] 燃烧等级 \"{g_txt}\" -> \"{new_grade_text}\"",
                        ),
                    )
                )
                return

        if grade in ("B1", "B2", "B3") and _INORGANIC_A_GRADE_MAT_RE.search(mat_name):
            seen_uids.add(g_ent.uid)
            new_grade_text = "A级" if "级" in g_txt else "A"
            issues.append(
                ctx.build_issue(
                    rule_id="L2-MAT-GRADE",
                    rule_layer="L2",
                    discipline="interior",
                    default_severity="error",
                    sheet_id=g_ent.sheet_id,
                    title=f"材料燃烧等级标注错误：{cat_prefix}[{display_label}] 标为 {g_txt}，应为 A 级",
                    description=f"依据《建筑内部装修设计防火规范》GB 50222-2017，\"{mat_name}\" 属于无机不燃材料（A 级），材料表中误标为 \"{g_txt}\"。",
                    code_reference="《建筑内部装修设计防火规范》GB 50222-2017 附录 A / 第3章",
                    suggestion=f"建议将 [{display_label}] 的燃烧性能等级修正为 \"{new_grade_text}\"。",
                    entities=[g_ent],
                    highlight_bboxes=[g_ent.bbox],
                    source_anchors=[
                        SourceAnchor(label="材料表行", excerpt=f"{cat_prefix}{display_label} -> {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                    ],
                    fix_actions=ctx.make_fix_action(
                        "replace_text",
                        g_ent,
                        params={"old_text": g_txt, "new_text": new_grade_text},
                        description=f"将 [{display_label}] 燃烧等级 \"{g_txt}\" 修正为 \"{new_grade_text}\"",
                    ),
                )
            )
            return

        if grade in ("A", "A1", "A2") and _COMBUSTIBLE_NOT_A_RE.search(mat_name) and not _COMBUSTIBLE_EXCLUDE_A_RE.search(mat_name):
            seen_uids.add(g_ent.uid)
            issues.append(
                ctx.build_issue(
                    rule_id="L2-MAT-GRADE",
                    rule_layer="L2",
                    discipline="interior",
                    default_severity="warning",
                    sheet_id=g_ent.sheet_id,
                    title=f"材料燃烧等级疑似虚标：{cat_prefix}[{display_label}] 标为 {g_txt}",
                    description=f"\"{mat_name}\" 常规属于 B1/B2 级可燃或难燃材料，材料表却标注为 \"{g_txt}\"（不燃材料），存在强条验收风险。",
                    code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第3章",
                    suggestion=f"请核查 [{display_label}] 是否具备国家认可的 A 级不燃型式检验报告，否则应如实改为 B1/B2 级并复核使用部位。",
                    entities=[g_ent],
                    highlight_bboxes=[g_ent.bbox],
                    source_anchors=[
                        SourceAnchor(label="材料表行", excerpt=f"{cat_prefix}{display_label} -> {g_txt}", uid=g_ent.uid, bbox=g_ent.bbox)
                    ],
                )
            )
            return

        # 3. 结合使用部位与横表规定（或 GB 50222-2017 部位底线）做精细化分部位等级校验
        if location:
            req_grade: str | None = None
            matched_part = ""
            if _LOC_STRICT_A_ZONE_RE.search(location):
                req_grade = "A"
                matched_part = _LOC_STRICT_A_ZONE_RE.search(location).group(0)  # type: ignore[union-attr]
            elif _LOC_CEILING_RE.search(location):
                req_grade = part_requirements.get("顶棚", "A")
                if _GRADE_RANK.get(req_grade, 0) < _GRADE_RANK["A"]:
                    req_grade = "A"
                matched_part = "顶棚/天花"
            elif _LOC_FLOOR_RE.search(location):
                req_grade = part_requirements.get("地面", "B1")
                if any(k in location for k in ("过道", "走廊", "大厅", "门厅")):
                    req_grade = "B1" if _GRADE_RANK.get(req_grade, 0) < _GRADE_RANK["B1"] else req_grade
                matched_part = "地面"
            elif _LOC_WALL_RE.search(location):
                req_grade = part_requirements.get("墙面", "B1")
                matched_part = "墙面/隔断"

            if req_grade and _GRADE_RANK.get(grade, 0) < _GRADE_RANK.get(req_grade, 0):
                seen_uids.add(g_ent.uid)
                new_grade_text = req_grade + ("级" if "级" in g_txt else "")
                issues.append(
                    ctx.build_issue(
                        rule_id="L2-MAT-GRADE",
                        rule_layer="L2",
                        discipline="interior",
                        default_severity="error" if req_grade == "A" else "warning",
                        sheet_id=g_ent.sheet_id,
                        title=f"材料燃烧等级低于使用部位要求：[{display_label}] ({g_txt}) @ [{location}]",
                        description=f"材料 [{display_label}] 标注为 {g_txt}，但其使用部位 \"{location}\"（{matched_part}）按本表/GB 50222-2017 要求不低于 {req_grade} 级。",
                        code_reference="《建筑内部装修设计防火规范》GB 50222-2017 第5章；《建筑防火通用规范》GB 55037-2022",
                        suggestion=f"建议更换为满足 {req_grade} 级要求的材料，或核实燃烧等级标注（当前应不低于 {new_grade_text}）。",
                        entities=[g_ent],
                        highlight_bboxes=[g_ent.bbox],
                        source_anchors=[
                            SourceAnchor(label="部位与等级冲突", excerpt=f"{cat_prefix}{display_label} ({g_txt}) @ {location}", uid=g_ent.uid, bbox=g_ent.bbox)
                        ],
                    )
                )
