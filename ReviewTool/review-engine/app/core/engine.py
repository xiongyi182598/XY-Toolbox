"""核心审查引擎调度器。"""

from __future__ import annotations

import threading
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
from app.rules.l1_interior_notes import (
    InteriorClauseCompletenessRule,
    InteriorConstructionDetailRule,
    InteriorFireAndMaterialGradeRule,
    InteriorStandardApplicabilityRule,
    MaterialCombustionGradeRule,
)
from app.rules.l1_text_notes import (
    NotesBasicTextCheckRule,
    NotesClauseSequenceRule,
    ObsoleteStandardReferenceRule,
    SemanticSectionAuditRule,
    SemanticTextProofreadRule,
)
from app.rules.l2_geometry_mep import CeilingDeviceClearanceRule, CeilingDeviceCollisionRule
from app.rules.l2_schedule_consistency import ScheduleConsistencyRule, ScheduleQuantityRule
from app.schemas import (
    CrossFileDocSummary,
    DrawingEntity,
    DrawingSnapshot,
    ExemptionRecord,
    ReviewIssue,
    ReviewResult,
    ReviewSummary,
    SheetFrame,
)

CROSS_FILE_RULE_IDS: frozenset[str] = frozenset(
    {"L1-CAT-001", "L1-CAT-002", "L1-CAT-003", "L1-REF-001", "L1-REF-003"}
)


