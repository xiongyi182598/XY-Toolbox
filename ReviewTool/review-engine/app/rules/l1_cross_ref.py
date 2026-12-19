"""L1 级：图框目录双向核对与详图索引闭环规则。"""

from __future__ import annotations

import re

from app.rules.base import BaseRule, RuleContext
from app.rules.l1_catalog import (
    extract_catalog_entries,
    is_auxiliary_sheet,
    is_cover_sheet,
    normalize_drawing_no,
    normalize_title,
)
from app.schemas import DrawingEntity, ReviewIssue, SheetFrame, SourceAnchor


class DetailCalloutClosureRule(BaseRule):
    """L1-REF-001: 详图/大样索引双向闭环检查。"""

    rule_id = "L1-REF-001"
    rule_layer = "L1"
    discipline = "general"

    _default_pattern = re.compile(r"^([0-9A-Za-z]+)\s*/\s*([A-Za-z0-9\-]+)$")

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        pattern = self._default_pattern
        if ctx.profile and ctx.profile.tag_patterns.detail_callout:
            pattern = re.compile(ctx.profile.tag_patterns.detail_callout)

        sheets_by_no: dict[str, SheetFrame] = {
            normalize_drawing_no(s.drawing_no): s
            for s in ctx.snapshot.sheets
            if s.drawing_no and s.drawing_no.strip()
        }
        if not sheets_by_no:
            return []

        # 单文件模式下，若目录中已登记目标图号，说明索引指向其他分册 DWG，不应误报为死索引
        catalog_nos: set[str] = set()
        if not ctx.is_cross_file:
            catalog_nos = {
                normalize_drawing_no(e.drawing_no)
                for e in extract_catalog_entries(ctx.snapshot)
                if e.drawing_no and e.drawing_no.strip()
            }

        issues: list[ReviewIssue] = []
        for entity in ctx.snapshot.entities:
            if entity.semantic_role != "detail_callout":
                continue

            callout_str = self._extract_callout_text(entity)
            if not callout_str:
                continue

            match = pattern.match(callout_str)
            if not match:
                continue

            detail_no, target_sheet_no = match.group(1).strip(), normalize_drawing_no(match.group(2))
            if target_sheet_no in ("-", "本图", "THIS"):
                continue

            if target_sheet_no not in sheets_by_no:
                if not ctx.is_cross_file and target_sheet_no in catalog_nos:
                    continue
                actions = ctx.make_fix_action(
                    "manual_guide",
                    entity,
                    description=f"目标图号 [{target_sheet_no}] 不在当前图纸集图框中，请核实索引号",
                )
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        title="大样索引指向不存在的图号（死索引）",
                        description=f"索引 [{detail_no}/{target_sheet_no}] 引用的目标图号 [{target_sheet_no}] 未在图幅清单中找到",
                        entities=[entity],
                        fix_actions=actions,
                    )
                )
        return issues

    @staticmethod
    def _extract_callout_text(entity: DrawingEntity) -> str | None:
        if entity.text_info and entity.text_info.plain_text.strip():
            return entity.text_info.plain_text.strip()
        if entity.block_info and entity.block_info.attributes:
            attrs = entity.block_info.attributes
            for key in ("CALLOUT", "INDEX", "TAG"):
                if key in attrs and attrs[key].strip():
                    return attrs[key].strip()
            detail_no = attrs.get("DETAIL_NO") or attrs.get("NO") or attrs.get("编号")
            sheet_no = attrs.get("SHEET_NO") or attrs.get("DWG_NO") or attrs.get("图号")
            if detail_no and sheet_no:
                return f"{detail_no.strip()}/{sheet_no.strip()}"
        return None


