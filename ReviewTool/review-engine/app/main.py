"""FastAPI 应用入口。"""

from __future__ import annotations

from fastapi import FastAPI

from app.api.routes import router

app = FastAPI(
    title="施工图智能审查内核 (review-engine)",
    version="0.1.0",
    description="支持 CAD 插件伴随运行与 Web 服务端集群部署的统一审图引擎",
)
app.include_router(router)
