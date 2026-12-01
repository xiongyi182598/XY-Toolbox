"""本地审查内核启动器：默认监听 127.0.0.1:8765，供 CAD 插件伴随调用。"""

from __future__ import annotations

import sys
import tempfile
from pathlib import Path

# pythonw.exe 无控制台模式下 stdout/stderr 为 None，会导致 uvicorn 日志格式化崩溃，需重定向到临时日志文件
if sys.stdout is None or sys.stderr is None:
    log_path = Path(tempfile.gettempdir()) / "review_engine_server.log"
    log_file = open(log_path, "a", encoding="utf-8", buffering=1)
    if sys.stdout is None:
        sys.stdout = log_file
    if sys.stderr is None:
        sys.stderr = log_file

ROOT = Path(__file__).resolve().parent
PYDEPS = ROOT / ".pydeps"
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))
if PYDEPS.exists() and str(PYDEPS) not in sys.path:
    sys.path.insert(0, str(PYDEPS))

import uvicorn  # noqa: E402

if __name__ == "__main__":
    uvicorn.run("app.main:app", host="127.0.0.1", port=8765, reload=False, use_colors=False)
