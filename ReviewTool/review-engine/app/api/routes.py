"""REST API 路由定义：健康检查、图纸审查与 Profile 模板查询。"""

from __future__ import annotations

from fastapi import APIRouter, HTTPException
from pydantic import BaseModel, Field

from app.core.engine import ProjectSessionStore, ReviewEngine
from app.core.llm_proofreader import (
    DEFAULT_BASE_URL,
    DEFAULT_MODEL,
    LlmConfig,
    get_config_path,
    load_llm_config,
    lookup_standard_clause,
    mask_api_key,
    save_llm_config,
    test_llm_connection,
)
from app.schemas import DrawingSnapshot, ExemptionRecord, ReviewResult, TenantProfile

router = APIRouter()
_engine = ReviewEngine()
_session_store = ProjectSessionStore()


class ReviewRequest(BaseModel):
    """审查请求载荷，支持携带项目级豁免白名单。"""

    snapshot: DrawingSnapshot
    exemptions: list[ExemptionRecord] = Field(default_factory=list)


class CrossFileReviewRequest(BaseModel):
    """跨文件联合审查请求载荷（无状态批量直传）。"""

    project_id: str = "cross-file"
    profile_id: str | None = None
    snapshots: list[DrawingSnapshot] = Field(default_factory=list)
    exemptions: list[ExemptionRecord] = Field(default_factory=list)


class ProjectReviewRequest(BaseModel):
    """基于已缓存项目会话的跨文件审查触发载荷。"""

    profile_id: str | None = None
    exemptions: list[ExemptionRecord] = Field(default_factory=list)


class ProjectSnapshotsResponse(BaseModel):
    """项目会话中已缓存的 DWG 快照清单。"""

    project_id: str
    doc_count: int
    documents: list[dict[str, object]]


class LlmConfigUpdatePayload(BaseModel):
    """本地大模型语义校对配置更新载荷。"""

    enabled: bool = False
    base_url: str = DEFAULT_BASE_URL
    api_key: str | None = None
    model: str = DEFAULT_MODEL


class LlmConfigView(BaseModel):
    """返回给插件前端的脱敏大模型配置视图。"""

    enabled: bool
    base_url: str
    model: str
    has_api_key: bool
    api_key_masked: str
    config_path: str


class LlmTestResult(BaseModel):
    """大模型连通性测试结果。"""

    ok: bool
    message: str
    model: str


class StandardLookupRequest(BaseModel):
    """工程规范条文溯源查询请求。"""

    standard_ref: str
    issue_context: str = ""


class StandardLookupResponse(BaseModel):
    """工程规范条文原文/要点及外部跳转链接响应。"""

    standard_ref: str
    standard_code: str
    clause_hint: str
    standard_title: str
    status_note: str
    clause_text: str
    related_clauses: str
    openstd_url: str
    search_url: str
    from_ai: bool


@router.get("/health")
def health_check() -> dict[str, str]:
    """服务健康探针。"""
    return {"status": "ok", "schema_version": "1.0.0"}


@router.get("/v1/profiles", response_model=list[TenantProfile])
def list_profiles() -> list[TenantProfile]:
    """列出内核已加载的所有企业标准 Profile。"""
    return _engine.profiles.list_profiles()


@router.get("/v1/profiles/{profile_id}", response_model=TenantProfile)
def get_profile(profile_id: str) -> TenantProfile:
    """获取指定 ID 的 Profile 配置。"""
    profile = _engine.profiles.get(profile_id)
    if profile is None:
        raise HTTPException(status_code=404, detail=f"未找到标准模板: {profile_id}")
    return profile


@router.post("/v1/review", response_model=ReviewResult)
def review_drawing(payload: ReviewRequest) -> ReviewResult:
    """对标准化图纸快照执行 L0~L3 审查并返回问题与修复指令。"""
    return _engine.run(payload.snapshot, exemptions=payload.exemptions)


@router.post("/v1/review/cross-file", response_model=ReviewResult)
def review_cross_file(payload: CrossFileReviewRequest) -> ReviewResult:
    """对多个 DWG 快照执行跨文件联合审查（单图隔离 + 目录/图号/索引跨图闭环）。"""
    return _engine.run_cross_file(
        payload.snapshots,
        exemptions=payload.exemptions,
        project_id=payload.project_id,
        profile_id=payload.profile_id,
    )


@router.post("/v1/projects/{project_id}/snapshots", response_model=ProjectSnapshotsResponse)
def upsert_project_snapshot(project_id: str, snapshot: DrawingSnapshot) -> ProjectSnapshotsResponse:
    """逐个上传或更新项目会话中的单个 DWG 快照（按 doc_id 覆盖）。"""
    docs = _session_store.upsert_snapshot(project_id, snapshot)
    return ProjectSnapshotsResponse(project_id=project_id, doc_count=len(docs), documents=docs)


