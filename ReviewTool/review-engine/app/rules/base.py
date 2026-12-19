"""规则执行上下文与基类定义。"""

from __future__ import annotations

import uuid
from abc import ABC, abstractmethod
from dataclasses import dataclass, field
from typing import Any

from app.schemas import (
    Discipline,
    DrawingEntity,
    DrawingSnapshot,
    ExemptionRecord,
    FixAction,
    FixActionType,
    LayerInfo,
    ReviewIssue,
    RuleLayer,
    Severity,
    SourceAnchor,
    TenantProfile,
)


@dataclass
class RuleContext:
    """传递给每条规则的只读上下文与统一配置查询器。"""

    snapshot: DrawingSnapshot
    profile: TenantProfile | None = None
    exemptions: dict[tuple[str, str], ExemptionRecord] = field(default_factory=dict)
    is_cross_file: bool = False
    sheet_doc_map: dict[str, tuple[str, str]] = field(default_factory=dict)
    entity_doc_map: dict[str, tuple[str, str]] = field(default_factory=dict)
    layers_by_name: dict[str, LayerInfo] = field(init=False)

    def __post_init__(self) -> None:
        self.layers_by_name = {layer.name: layer for layer in self.snapshot.layers}

    def is_enabled(self, rule_id: str, default: bool = True) -> bool:
        """检查规则在当前 Profile 下是否启用。"""
        if self.profile and rule_id in self.profile.rule_overrides:
            return self.profile.rule_overrides[rule_id].enabled
        return default

    def get_severity(self, rule_id: str, default: Severity) -> Severity:
        """获取规则严重级别（支持 Profile 覆盖）。"""
        if self.profile and rule_id in self.profile.rule_overrides:
            override = self.profile.rule_overrides[rule_id].severity
            if override is not None:
                return override
        return default

    def get_param(self, rule_id: str, key: str, default: Any) -> Any:
        """获取规则阈值参数。"""
        if self.profile and rule_id in self.profile.rule_overrides:
            params = self.profile.rule_overrides[rule_id].params
            if key in params:
                return params[key]
        return default

    def check_exemption(self, rule_id: str, entity: DrawingEntity) -> ExemptionRecord | None:
        """匹配豁免记录，仅当几何哈希一致时才生效。"""
        rec = self.exemptions.get((rule_id, entity.uid))
        if rec is not None and rec.geometry_hash == entity.geometry_hash:
            return rec
        return None

    def make_fix_action(
        self,
        action_type: FixActionType,
        entity: DrawingEntity,
        params: dict[str, Any] | None = None,
        description: str | None = None,
        require_confirm: bool = False,
    ) -> list[FixAction]:
        """构造修复指令；若目标来自外部参照则强制降级为不可自动改图。"""
        if entity.is_readonly_xref:
            return [
                FixAction(
                    action_id=f"act-{uuid.uuid4().hex[:10]}",
                    action_type="manual_guide",
                    target_uid=entity.uid,
                    params={"xref_source_path": entity.xref_source_path or ""},
                    require_confirm=False,
                    description="目标位于外部参照（Xref）中，请打开参照源文件修改",
                )
            ]

        if self.profile and self.profile.autofix_policy.allowed_actions:
            if action_type not in self.profile.autofix_policy.allowed_actions and action_type != "manual_guide":
                return []

        return [
            FixAction(
                action_id=f"act-{uuid.uuid4().hex[:10]}",
                action_type=action_type,
                target_uid=entity.uid,
                params=params or {},
                require_confirm=require_confirm,
                description=description,
            )
        ]

    def build_issue(
        self,
        *,
        rule_id: str,
        rule_layer: RuleLayer,
        discipline: Discipline,
        default_severity: Severity,
        title: str,
        description: str,
        entities: list[DrawingEntity],
        related_entities: list[DrawingEntity] | None = None,
        fix_actions: list[FixAction] | None = None,
        code_reference: str | None = None,
        suggestion: str | None = None,
        sheet_id: str | None = None,
        doc_id: str | None = None,
        doc_name: str | None = None,
        highlight_bboxes: list[tuple[float, float, float, float]] | None = None,
        source_anchors: list[SourceAnchor] | None = None,
    ) -> ReviewIssue:
        """统一构造 ReviewIssue 并自动附加豁免状态。"""
        primary = entities[0] if entities else None
        exemption = self.check_exemption(rule_id, primary) if primary is not None else None
        resolved_sheet_id = sheet_id or (primary.sheet_id if primary else None)
        resolved_doc_id, resolved_doc_name = self._resolve_doc_source(
            doc_id=doc_id,
            doc_name=doc_name,
            sheet_id=resolved_sheet_id,
            primary=primary,
        )
        resolved_bboxes = highlight_bboxes if highlight_bboxes is not None else [e.bbox for e in entities]

        resolved_anchors = source_anchors
        if resolved_anchors is None and entities:
            resolved_anchors = []
            for idx, ent in enumerate(entities[:6]):
                box = resolved_bboxes[idx] if idx < len(resolved_bboxes) else ent.bbox
                excerpt = ""
                if ent.text_info is not None and ent.text_info.plain_text:
                    excerpt = ent.text_info.plain_text.splitlines()[0].strip()[:80]
                elif ent.handle:
                    excerpt = f"图元 {ent.handle}（{ent.layer}）"
                resolved_anchors.append(
                    SourceAnchor(
                        label="原文出处" if len(entities) == 1 else f"涉及条文 {idx + 1}",
                        excerpt=excerpt,
                        uid=ent.uid,
                        bbox=box,
                    )
                )

        return ReviewIssue(
            issue_id=f"iss-{uuid.uuid4().hex[:12]}",
            rule_id=rule_id,
            rule_layer=rule_layer,
            discipline=discipline,
            severity=self.get_severity(rule_id, default_severity),
            doc_id=resolved_doc_id,
            doc_name=resolved_doc_name,
            sheet_id=resolved_sheet_id,
            title=title,
            description=description,
            code_reference=code_reference,
            suggestion=suggestion,
            target_uids=[e.uid for e in entities],
            related_uids=[e.uid for e in (related_entities or [])],
            highlight_bboxes=resolved_bboxes,
            source_anchors=resolved_anchors or [],
            is_exempted=exemption is not None,
            exemption_reason=exemption.reason if exemption else None,
            fix_actions=fix_actions or [],
        )

    def _resolve_doc_source(
        self,
        *,
        doc_id: str | None,
        doc_name: str | None,
        sheet_id: str | None,
        primary: DrawingEntity | None,
    ) -> tuple[str | None, str | None]:
        if doc_id is not None:
            return doc_id, doc_name
        if sheet_id and sheet_id in self.sheet_doc_map:
            return self.sheet_doc_map[sheet_id]
        if primary is not None and primary.uid in self.entity_doc_map:
            return self.entity_doc_map[primary.uid]
        if not self.is_cross_file:
            return self.snapshot.doc_id, self.snapshot.doc_name
        return None, None


class BaseRule(ABC):
    """审查规则抽象基类。"""

    rule_id: str
    rule_layer: RuleLayer
    discipline: Discipline

    @abstractmethod
    def evaluate(self, ctx: RuleContext) -> list[ReviewIssue]:
        """执行规则并返回发现的问题列表。"""
