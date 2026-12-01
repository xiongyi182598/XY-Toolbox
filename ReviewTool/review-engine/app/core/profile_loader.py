"""企业标准 Profile 加载与管理。"""

from __future__ import annotations

import json
from pathlib import Path

from app.schemas import TenantProfile

def _resolve_default_profiles_dir() -> Path:
    here = Path(__file__).resolve()
    candidates = [
        here.parents[2] / "profiles",  # 部署包形态: review-engine/profiles
        here.parents[3] / "profiles",  # 源码仓形态: 审图工具/profiles
    ]
    for c in candidates:
        if c.exists():
            return c
    return candidates[1]


DEFAULT_PROFILES_DIR = _resolve_default_profiles_dir()


class ProfileRegistry:
    """从磁盘加载并缓存 TenantProfile 模板。"""

    def __init__(self, profiles_dir: Path | None = None) -> None:
        self._profiles_dir = profiles_dir or DEFAULT_PROFILES_DIR
        self._cache: dict[str, TenantProfile] = {}
        self.reload()

    def reload(self) -> None:
        """重新扫描目录加载全部 JSON Profile。"""
        self._cache.clear()
        if not self._profiles_dir.exists():
            return
        for path in sorted(self._profiles_dir.glob("*.json")):
            data = json.loads(path.read_text(encoding="utf-8"))
            profile = TenantProfile.model_validate(data)
            self._cache[profile.profile_id] = profile

    def list_profiles(self) -> list[TenantProfile]:
        """返回已加载的全部模板。"""
        return list(self._cache.values())

    def get(self, profile_id: str | None) -> TenantProfile | None:
        """按 ID 获取模板；未指定时回退到第一个可用模板。"""
        if profile_id and profile_id in self._cache:
            return self._cache[profile_id]
        if profile_id is None and self._cache:
            return self._cache.get("default-interior-cn") or next(iter(self._cache.values()))
        return None