@router.get("/v1/projects/{project_id}/snapshots", response_model=ProjectSnapshotsResponse)
def list_project_snapshots(project_id: str) -> ProjectSnapshotsResponse:
    """查询项目会话中已缓存的 DWG 快照清单。"""
    docs = _session_store.list_doc_metas(project_id)
    return ProjectSnapshotsResponse(project_id=project_id, doc_count=len(docs), documents=docs)


@router.delete("/v1/projects/{project_id}/snapshots/{doc_id}")
def delete_project_snapshot(project_id: str, doc_id: str) -> dict[str, object]:
    """从项目会话中移除指定 DWG 快照。"""
    removed = _session_store.remove_snapshot(project_id, doc_id)
    if not removed:
        raise HTTPException(status_code=404, detail=f"项目 [{project_id}] 中未找到文档: {doc_id}")
    return {"ok": True, "project_id": project_id, "doc_id": doc_id}


@router.delete("/v1/projects/{project_id}")
def clear_project_session(project_id: str) -> dict[str, object]:
    """清空指定项目会话的快照缓存。"""
    cleared = _session_store.clear_project(project_id)
    return {"ok": True, "project_id": project_id, "cleared": cleared}


@router.post("/v1/projects/{project_id}/review", response_model=ReviewResult)
def review_project_session(project_id: str, payload: ProjectReviewRequest | None = None) -> ReviewResult:
    """对项目会话内已缓存的所有 DWG 执行跨文件联合审查。"""
    snapshots = _session_store.get_snapshots(project_id)
    if not snapshots:
        raise HTTPException(status_code=404, detail=f"项目 [{project_id}] 尚未上传任何图纸快照")
    req = payload or ProjectReviewRequest()
    return _engine.run_cross_file(
        snapshots,
        exemptions=req.exemptions,
        project_id=project_id,
        profile_id=req.profile_id,
    )


@router.get("/v1/llm-config", response_model=LlmConfigView)
def get_llm_config() -> LlmConfigView:
    """查询当前大模型语义校对配置（Key 自动脱敏）。"""
    cfg = load_llm_config()
    return LlmConfigView(
        enabled=cfg.enabled,
        base_url=cfg.base_url,
        model=cfg.model,
        has_api_key=bool(cfg.api_key),
        api_key_masked=mask_api_key(cfg.api_key),
        config_path=str(get_config_path()),
    )


@router.post("/v1/llm-config", response_model=LlmConfigView)
def update_llm_config(payload: LlmConfigUpdatePayload) -> LlmConfigView:
    """更新并持久化保存大模型语义校对配置；未传新 Key 时保留现有 Key。"""
    current = load_llm_config()
    new_key = payload.api_key.strip() if payload.api_key is not None and payload.api_key.strip() else current.api_key
    # 若前端回传的是脱敏掩码（含 ****），保留原 Key
    if payload.api_key and "****" in payload.api_key:
        new_key = current.api_key
    updated = LlmConfig(
        enabled=payload.enabled,
        base_url=(payload.base_url or DEFAULT_BASE_URL).strip() or DEFAULT_BASE_URL,
        api_key=new_key,
        model=(payload.model or DEFAULT_MODEL).strip() or DEFAULT_MODEL,
        timeout_seconds=current.timeout_seconds,
        batch_size=current.batch_size,
        max_unique_lines=current.max_unique_lines,
        max_concurrency=current.max_concurrency,
    )
    save_llm_config(updated)
    return LlmConfigView(
        enabled=updated.enabled,
        base_url=updated.base_url,
        model=updated.model,
        has_api_key=bool(updated.api_key),
        api_key_masked=mask_api_key(updated.api_key),
        config_path=str(get_config_path()),
    )


@router.post("/v1/llm-config/test", response_model=LlmTestResult)
def test_llm_config(payload: LlmConfigUpdatePayload | None = None) -> LlmTestResult:
    """测试当前或临时传入的 Agnes / OpenAI 兼容接口连通性。"""
    current = load_llm_config()
    if payload is not None:
        key_val = payload.api_key.strip() if payload.api_key and "****" not in payload.api_key else current.api_key
        probe_cfg = LlmConfig(
            enabled=True,
            base_url=(payload.base_url or current.base_url).strip(),
            api_key=key_val,
            model=(payload.model or current.model).strip(),
            timeout_seconds=current.timeout_seconds,
        )
    else:
        probe_cfg = current
    ok, msg = test_llm_connection(probe_cfg)
    return LlmTestResult(ok=ok, message=msg, model=probe_cfg.model)


@router.post("/v1/standard-lookup", response_model=StandardLookupResponse)
def standard_lookup(payload: StandardLookupRequest) -> StandardLookupResponse:
    """查询引用规范的正式条文出处、核心控制要求及外部权威检索网址。"""
    data = lookup_standard_clause(payload.standard_ref, payload.issue_context)
    return StandardLookupResponse(**data)
