"""L2/L3 级：室内吊顶机电点位碰撞与最小净距检查。"""

from __future__ import annotations

import math

from app.rules.base import BaseRule, RuleContext
from app.schemas import DrawingEntity, ReviewIssue, SourceAnchor

MEP_CEILING_ROLES = {"lighting", "air_terminal", "sprinkler", "smoke_detector", "access_panel"}
MEP_KEYWORDS = (
    ("lighting", ("筒灯", "射灯", "灯盘", "downlight", "spotlight", "lgt")),
    ("air_terminal", ("风口", "diffuser", "hvac")),
    ("sprinkler", ("喷淋", "sprinkler", "sprk")),
    ("smoke_detector", ("烟感", "温感", "smoke")),
    ("access_panel", ("检修口", "access")),
)


def _infer_mep_role(ent: DrawingEntity) -> str | None:
    if ent.semantic_role in MEP_CEILING_ROLES:
        return ent.semantic_role
    if ent.block_info is not None:
        name = (ent.block_info.effective_name or ent.block_info.block_name or "").lower()
        for role, kws in MEP_KEYWORDS:
            if any(k in name for k in kws):
                return role
    return None


def _center(bbox: tuple[float, float, float, float]) -> tuple[float, float]:
    return ((bbox[0] + bbox[2]) * 0.5, (bbox[1] + bbox[3]) * 0.5)


def _bbox_gap(a: tuple[float, float, float, float], b: tuple[float, float, float, float]) -> float:
    dx = max(0.0, max(a[0] - b[2], b[0] - a[2]))
    dy = max(0.0, max(a[1] - b[3], b[1] - a[3]))
    return math.hypot(dx, dy)


def _bboxes_overlap(a: tuple[float, float, float, float], b: tuple[float, float, float, float], tol: float) -> bool:
    return (
        min(a[2], b[2]) - max(a[0], b[0]) > tol
        and min(a[3], b[3]) - max(a[1], b[1]) > tol
    )


class CeilingDeviceCollisionRule(BaseRule):
    """L2-INT-002: 吊顶机电点位（灯具/风口/喷淋/烟感/检修口）空间重叠碰撞检查。"""

    rule_id = "L2-INT-002"
    rule_layer = "L2"
    discipline = "interior"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        tol = float(ctx.get_param(self.rule_id, "collision_tolerance_mm", 5.0))
        devices: list[tuple[str, DrawingEntity]] = []
        for ent in ctx.snapshot.entities:
            if ent.entity_type != "block_ref":
                continue
            role = _infer_mep_role(ent)
            if role:
                devices.append((role, ent))

        if len(devices) < 2:
            return []

        issues: list[ReviewIssue] = []
        seen_pairs: set[tuple[str, str]] = set()
        for i in range(len(devices)):
            role_a, ent_a = devices[i]
            for j in range(i + 1, len(devices)):
                role_b, ent_b = devices[j]
                if ent_a.layout_name != ent_b.layout_name:
                    continue
                # 仅检查不同专业点位碰撞（如灯具撞风口/喷淋）或完全同位置重复块
                if role_a == role_b and _center(ent_a.bbox) != _center(ent_b.bbox):
                    continue
                if not _bboxes_overlap(ent_a.bbox, ent_b.bbox, tol):
                    continue
                pair_key = (min(ent_a.uid, ent_b.uid), max(ent_a.uid, ent_b.uid))
                if pair_key in seen_pairs:
                    continue
                seen_pairs.add(pair_key)

                name_a = ent_a.block_info.effective_name if ent_a.block_info else role_a
                name_b = ent_b.block_info.effective_name if ent_b.block_info else role_b
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="error",
                        sheet_id=ent_a.sheet_id or ent_b.sheet_id,
                        title=f"吊顶设备点位重叠碰撞：{name_a} 与 {name_b}",
                        description=f"检测到图块 \"{name_a}\" 与 \"{name_b}\" 包围盒发生空间重叠，可能存在吊顶平面打架。",
                        suggestion="请核对综合天花图，错开灯具、风口、喷淋头或烟感安装位置。",
                        entities=[ent_a, ent_b],
                        highlight_bboxes=[ent_a.bbox, ent_b.bbox],
                        source_anchors=[
                            SourceAnchor(label="碰撞点位1", excerpt=name_a, uid=ent_a.uid, bbox=ent_a.bbox),
                            SourceAnchor(label="碰撞点位2", excerpt=name_b, uid=ent_b.uid, bbox=ent_b.bbox),
                        ],
                    )
                )
                if len(issues) >= 20:
                    return issues
        return issues


class CeilingDeviceClearanceRule(BaseRule):
    """L3-MEP-001: 吊顶末端机电设备（灯具/风口/喷淋/烟感）最小净距检查。"""

    rule_id = "L3-MEP-001"
    rule_layer = "L3"
    discipline = "mep_coord"

    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        if not ctx.is_enabled(self.rule_id):
            return []

        min_gap = float(ctx.get_param(self.rule_id, "min_ceiling_device_clearance_mm", 100.0))
        devices: list[tuple[str, DrawingEntity]] = []
        for ent in ctx.snapshot.entities:
            if ent.entity_type != "block_ref":
                continue
            role = _infer_mep_role(ent)
            if role:
                devices.append((role, ent))

        if len(devices) < 2:
            return []

        issues: list[ReviewIssue] = []
        seen_pairs: set[tuple[str, str]] = set()
        for i in range(len(devices)):
            role_a, ent_a = devices[i]
            for j in range(i + 1, len(devices)):
                role_b, ent_b = devices[j]
                if ent_a.layout_name != ent_b.layout_name or role_a == role_b:
                    continue
                # 若已经重叠碰撞则由 L2-INT-002 报告，此处只报“未重叠但净距过小”
                if _bboxes_overlap(ent_a.bbox, ent_b.bbox, 0.0):
                    continue
                gap = _bbox_gap(ent_a.bbox, ent_b.bbox)
                if gap <= 0.0 or gap >= min_gap:
                    continue
                pair_key = (min(ent_a.uid, ent_b.uid), max(ent_a.uid, ent_b.uid))
                if pair_key in seen_pairs:
                    continue
                seen_pairs.add(pair_key)

                name_a = ent_a.block_info.effective_name if ent_a.block_info else role_a
                name_b = ent_b.block_info.effective_name if ent_b.block_info else role_b
                issues.append(
                    ctx.build_issue(
                        rule_id=self.rule_id,
                        rule_layer=self.rule_layer,
                        discipline=self.discipline,
                        default_severity="warning",
                        sheet_id=ent_a.sheet_id or ent_b.sheet_id,
                        title=f"吊顶机电点位净距不足（{gap:.0f}mm < {min_gap:.0f}mm）",
                        description=f"\"{name_a}\" 与 \"{name_b}\" 边缘净距仅约 {gap:.0f}mm，低于规范/施工建议最小净距 {min_gap:.0f}mm。",
                        suggestion="建议适当拉开设备间距，避免施工开孔干涉或喷淋/烟感遮挡。",
                        entities=[ent_a, ent_b],
                        highlight_bboxes=[ent_a.bbox, ent_b.bbox],
                        source_anchors=[
                            SourceAnchor(label="邻近点位1", excerpt=name_a, uid=ent_a.uid, bbox=ent_a.bbox),
                            SourceAnchor(label="邻近点位2", excerpt=name_b, uid=ent_b.uid, bbox=ent_b.bbox),
                        ],
                    )
                )
                if len(issues) >= 20:
                    return issues
        return issues
