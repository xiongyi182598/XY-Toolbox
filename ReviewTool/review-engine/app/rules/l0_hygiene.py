"""L0 级：制图规范与图面清洁度规则实现。"""

from __future__ import annotations

import math
import re

from app.rules.base import BaseRule, RuleContext
from app.schemas import DrawingEntity, ReviewIssue


def _dist2d(p1: tuple[float, float], p2: tuple[float, float]) -> float:
    return math.hypot(p2[0] - p1[0], p2[1] - p1[1])


def _canonical_segment_key(entity: DrawingEntity) -> tuple[str, str, tuple[float, float], tuple[float, float]] | None:
    if entity.entity_type != "line" or entity.geometry is None or len(entity.geometry.points) < 2:
        return None
    p1 = (round(entity.geometry.points[0][0], 2), round(entity.geometry.points[0][1], 2))
    p2 = (round(entity.geometry.points[1][0], 2), round(entity.geometry.points[1][1], 2))
    ordered = (p1, p2) if p1 <= p2 else (p2, p1)
    # 必须按所属空间 (layout_name) 隔离，避免不同布局的同位置线条误判为重线
    return (entity.layout_name, entity.layer, ordered[0], ordered[1])


class ByLayerRule(BaseRule):
    """L0-HYG-001: 颜色与线型非随层（ByLayer）检查。"""

    rule_id = "L0-HYG-001"
    rule_layer = "L0"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []
        for entity in ctx.snapshot.entities:
            # 跳过块内子图元、图框块和视口，避免标准图块配色误报
            if entity.is_in_block or entity.entity_type == "viewport" or entity.semantic_role == "title_block":
                continue
            bad_color = entity.color_index not in (256, 0)
            bad_ltype = entity.linetype.lower() not in ("bylayer", "byblock")
            if not (bad_color or bad_ltype):
                continue

            details = []
            if bad_color:
                details.append(f"颜色索引={entity.color_index}")
            if bad_ltype:
                details.append(f"线型={entity.linetype}")

            actions = ctx.make_fix_action(
                "set_bylayer",
                entity,
                params={"reset_color": bad_color, "reset_linetype": bad_ltype},
                description="将颜色与线型重置为 ByLayer",
            )
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="info",
                    title="图元颜色或线型未随层（ByLayer）",
                    description=f"图层 [{entity.layer}] 上的 {entity.entity_type} 存在硬编码样式（{', '.join(details)}）",
                    entities=[entity],
                    fix_actions=actions,
                    suggestion="建议统一设为随层，保证出图打印样式可控",
                )
            )
        return issues


class LayerPlacementRule(BaseRule):
    """L0-HYG-002: 图元与 Profile 标准图层归位检查。"""

    rule_id = "L0-HYG-002"
    rule_layer = "L0"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id) or ctx.profile is None:
            return []

        canonical_by_role = {
            m.semantic_role: m.canonical_layer
            for m in ctx.profile.layer_mappings
            if m.canonical_layer
        }
        patterns_by_role = {
            m.semantic_role: [re.compile(p, re.IGNORECASE) for p in m.layer_patterns]
            for m in ctx.profile.layer_mappings
        }

        issues: list[ReviewIssue] = []
        for entity in ctx.snapshot.entities:
            role = entity.semantic_role
            if role == "unclassified" or role not in canonical_by_role:
                continue
            pats = patterns_by_role.get(role, [])
            if any(p.search(entity.layer) for p in pats):
                continue

            target_layer = canonical_by_role[role]
            actions = ctx.make_fix_action(
                "change_layer",
                entity,
                params={"target_layer": target_layer},
                description=f"移动图元至标准图层 [{target_layer}]",
            )
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="warning",
                    title="图元所在图层与构件语义不匹配",
                    description=f"语义为 [{role}] 的图元当前位于图层 [{entity.layer}]，建议归入 [{target_layer}]",
                    entities=[entity],
                    fix_actions=actions,
                )
            )
        return issues


class ZeroElevationRule(BaseRule):
    """L0-HYG-003: Z 轴非零高程异常检查。"""

    rule_id = "L0-HYG-003"
    rule_layer = "L0"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        tol = float(ctx.get_param(self.rule_id, "z_tolerance_mm", 1e-3))
        issues: list[ReviewIssue] = []
        for entity in ctx.snapshot.entities:
            if entity.is_in_block:
                continue
            if abs(entity.z_min) <= tol and abs(entity.z_max) <= tol:
                continue

            actions = ctx.make_fix_action(
                "flatten_z_zero",
                entity,
                params={"target_z": 0.0},
                description="将图元 Z 坐标压平归零",
            )
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="warning",
                    title="图元 Z 轴高程不为零",
                    description=f"图元 Z 范围为 [{entity.z_min:.2f}, {entity.z_max:.2f}]，可能导致捕捉偏离或净距计算失真",
                    entities=[entity],
                    fix_actions=actions,
                )
            )
        return issues