class TitleBlockConsistencyRule(BaseRule):
    """L1-REF-003: 图框图号缺失、重号及与《图纸目录》双向核对。"""

    rule_id = "L1-REF-003"
    rule_layer = "L1"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        entities_by_uid = {e.uid: e for e in ctx.snapshot.entities}
        texts_by_sheet: dict[str, list[DrawingEntity]] = {}
        blocks_by_sheet: dict[str, list[DrawingEntity]] = {}
        for ent in ctx.snapshot.entities:
            if not ent.sheet_id:
                continue
            if ent.text_info and ent.text_info.plain_text.strip():
                texts_by_sheet.setdefault(ent.sheet_id, []).append(ent)
            if ent.block_info and ent.block_info.attributes:
                blocks_by_sheet.setdefault(ent.sheet_id, []).append(ent)

        seen_nos: dict[str, list[SheetFrame]] = {}
        zero_flagged_sheets: set[str] = set()
        issues: list[ReviewIssue] = []

        def _locate_dno_entity(sheet: SheetFrame, dno_val: str, tb_ent: DrawingEntity | None) -> DrawingEntity | None:
            sx0, sy0, sx1, sy1 = sheet.bbox
            sw, sh = max(sx1 - sx0, 1.0), max(sy1 - sy0, 1.0)
            sheet_texts = texts_by_sheet.get(sheet.sheet_id, [])
            signoff_cands = [
                st for st in sheet_texts
                if ((st.bbox[0] + st.bbox[2]) * 0.5 >= sx0 + 0.50 * sw)
                or ((st.bbox[1] + st.bbox[3]) * 0.5 <= sy0 + 0.35 * sh)
            ]
            for st in signoff_cands + sheet_texts:
                if st.text_info and dno_val in st.text_info.plain_text:
                    return st
            for blk in ([tb_ent] if tb_ent else []) + blocks_by_sheet.get(sheet.sheet_id, []):
                if blk and blk.block_info and blk.block_info.attributes:
                    if any(v.strip() == dno_val for v in blk.block_info.attributes.values()):
                        return blk
            return tb_ent

        sheet_format_groups: dict[str, list[tuple[SheetFrame, str, str]]] = {}

        for sheet in ctx.snapshot.sheets:
            tb_entity = entities_by_uid.get(sheet.title_block_uid or "")
            sheet_texts = texts_by_sheet.get(sheet.sheet_id, [])
            # 封面通常没有图号，不报缺图号错误
            if is_cover_sheet(sheet, sheet_texts):
                continue

            dno = (sheet.drawing_no or "").strip()
            if not dno:
                target_entities = [tb_entity] if tb_entity else []
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=sheet.sheet_id,
                        title="图框缺少图号属性",
                        description=f"图幅 [{sheet.sheet_id}] 未填写或未识别到图号，无法参与目录与索引核对",
                        entities=target_entities,
                    )
                )
                continue

            norm_no = normalize_drawing_no(dno)
            seen_nos.setdefault(norm_no, []).append(sheet)

            # 零号结尾检测（如 1F-BLP-0 / 1F-BLP-00 疑似漏填末位序号或无效占位图号）
            if re.search(r"[-.]0+$", norm_no):
                zero_flagged_sheets.add(sheet.sheet_id)
                dno_target = _locate_dno_entity(sheet, dno, tb_entity)
                suggested_no = re.sub(r"0+$", "01", dno)
                actions = []
                if dno_target is not None:
                    if dno_target.text_info is not None:
                        actions = ctx.make_fix_action(
                            "replace_text",
                            dno_target,
                            params={"old_text": dno, "new_text": suggested_no},
                            description=f"将疑似零号图号 \"{dno}\" 修正为 \"{suggested_no}\"",
                        )
                    elif dno_target.block_info and dno_target.block_info.attributes:
                        for ak, av in dno_target.block_info.attributes.items():
                            if av.strip() == dno:
                                actions = ctx.make_fix_action(
                                    "fix_titleblock_attr",
                                    dno_target,
                                    params={"tag_name": ak, "new_value": suggested_no},
                                    description=f"将图签属性 [{ak}] 图号 \"{dno}\" 修正为 \"{suggested_no}\"",
                                )
                                break
                title_hint = f"（图名：{sheet.drawing_title}）" if sheet.drawing_title else ""
                anchors = (
                    [SourceAnchor(label="问题图号", excerpt=f"图号: {dno}{title_hint}", uid=dno_target.uid, bbox=dno_target.bbox)]
                    if dno_target is not None
                    else []
                )
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=sheet.sheet_id,
                        title="图框图号疑似漏位或为无效零号",
                        description=f"图框图签图号 [{dno}]{title_hint} 以 0 结尾，通常图纸序号不应为 0（疑似漏写末位编号，如 {suggested_no}）",
                        suggestion=f"请核实该图图号并修正（如 {suggested_no}），同时核对是否与图纸目录一致",
                        entities=[dno_target] if dno_target else [],
                        source_anchors=anchors,
                        fix_actions=actions,
                    )
                )

            m_fam = re.match(r"^((?:[A-Z0-9]+[-.])*[A-Z]+)", norm_no)
            if m_fam:
                sig = re.sub(r"\d", "#", norm_no)
                sheet_format_groups.setdefault(m_fam.group(1), []).append((sheet, dno, sig))

        # 跨图幅同系列图号编码位数不一致检查（例如同系列均为 1F-BLP-01..05，唯独一张写成 1F-BLP-1）
        for fam, items in sheet_format_groups.items():
            if len(items) < 2:
                continue
            sigs = [it[2] for it in items]
            dominant_sig = max(set(sigs), key=sigs.count)
            if sigs.count(dominant_sig) < 2 and len(items) < 3:
                continue
            for sh_item, raw_dno, sig in items:
                if sig == dominant_sig or sh_item.sheet_id in zero_flagged_sheets:
                    continue
                tb_ent = entities_by_uid.get(sh_item.title_block_uid or "")
                dno_target = _locate_dno_entity(sh_item, raw_dno, tb_ent)
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=sh_item.sheet_id,
                        title="图框图号编码格式前后不统一",
                        description=f"图号 [{raw_dno}] 格式 [{sig}] 与同系列主流格式 [{dominant_sig}] 不一致",
                        suggestion=f"建议统一按 [{dominant_sig}] 位数规范图号",
                        entities=[dno_target] if dno_target else [],
                    )
                )

        for dno, dup_sheets in seen_nos.items():
            if len(dup_sheets) <= 1:
                continue
            dup_entities = [
                entities_by_uid[s.title_block_uid]
                for s in dup_sheets
                if s.title_block_uid and s.title_block_uid in entities_by_uid
            ]
            loc_labels = [
                f"{s.doc_name}:{s.sheet_id}" if s.doc_name else s.sheet_id
                for s in dup_sheets
            ]
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="error",
                    sheet_id=dup_sheets[0].sheet_id,
                    title="图纸集中存在重复图号",
                    description=f"图号 [{dno}] 在 {len(dup_sheets)} 个图幅中重复出现（{loc_labels}）",
                    entities=dup_entities,
                )
            )

        # 双向核对：《图纸目录》条目 vs 实际识别图框
        catalog_entries = [e for e in extract_catalog_entries(ctx.snapshot) if e.drawing_no.strip()]
        if catalog_entries and ctx.snapshot.sheets:
            sheets_by_norm_title: dict[str, list[SheetFrame]] = {}
            for s in ctx.snapshot.sheets:
                if s.drawing_title and s.drawing_title.strip():
                    sheets_by_norm_title.setdefault(normalize_title(s.drawing_title), []).append(s)

            # 单文件模式下若图幅数量明显少于目录条目，视为局部文件（其余图纸在其他 DWG 中），避免刷屏误报缺失
            is_partial_file = (
                not ctx.is_cross_file
                and len(ctx.snapshot.sheets) < len(catalog_entries)
                and (
                    len(ctx.snapshot.sheets) <= len(catalog_entries) * 0.7
                    or (len(catalog_entries) - len(ctx.snapshot.sheets)) >= 2
                )
            )
            skipped_missing_entries: list = []

            catalog_by_no: dict[str, list] = {}
            for e in catalog_entries:
                catalog_by_no.setdefault(normalize_drawing_no(e.drawing_no), []).append(e)
            for norm_no, entry_group in catalog_by_no.items():
                entry = entry_group[0]
                matched_sheets = seen_nos.get(norm_no, [])
                if not matched_sheets:
                    # 若同图号在目录出现多次，优先选有对应图名匹配的记录做图名核对
                    entry = next((g for g in entry_group if g.drawing_title and normalize_title(g.drawing_title) in sheets_by_norm_title), entry_group[0])
                    # 反向按图名查找：如果目录图号不在图框里，但存在同名图框写了另一个图号（例如目录写 ML-01 图纸目录一，图框写 ML-02 图纸目录一）
                    title_matched = (
                        sheets_by_norm_title.get(normalize_title(entry.drawing_title), [])
                        if entry.drawing_title
                        else []
                    )
                    if title_matched:
                        m_sheet = title_matched[0]
                        tb = entities_by_uid.get(m_sheet.title_block_uid or "")
                        sheet_no_val = (m_sheet.drawing_no or "").strip()
                        actions = []
                        target_for_issue = tb if tb else entry.source_entity
                        if sheet_no_val:
                            sx0, sy0, sx1, sy1 = m_sheet.bbox
                            sw, sh = max(sx1 - sx0, 1.0), max(sy1 - sy0, 1.0)
                            sheet_candidates = texts_by_sheet.get(m_sheet.sheet_id, [])
                            # 优先在右下角图签区精确匹配图号实体，避免命中目录表正文里的同名条目（如目录第2行 ML-02）
                            signoff_cands = [
                                st for st in sheet_candidates
                                if ((st.bbox[0] + st.bbox[2]) * 0.5 >= sx0 + 0.50 * sw)
                                or ((st.bbox[1] + st.bbox[3]) * 0.5 <= sy0 + 0.35 * sh)
                            ]
                            search_cands = signoff_cands if signoff_cands else sheet_candidates
                            search_cands = sorted(
                                search_cands,
                                key=lambda e: (
                                    0 if (e.text_info and e.text_info.plain_text.strip() == sheet_no_val) else 1,
                                    (e.bbox[1] + e.bbox[3]) * 0.5,
                                    -((e.bbox[0] + e.bbox[2]) * 0.5),
                                ),
                            )
                            for st in search_cands:
                                if st.text_info and sheet_no_val in st.text_info.plain_text:
                                    target_for_issue = st
                                    actions = ctx.make_fix_action(
                                        "replace_text",
                                        st,
                                        params={"old_text": sheet_no_val, "new_text": entry.drawing_no},
                                        description=f"以图纸目录为准，将图签图号 \"{sheet_no_val}\" 修正为 \"{entry.drawing_no}\"",
                                    )
                                    break
                            # 若文字实体未找到（例如来自分离的增强属性块“图名图号”），则在图幅内属性块中定位对应 Tag 并提供 fix_titleblock_attr
                            if not actions:
                                sheet_blocks = blocks_by_sheet.get(m_sheet.sheet_id, [])
                                for blk in ([tb] if tb else []) + sheet_blocks:
                                    if blk and blk.block_info and blk.block_info.attributes:
                                        for ak, av in blk.block_info.attributes.items():
                                            if av.strip() == sheet_no_val:
                                                target_for_issue = blk
                                                actions = ctx.make_fix_action(
                                                    "fix_titleblock_attr",
                                                    blk,
                                                    params={"tag_name": ak, "new_value": entry.drawing_no},
                                                    description=f"将图名图号属性 [{ak}] 的 \"{sheet_no_val}\" 更新为 \"{entry.drawing_no}\"",
                                                )
                                                break
                                        if actions:
                                            break
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="error",
                                sheet_id=m_sheet.sheet_id,
                                title="目录与图框图号不对应",
                                description=f"目录中图名 \"{entry.drawing_title}\" 登记图号为 [{entry.drawing_no}]，但对应图框图签图号写作 [{m_sheet.drawing_no or '未填写'}]",
                                entities=[target_for_issue],
                                related_entities=[entry.dno_entity or entry.source_entity],
                                fix_actions=actions,
                            )
                        )
                    else:
                        if is_partial_file:
                            skipped_missing_entries.append(entry)
                            continue
                        issues.append(
                            ctx.build_issue(
                                rule_id=self.rule_id,
                                rule_layer=self.rule_layer,
                                discipline=self.discipline,
                                default_severity="error",
                                sheet_id=entry.sheet_id,
                                title="目录登记图号在实际图纸中缺失",
                                description=f"图纸目录列出 [{entry.drawing_no} {entry.drawing_title}]，但当前{'项目图集' if ctx.is_cross_file else '文件'}中未找到对应图框",
                                entities=[entry.dno_entity or entry.source_entity],
                            )
                        )
                else:
                    actual_title = (matched_sheets[0].drawing_title or "").strip()
                    # 若目录中同图号登记了多条（例如 DD-01 同时写了“设计说明一”与“暗门表（二）”），优先取首条或图名完全一致的条目做图签对比
                    best_entry = next(
                        (g for g in entry_group if g.drawing_title and actual_title and normalize_title(g.drawing_title) == normalize_title(actual_title)),
                        entry_group[0],
                    )
                    if best_entry.drawing_title and actual_title:
                        if normalize_title(best_entry.drawing_title) != normalize_title(actual_title):
                            m_sh = matched_sheets[0]
                            tb = entities_by_uid.get(m_sh.title_block_uid or "")
                            title_target = tb if tb else (best_entry.title_entity or best_entry.source_entity)
                            for st in texts_by_sheet.get(m_sh.sheet_id, []):
                                if st.text_info and st.text_info.plain_text.strip() == actual_title:
                                    title_target = st
                                    break
                            else:
                                for blk in ([tb] if tb else []) + blocks_by_sheet.get(m_sh.sheet_id, []):
                                    if blk and blk.block_info and any(v.strip() == actual_title for v in blk.block_info.attributes.values()):
                                        title_target = blk
                                        break
                            issues.append(
                                ctx.build_issue(
                                    rule_id=self.rule_id,
                                    rule_layer=self.rule_layer,
                                    discipline=self.discipline,
                                    default_severity="warning",
                                    sheet_id=m_sh.sheet_id,
                                    title="目录图名与图框图签图名不一致",
                                    description=f"图号 [{best_entry.drawing_no}] 在目录写作 \"{best_entry.drawing_title}\"，但图签中写作 \"{actual_title}\"",
                                    entities=[title_target],
                                    related_entities=[best_entry.title_entity or best_entry.dno_entity or best_entry.source_entity],
                                )
                            )

            if skipped_missing_entries:
                sample_nos = "、".join(e.drawing_no for e in skipped_missing_entries[:5])
                suffix = " 等" if len(skipped_missing_entries) > 5 else ""
                first_ent = skipped_missing_entries[0].dno_entity or skipped_missing_entries[0].source_entity
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="info",
                        sheet_id=skipped_missing_entries[0].sheet_id,
                        title=f"单文件局部审查：目录中另有 {len(skipped_missing_entries)} 项未在当前文件",
                        description=f"目录中 [{sample_nos}{suffix}] 共 {len(skipped_missing_entries)} 项未在当前 DWG 图框中出现（疑似位于其他分册 DWG）；为避免刷屏已自动折叠，请使用跨文件审图做全量闭环核对",
                        entities=[first_ent],
                    )
                )

            for norm_no, sheet_list in seen_nos.items():
                if norm_no not in catalog_by_no:
                    s = sheet_list[0]
                    if is_auxiliary_sheet(s):
                        continue
                    tb = entities_by_uid.get(s.title_block_uid or "")
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="warning",
                            sheet_id=s.sheet_id,
                            title="图框图号未列入图纸目录",
                            description=f"图幅 [{s.sheet_id}] 图号为 [{s.drawing_no}]，但在图纸目录中未登记",
                            entities=[tb] if tb else [],
                        )
                    )

        return issues
