"""REST API 路由定义：健康检查、图纸审查与 Profile 模板查询。"""

from __future__ import annotations

from fastapi import APIRouter, HTTPException
from pydantic import BaseModel, Field

from app.core.engine import ReviewEngine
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


class ReviewRequest(BaseModel):
    """审查请求载荷，支持携带项目级豁免白名单。"""

    snapshot: DrawingSnapshot
    exemptions: list[ExemptionRecord] = Field(default_factory=list)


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
