"""规范入库辅助工具：从 gf.cabr-fire.com 总目录页或本地 PDF 自动提取 StandardsMap.json 条目（人工核对后入库）。"""

from __future__ import annotations

import argparse
import html
import json
import re
import ssl
import sys
import urllib.request
from pathlib import Path
from typing import Any

CHAPTER_RE = re.compile(r"^(\d+(?:\.\d+){1,2})\s+(.+)$")
SECTION_TEXT_RE = re.compile(r"^\s*(\d+\.\d+)\s+([^\r\n]{2,40})$", re.MULTILINE)
ARTICLE_LINK_RE = re.compile(
    r'<a[^>]+href=["\'](?P<href>(?:article-\d+\.htm|list-\d+\.htm))["\'][^>]*>(?P<text>[\s\S]*?)</a>',
    re.IGNORECASE,
)


def _fetch_html(url: str) -> str:
    ctx = ssl.create_default_context()
    req = urllib.request.Request(
        url,
        headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) XYToolbox-Ingest/1.0"},
    )
    with urllib.request.urlopen(req, timeout=20, context=ctx) as resp:
        return resp.read().decode("utf-8", errors="ignore")


def extract_from_html_toc(toc_url: str) -> dict[str, Any]:
    """抓取 gf.cabr-fire.com 总目录 list-xxxx.htm 中的章节 -> article-xxxxx.htm 映射。"""
    raw = _fetch_html(toc_url)
    title_m = re.search(r"<title>([^<]+)</title>", raw, re.IGNORECASE)
    raw_title = html.unescape(title_m.group(1)).split("-")[0].strip() if title_m else ""

    clauses: dict[str, dict[str, Any]] = {}
    base = "https://gf.cabr-fire.com/"
    for m in ARTICLE_LINK_RE.finditer(raw):
        href = m.group("href").strip()
        if not href.lower().startswith("article-"):
            continue
        text = re.sub(r"<[^>]+>", " ", m.group("text"))
        text = re.sub(r"\s+", " ", html.unescape(text)).strip()
        cm = CHAPTER_RE.match(text)
        if not cm:
            continue
        chap_no, chap_title = cm.group(1), cm.group(2).strip()
        clauses[chap_no] = {
            "html": base + href,
            "label": f"{chap_no} {chap_title}",
        }

    return {
        "name": raw_title,
        "html_toc": toc_url,
        "clauses": clauses,
    }


def _is_toc_page(text: str, page_idx: int) -> bool:
    """判断是否为目录页（跳过前几页的目次页或含大量点线的目录页）。"""
    if page_idx <= 1:
        return True
    head = text[:300]
    if "目 次" in head or "目录" in head:
        return True
    dot_lines = sum(1 for line in text.splitlines() if "...." in line or "····" in line)
    return dot_lines >= 4


def extract_from_pdf(pdf_path: Path) -> dict[str, dict[str, Any]]:
    """解析 PDF 正文章标题首次出现的物理页码（跳过目录页）。"""
    pages_text: list[str] = []

    try:
        import fitz  # PyMuPDF

        with fitz.open(str(pdf_path)) as doc:
            pages_text = [page.get_text("text") or "" for page in doc]
    except ImportError:
        try:
            from pypdf import PdfReader

            reader = PdfReader(str(pdf_path))
            pages_text = [(p.extract_text() or "") for p in reader.pages]
        except ImportError:
            raise RuntimeError(
                "未检测到 PyMuPDF (fitz) 或 pypdf，无法解析本地 PDF 页码；请先运行 `pip install pypdf` 后重试。"
            )

    clauses: dict[str, dict[str, Any]] = {}
    for idx, text in enumerate(pages_text, start=1):
        if _is_toc_page(text, idx):
            continue
        for m in SECTION_TEXT_RE.finditer(text):
            sec_no, sec_title = m.group(1).strip(), m.group(2).strip()
            if "...." in sec_title or "····" in sec_title:
                continue
            if sec_no not in clauses:
                clauses[sec_no] = {
                    "pdf_page": idx,
                    "label": f"{sec_no} {sec_title}",
                }
    return clauses


def main() -> int:
    parser = argparse.ArgumentParser(description="生成 StandardsMap.json 标准条目（人工核对后入库）")
    parser.add_argument("--code", required=True, help="归一化标准号，例如 GB50016-2014")
    parser.add_argument("--name", default="", help="标准名称，例如 建筑设计防火规范")
    parser.add_argument("--html-toc", default="", help="gf.cabr-fire.com 总目录地址，例如 https://gf.cabr-fire.com/list-991.htm")
    parser.add_argument("--pdf", default="", help="本地 PDF 文件路径（可选，需安装 pypdf 或 fitz）")
    parser.add_argument("--pdf-url", default="", help="在线 PDF 直链（可选）")
    args = parser.parse_args()

    entry: dict[str, Any] = {
        "code": args.code.strip().upper(),
        "name": args.name.strip(),
        "local_pdf": f"{args.code.strip().upper()}.pdf",
        "clauses": {},
    }
    if args.pdf_url:
        entry["pdf_url"] = args.pdf_url.strip()

    if args.html_toc:
        toc_data = extract_from_html_toc(args.html_toc.strip())
        if not entry["name"] and toc_data.get("name"):
            entry["name"] = toc_data["name"]
        entry["html_toc"] = toc_data["html_toc"]
        entry["clauses"].update(toc_data["clauses"])

    if args.pdf:
        pdf_clauses = extract_from_pdf(Path(args.pdf))
        for k, v in pdf_clauses.items():
            if k in entry["clauses"]:
                entry["clauses"][k]["pdf_page"] = v["pdf_page"]
            else:
                entry["clauses"][k] = v

    print(json.dumps({entry["code"]: entry}, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