class DegenerateAndDuplicateLineRule(BaseRule):
    """L0-HYG-004: 零长度微碎线与完全重合冗余线清理。"""

    rule_id = "L0-HYG-004"
    rule_layer = "L0"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        min_len = float(ctx.get_param(self.rule_id, "min_length_mm", 0.05))
        seen_segments: dict[tuple[str, str, tuple[float, float], tuple[float, float]], DrawingEntity] = {}
        issues: list[ReviewIssue] = []

        for entity in ctx.snapshot.entities:
            # 块内部符号/图标/logo 常含极短线段，严禁当作废线删除
            if entity.is_in_block:
                continue
            if entity.entity_type in ("line", "polyline", "arc") and entity.geometry is not None:
                length = entity.geometry.length
                if length is not None and length < min_len:
                    actions = ctx.make_fix_action(
                        "delete_entity",
                        entity,
                        description=f"删除长度仅 {length:.3f}mm 的微碎图元",
                    )
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="warning",
                            title="零长度或微碎冗余图元",
                            description=f"{entity.entity_type} 长度为 {length:.3f}mm，低于阈值 {min_len}mm",
                            entities=[entity],
                            fix_actions=actions,
                        )
                    )
                    continue

            seg_key = _canonical_segment_key(entity)
            if seg_key is not None:
                if seg_key in seen_segments:
                    keeper = seen_segments[seg_key]
                    actions = ctx.make_fix_action(
                        "delete_entity",
                        entity,
                        description="删除与已有线段完全重合的冗余线",
                    )
                    issues.append(
                        ctx.build_issue(
                            rule_id=self.rule_id,
                            rule_layer=self.rule_layer,
                            discipline=self.discipline,
                            default_severity="info",
                            title="存在完全重合的冗余线段",
                            description=f"图层 [{entity.layer}] 上存在与句柄 {keeper.handle} 完全重合的线段",
                            entities=[entity],
                            related_entities=[keeper],
                            fix_actions=actions,
                        )
                    )
                else:
                    seen_segments[seg_key] = entity

        return issues


class FakeDimensionOverrideRule(BaseRule):
    """L0-HYG-005: 尺寸标注数值被手动篡改（假标注）检查。"""

    rule_id = "L0-HYG-005"
    rule_layer = "L0"
    discipline = "general"

    _num_pattern = re.compile(r"[-+]?\d+(?:\.\d+)?")

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        tol = float(ctx.get_param(self.rule_id, "override_tolerance_mm", 2.0))
        issues: list[ReviewIssue] = []

        for entity in ctx.snapshot.entities:
            if entity.entity_type != "dimension" or entity.dim_info is None:
                continue
            override = (entity.dim_info.override_text or "").strip()
            if not override or "<>" in override:
                continue

            match = self._num_pattern.search(override)
            if match is None:
                continue
            written_val = float(match.group(0))
            measured = entity.dim_info.measured_value
            if abs(written_val - measured) <= tol:
                continue

            actions = ctx.make_fix_action(
                "manual_guide",
                entity,
                description="请人工核实该处是图形未按比例绘制还是手工误改标注文字",
            )
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="error",
                    title="发现手动篡改尺寸标注（假标注）",
                    description=f"标注显示值 [{override}] 与真实几何测量值 [{measured:.1f}mm] 偏差 {abs(written_val - measured):.1f}mm",
                    entities=[entity],
                    fix_actions=actions,
                    suggestion="施工图中假标注极易引发现场下料错误，建议调整真实几何尺寸并恢复动态测量值 <>",
                )
            )
        return issues


class FontAndGarbledTextRule(BaseRule):
    """L0-HYG-007: 缺字体问号乱码检查。"""

    rule_id = "L0-HYG-007"
    rule_layer = "L0"
    discipline = "general"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        issues: list[ReviewIssue] = []
        for entity in ctx.snapshot.entities:
            if entity.text_info is None:
                continue
            text = entity.text_info.plain_text.strip()
            if "???" not in text and "？？" not in text:
                continue

            actions = ctx.make_fix_action(
                "normalize_text_style",
                entity,
                params={"fallback_style": "Standard"},
                description="替换为标准可用字体样式（需核对原意）",
                require_confirm=True,
            )
            issues.append(
                ctx.build_issue(
                    rule_id=self.rule_id,
                    rule_layer=self.rule_layer,
                    discipline=self.discipline,
                    default_severity="warning",
                    title="文字内容疑似因缺字体产生问号乱码",
                    description=f"文字样式 [{entity.text_info.style_name}] 显示为 \"{text[:40]}\"",
                    entities=[entity],
                    fix_actions=actions,
                )
            )
        return issues


class UnclosedBoundaryRule(BaseRule):
    """L0-HYG-008: 算量/铺贴/分区边界多段线未闭合检查。"""

    rule_id = "L0-HYG-008"
    rule_layer = "L0"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        close_tol = float(ctx.get_param(self.rule_id, "close_tolerance_mm", 10.0))
        issues: list[ReviewIssue] = []

        for entity in ctx.snapshot.entities:
            if entity.entity_type != "polyline" or entity.geometry is None:
                continue
            if entity.geometry.closed or len(entity.geometry.points) < 3:
                continue

            gap = _dist2d(entity.geometry.points[0], entity.geometry.points[-1])
            if 0 < gap <= close_tol:
                actions = ctx.make_fix_action(
                    "close_polyline",
                    entity,
                    description=f"闭合首尾缺口为 {gap:.2f}mm 的多段线",
                )
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        title="多段线存在微缝未闭合",
                        description=f"图层 [{entity.layer}] 多段线首尾间距 {gap:.2f}mm（≤{close_tol}mm）未设闭合，将影响面积算量与空间识别",
                        entities=[entity],
                        fix_actions=actions,
                    )
                )
        return issues
