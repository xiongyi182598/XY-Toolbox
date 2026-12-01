"""核心审查引擎调度器。"""

from __future__ import annotations

import time
import uuid

from app.core.normalizer import SnapshotNormalizer
from app.core.profile_loader import ProfileRegistry
from app.rules.base import BaseRule, RuleContext
from app.rules.l0_hygiene import (
    ByLayerRule,
    DegenerateAndDuplicateLineRule,
    FakeDimensionOverrideRule,
    FontAndGarbledTextRule,
    LayerPlacementRule,
    UnclosedBoundaryRule,
    ZeroElevationRule,
)
from app.rules.l1_catalog import (
    CatalogDrawingNoConsistencyRule,
    CatalogSequenceRule,
    CoverAndStageConsistencyRule,
)
from app.rules.l1_cross_ref import DetailCalloutClosureRule, TitleBlockConsistencyRule
from app.rules.l1_text_notes import (
    NotesBasicTextCheckRule,
    NotesClauseSequenceRule,
    ObsoleteStandardReferenceRule,
    SemanticSectionAuditRule,
    SemanticTextProofreadRule,
)
from app.schemas import DrawingSnapshot, ExemptionRecord, ReviewIssue, ReviewResult, ReviewSummary


class ReviewEngine:
    """无状态审查内核：标准化快照 -> 执行分层规则 -> 聚合统计结果。"""

    def __init__(self, profile_registry: ProfileRegistry | None = None) -> None:
        self._profiles = profile_registry or ProfileRegistry()
        self._normalizer = SnapshotNormalizer()
        self._rules: list[BaseRule] = [
            # L1 核心业务规则优先执行（封面/目录/图号/索引/说明/作废国标）
            CatalogSequenceRule(),
            CatalogDrawingNoConsistencyRule(),
            CoverAndStageConsistencyRule(),
            TitleBlockConsistencyRule(),
            DetailCalloutClosureRule(),
            NotesClauseSequenceRule(),
            NotesBasicTextCheckRule(),
            ObsoleteStandardReferenceRule(),
            SemanticTextProofreadRule(),
            SemanticSectionAuditRule(),
            # L0 制图清洁度规则
            ByLayerRule(),
            LayerPlacementRule(),
            ZeroElevationRule(),
            DegenerateAndDuplicateLineRule(),
            FakeDimensionOverrideRule(),
            FontAndGarbledTextRule(),
            UnclosedBoundaryRule(),
        ]

    @property
    def profiles(self) -> ProfileRegistry:
        return self._profiles

    def run(
        self,
        snapshot: DrawingSnapshot,
        exemptions: list[ExemptionRecord] | None = None,
    ) -> ReviewResult:
        """执行一次完整的图纸审查并返回 ReviewResult。"""
        start = time.perf_counter()

        profile = self._profiles.get(snapshot.profile_id)
        normalized = self._normalizer.normalize(snapshot, profile)
        exemption_map = {
            (rec.rule_id, rec.target_uid): rec
            for rec in (exemptions or [])
        }
        ctx = RuleContext(snapshot=normalized, profile=profile, exemptions=exemption_map)

        all_issues: list[ReviewIssue] = []
        for rule in self._rules:
            all_issues.extend(rule.evaluate(ctx))

        summary = self._build_summary(all_issues)
        elapsed_ms = round((time.perf_counter() - start) * 1000.0, 2)

        return ReviewResult(
            review_id=f"rev-{uuid.uuid4().hex[:12]}",
            doc_id=snapshot.doc_id,
            profile_id=profile.profile_id if profile else snapshot.profile_id,
            elapsed_ms=elapsed_ms,
            summary=summary,
            issues=all_issues,
        )

    @staticmethod
    def _build_summary(issues: list[ReviewIssue]) -> ReviewSummary:
        active = [i for i in issues if not i.is_exempted]
        return ReviewSummary(
            total_issues=len(active),
            error_count=sum(1 for i in active if i.severity == "error"),
            warning_count=sum(1 for i in active if i.severity == "warning"),
            info_count=sum(1 for i in active if i.severity == "info"),
            exempted_count=sum(1 for i in issues if i.is_exempted),
            autofixable_count=sum(
                1
                for i in active
                if any(a.action_type != "manual_guide" for a in i.fix_actions)
            ),
        )