class ProjectSessionStore:
    """线程安全的项目级多文件快照会话缓存（支持按 doc_id 增量更新）。"""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._projects: dict[str, dict[str, DrawingSnapshot]] = {}

    def upsert_snapshot(self, project_id: str, snapshot: DrawingSnapshot) -> list[dict[str, object]]:
        with self._lock:
            bucket = self._projects.setdefault(project_id, {})
            bucket[snapshot.doc_id] = snapshot
            return self._summarize_bucket(bucket)

    def get_snapshots(self, project_id: str) -> list[DrawingSnapshot]:
        with self._lock:
            bucket = self._projects.get(project_id, {})
            return list(bucket.values())

    def list_doc_metas(self, project_id: str) -> list[dict[str, object]]:
        with self._lock:
            bucket = self._projects.get(project_id, {})
            return self._summarize_bucket(bucket)

    def remove_snapshot(self, project_id: str, doc_id: str) -> bool:
        with self._lock:
            bucket = self._projects.get(project_id)
            if not bucket or doc_id not in bucket:
                return False
            del bucket[doc_id]
            return True

    def clear_project(self, project_id: str) -> bool:
        with self._lock:
            return self._projects.pop(project_id, None) is not None

    @staticmethod
    def _summarize_bucket(bucket: dict[str, DrawingSnapshot]) -> list[dict[str, object]]:
        return [
            {
                "doc_id": snap.doc_id,
                "doc_name": snap.doc_name,
                "sheet_count": len(snap.sheets),
                "entity_count": len(snap.entities),
                "profile_id": snap.profile_id,
            }
            for snap in bucket.values()
        ]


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
            InteriorStandardApplicabilityRule(),
            InteriorClauseCompletenessRule(),
            InteriorFireAndMaterialGradeRule(),
            SemanticTextProofreadRule(),
            SemanticSectionAuditRule(),
            # L2 跨表/图面/构造做法一致性核对
            ScheduleConsistencyRule(),
            ScheduleQuantityRule(),
            MaterialCombustionGradeRule(),
            InteriorConstructionDetailRule(),
            CeilingDeviceCollisionRule(),
            CeilingDeviceClearanceRule(),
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
            review_mode="single",
            profile_id=profile.profile_id if profile else snapshot.profile_id,
            elapsed_ms=elapsed_ms,
            summary=summary,
            issues=all_issues,
        )

    def run_cross_file(
        self,
        snapshots: list[DrawingSnapshot],
        exemptions: list[ExemptionRecord] | None = None,
        project_id: str = "cross-file",
        profile_id: str | None = None,
    ) -> ReviewResult:
        """执行多文件（多 DWG）跨文件联合审查：单图规则隔离执行 + 目录/图号/索引跨图联合闭环。"""
        start = time.perf_counter()
        if not snapshots:
            return ReviewResult(
                review_id=f"rev-{uuid.uuid4().hex[:12]}",
                doc_id=project_id,
                review_mode="cross_file",
                profile_id=profile_id,
                elapsed_ms=0.0,
                summary=self._build_summary([]),
                doc_summaries=[],
                issues=[],
            )

        resolved_profile_id = profile_id or next((s.profile_id for s in snapshots if s.profile_id), None)
        profile = self._profiles.get(resolved_profile_id)
        exemption_map = {
            (rec.rule_id, rec.target_uid): rec
            for rec in (exemptions or [])
        }

        normalized_list = [
            self._normalizer.normalize(snap, self._profiles.get(snap.profile_id) or profile)
            for snap in snapshots
        ]

        # 检测不同 DWG 之间是否存在重名 sheet_id，避免聚合时串图
        sheet_id_owners: dict[str, set[str]] = {}
        for snap in normalized_list:
            for sh in snap.sheets:
                sheet_id_owners.setdefault(sh.sheet_id, set()).add(snap.doc_id)
        colliding_sids = {sid for sid, owners in sheet_id_owners.items() if len(owners) > 1}

        sheet_doc_map: dict[str, tuple[str, str]] = {}
        entity_doc_map: dict[str, tuple[str, str]] = {}
        merged_sheets: list[SheetFrame] = []
        merged_entities: list[DrawingEntity] = []
        merged_layers = []
        seen_layer_names: set[str] = set()
        tb_uids: set[str] = set()

        all_issues: list[ReviewIssue] = []

        for snap in normalized_list:
            sid_remap: dict[str, str] = {}
            for sh in snap.sheets:
                new_sid = f"{snap.doc_id}::{sh.sheet_id}" if sh.sheet_id in colliding_sids else sh.sheet_id
                sid_remap[sh.sheet_id] = new_sid
                sh.sheet_id = new_sid
                sh.doc_id = snap.doc_id
                sh.doc_name = snap.doc_name
                sheet_doc_map[new_sid] = (snap.doc_id, snap.doc_name)
                if sh.title_block_uid:
                    tb_uids.add(sh.title_block_uid)
                merged_sheets.append(sh)

            for ent in snap.entities:
                if ent.sheet_id and ent.sheet_id in sid_remap:
                    ent.sheet_id = sid_remap[ent.sheet_id]
                entity_doc_map[ent.uid] = (snap.doc_id, snap.doc_name)

            for layer in snap.layers:
                if layer.name not in seen_layer_names:
                    seen_layer_names.add(layer.name)
                    merged_layers.append(layer)

            # 单图内规则隔离执行
            single_ctx = RuleContext(
                snapshot=snap,
                profile=self._profiles.get(snap.profile_id) or profile,
                exemptions=exemption_map,
                is_cross_file=False,
                sheet_doc_map=sheet_doc_map,
                entity_doc_map=entity_doc_map,
            )
            for rule in self._rules:
                if rule.rule_id in CROSS_FILE_RULE_IDS:
                    continue
                all_issues.extend(rule.evaluate(single_ctx))

            # 仅提取跨文件规则所需的语义实体（文字、块、表格、图框、索引），避免海量纯几何图元拖慢聚合
            for ent in snap.entities:
                if (
                    ent.text_info is not None
                    or ent.block_info is not None
                    or ent.table_info is not None
                    or ent.semantic_role in ("title_block", "detail_callout", "table")
                    or ent.uid in tb_uids
                ):
                    merged_entities.append(ent)

        merged_snapshot = DrawingSnapshot(
            doc_id=project_id,
            doc_name=f"跨文件联合审查（{len(normalized_list)} 个文件）",
            profile_id=resolved_profile_id,
            metadata=normalized_list[0].metadata,
            layers=merged_layers,
            sheets=merged_sheets,
            entities=merged_entities,
        )
        cross_ctx = RuleContext(
            snapshot=merged_snapshot,
            profile=profile,
            exemptions=exemption_map,
            is_cross_file=True,
            sheet_doc_map=sheet_doc_map,
            entity_doc_map=entity_doc_map,
        )
        for rule in self._rules:
            if rule.rule_id in CROSS_FILE_RULE_IDS:
                all_issues.extend(rule.evaluate(cross_ctx))

        summary = self._build_summary(all_issues)
        doc_summaries = self._build_doc_summaries(normalized_list, all_issues)
        elapsed_ms = round((time.perf_counter() - start) * 1000.0, 2)

        return ReviewResult(
            review_id=f"rev-{uuid.uuid4().hex[:12]}",
            doc_id=project_id,
            review_mode="cross_file",
            profile_id=profile.profile_id if profile else resolved_profile_id,
            elapsed_ms=elapsed_ms,
            summary=summary,
            doc_summaries=doc_summaries,
            issues=all_issues,
        )

    @staticmethod
    def _build_doc_summaries(
        snapshots: list[DrawingSnapshot],
        issues: list[ReviewIssue],
    ) -> list[CrossFileDocSummary]:
        result: list[CrossFileDocSummary] = []
        for snap in snapshots:
            doc_issues = [i for i in issues if not i.is_exempted and i.doc_id == snap.doc_id]
            result.append(
                CrossFileDocSummary(
                    doc_id=snap.doc_id,
                    doc_name=snap.doc_name,
                    sheet_count=len(snap.sheets),
                    issue_count=len(doc_issues),
                    error_count=sum(1 for i in doc_issues if i.severity == "error"),
                    warning_count=sum(1 for i in doc_issues if i.severity == "warning"),
                    info_count=sum(1 for i in doc_issues if i.severity == "info"),
                )
            )
        return result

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
