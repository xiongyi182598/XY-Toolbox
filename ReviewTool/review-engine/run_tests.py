"""本地测试启动器：自动兼容系统 Python 与 .pydeps 隔离依赖目录。"""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PYDEPS = ROOT / ".pydeps"
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))
if PYDEPS.exists() and str(PYDEPS) not in sys.path:
    sys.path.insert(0, str(PYDEPS))

import pytest  # noqa: E402

if __name__ == "__main__":
    raise SystemExit(pytest.main(["-v", str(ROOT / "tests"), *sys.argv[1:]]))
