"""大模型语义校对客户端（支持 Agnes AI / OpenAI 兼容接口）、本地配置与结果缓存。"""

from __future__ import annotations

import hashlib
import json
import os
import re
import threading
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any, Callable

import httpx

DEFAULT_BASE_URL = "https://apihub.agnes-ai.com/v1"
DEFAULT_MODEL = "agnes-3.0-flash"
PROMPT_VERSION = "v2"

_CJK_CHAR_RE = re.compile(r"[\u4e00-\u9fff]")
_CODE_FENCE_RE = re.compile(r"^```(?:json)?\s*|\s*```$", re.IGNORECASE)
_THINK_BLOCK_RE = re.compile(r"<think>.*?</think>", re.DOTALL | re.IGNORECASE)
_JSON_ARRAY_RE = re.compile(r"\[.*\]", re.DOTALL)
_JSON_OBJECT_RE = re.compile(r"\{.*\}", re.DOTALL)

# 跳过纯图签元信息/标准列表等无需送审的噪音行
_SKIP_TITLEBLOCK_RE = re.compile(
    r"^(?:建设单位|工程名称|工程编号|子项名称|图纸名称|审定|审核|校对|设计|制图|日期|图别|图名|图号)\s*[:：]"
)
_SKIP_PURE_STD_RE = re.compile(r"^[《〈].+[》〉]\s*(?:GB|JGJ|DB|CECS|CJJ)\b", re.IGNORECASE)

_CACHE_LOCK = threading.Lock()


def get_user_config_dir() -> Path:
    """获取与 C# ExemptionStore 对齐的本地用户配置目录（%LOCALAPPDATA%\\XY_ReviewTool）。"""
    local_app = os.environ.get("LOCALAPPDATA")
    if local_app:
        return Path(local_app) / "XY_ReviewTool"
    return Path.home() / ".xy_review_tool"


def get_config_path() -> Path:
    return get_user_config_dir() / "llm_config.json"


def get_cache_path() -> Path:
    return get_user_config_dir() / "llm_cache.json"


@dataclass
class LlmConfig:
    """大模型语义校对配置（默认兼容 Agnes AI）。"""

    enabled: bool = False
    base_url: str = DEFAULT_BASE_URL
    api_key: str = ""
    model: str = DEFAULT_MODEL
    timeout_seconds: float = 45.0
    batch_size: int = 25
    max_unique_lines: int = 250
    max_concurrency: int = 4


def ensure_default_config_file(path: Path | None = None) -> Path:
    """若本地配置文件不存在，生成未填 Key 的默认模板文件，方便用户直接填写或通过面板修改。"""
    cfg_path = path or get_config_path()
    if not cfg_path.exists():
        try:
            cfg_path.parent.mkdir(parents=True, exist_ok=True)
            template = asdict(LlmConfig())
            cfg_path.write_text(json.dumps(template, ensure_ascii=False, indent=2), encoding="utf-8")
        except OSError:
            pass
    return cfg_path


def load_llm_config(config_path: Path | None = None) -> LlmConfig:
    """按 环境变量 > 用户目录配置文件 > 引擎目录回退配置 的顺序加载配置。"""
    primary = config_path or get_config_path()
    ensure_default_config_file(primary)

    fallback = Path(__file__).resolve().parents[2] / "llm_config.json"
    raw: dict[str, Any] = {}
    for candidate in (fallback, primary):
        if candidate.exists():
            try:
                loaded = json.loads(candidate.read_text(encoding="utf-8"))
                if isinstance(loaded, dict):
                    # 仅用非空字段覆盖，避免未填 Key 的默认模板覆盖掉另一个配置文件里已填好的 Key
                    for k, v in loaded.items():
                        if k == "api_key" and not str(v or "").strip():
                            continue
                        raw[k] = v
            except (OSError, json.JSONDecodeError):
                pass

    cfg = LlmConfig(
        enabled=bool(raw.get("enabled", False)),
        base_url=str(raw.get("base_url") or DEFAULT_BASE_URL).strip() or DEFAULT_BASE_URL,
        api_key=str(raw.get("api_key") or "").strip(),
        model=str(raw.get("model") or DEFAULT_MODEL).strip() or DEFAULT_MODEL,
        timeout_seconds=max(float(raw.get("timeout_seconds") or 45.0), 45.0),
        batch_size=max(1, min(int(raw.get("batch_size") or 25), 50)),
        max_unique_lines=max(10, min(int(raw.get("max_unique_lines") or 250), 1000)),
        max_concurrency=max(1, min(int(raw.get("max_concurrency") or 4), 8)),
    )

    # 环境变量显式覆盖
    env_enabled = os.environ.get("REVIEW_LLM_ENABLED")
    if env_enabled is not None:
        cfg.enabled = env_enabled.strip().lower() in ("1", "true", "yes", "on")
    env_key = os.environ.get("AGNES_API_KEY") or os.environ.get("REVIEW_LLM_API_KEY")
    if env_key is not None and env_key.strip():
        cfg.api_key = env_key.strip()
    env_url = os.environ.get("REVIEW_LLM_BASE_URL")
    if env_url is not None and env_url.strip():
        cfg.base_url = env_url.strip()
    env_model = os.environ.get("REVIEW_LLM_MODEL")
    if env_model is not None and env_model.strip():
        cfg.model = env_model.strip()

    return cfg


def save_llm_config(cfg: LlmConfig, config_path: Path | None = None) -> Path:
    """持久化保存大模型配置到用户本地目录。"""
    target = config_path or get_config_path()
    target.parent.mkdir(parents=True, exist_ok=True)
    data = asdict(cfg)
    target.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    return target


def mask_api_key(key: str) -> str:
    if not key:
        return ""
    if len(key) <= 8:
        return "*" * len(key)
    return f"{key[:4]}{'*' * min(len(key) - 8, 12)}{key[-4:]}"


def is_candidate_semantic_line(line: str) -> bool:
    """筛选包含足够中文语义的句子，跳过图号、管径、表格数值与纯标题元数据。"""
    clean = line.strip()
    if len(clean) < 5 or len(clean) > 280:
        return False
    cjk_count = len(_CJK_CHAR_RE.findall(clean))
    if cjk_count < 4:
        return False
    if _SKIP_TITLEBLOCK_RE.match(clean) or _SKIP_PURE_STD_RE.match(clean):
        return False
    return True


@dataclass(frozen=True)
class SemanticFinding:
    """大模型返回并经原文校验通过的语义纠错结果。"""

    category: str  # "typo" | "logic"
    wrong: str
    right: str
    reason: str
    code_reference: str = ""


@dataclass(frozen=True)
class SectionAuditFinding:
    """整段说明逻辑冲突与规范漏项审校结果。"""

    category: str  # "conflict" | "omission" | "logic"
    anchor_id: int
    anchor_text: str
    related_id: int | None
    related_text: str
    title: str
    reason: str
    code_reference: str
    suggestion: str
    wrong: str
    right: str


def _make_cache_key(model: str, line: str, *, namespace: str = PROMPT_VERSION) -> str:
    digest = hashlib.sha256(line.encode("utf-8")).hexdigest()[:16]
    return f"{namespace}|{model}|{digest}"


def _load_cache(cache_path: Path) -> dict[str, list[dict[str, str]]]:
    if not cache_path.exists():
        return {}
    try:
        data = json.loads(cache_path.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (OSError, json.JSONDecodeError):
        return {}


def _save_cache(cache_path: Path, cache: dict[str, list[dict[str, str]]]) -> None:
    try:
        cache_path.parent.mkdir(parents=True, exist_ok=True)
        # 控制缓存上限，防止无限膨胀
        if len(cache) > 5000:
            trimmed_keys = list(cache.keys())[-3500:]
            cache = {k: cache[k] for k in trimmed_keys}
        cache_path.write_text(json.dumps(cache, ensure_ascii=False), encoding="utf-8")
    except OSError:
        pass


_SYSTEM_PROMPT = """你是一位资深的建筑与室内施工图审图专家，专门审查施工图文字说明和标注中的中文错别字与语义逻辑错误。

请对输入的编号句子逐条判断，仅报告**确凿无疑**的以下两类问题：
1. "typo"：同音错别字、错用词（例如"成品冷裤"应为"成品冷库"、"预留电味"应为"电位"、"消火拴"应为"消火栓"、"隔强"应为"隔墙"）。
2. "logic"：明显病句、缺字导致语意不通、或施工要求在工程常识上自相矛盾（例如"卫生间吊顶采用不防潮普通石膏板"、"防火门常开且无闭门器"）。

严格排除以下情况（绝不误报）：
- 不要挑剔标点习惯、同义词或行业常见惯用写法（如"应"与"须"、"详见大样"与"详见节点图"、"消防栓"与"消火栓"）。
- 不要把 CAD 自动拆行或左右分栏换行当成病句/缺字（例如行尾停在"等级为"、"要符合第"、"（氡、甲醛、苯"等明显是排版换行续写）。
- 不要把工程习惯简写或厚度单位当成错误（如"1.3厚"、"3厚"、"2道"、"预留洞"、"找平"、"C20"、"DN15"、"FM乙0923"）。
- 不要怀疑人名、公司名、地方专有名词（如"和林格尔"、"呼和浩特"）。
- `wrong` 必须**一字不差地逐字出现在原句中**；如果没有确凿错误，不要输出该句！

输出格式：只返回严格 JSON 数组，不要附带任何解释文字。若全部句子均无问题，返回 `[]`。
若该句涉及明确的现行工程国家/行业标准依据（如荷载组合 S≤R、防潮防火材料要求等），可附带 `code_reference`（规范全称+编号+已确认章节，不确定具体细则条号时切勿编造，无明确规范关联则留空 `""`）。
每条格式：
{"id": 0, "category": "typo", "wrong": "冷裤", "right": "冷库", "reason": "同音错字，应为成品冷库", "code_reference": ""}"""


def _parse_llm_findings(raw_content: str, batch_lines: list[str]) -> dict[int, list[SemanticFinding]]:
    """从模型响应中容错解析 JSON，并校验 wrong 确实存在于对应原句中。"""
    cleaned = _THINK_BLOCK_RE.sub("", raw_content).strip()
    cleaned = _CODE_FENCE_RE.sub("", cleaned).strip()
    if not cleaned.startswith("["):
        m = _JSON_ARRAY_RE.search(cleaned)
        if not m:
            return {}
        cleaned = m.group(0)

    try:
        items = json.loads(cleaned)
    except json.JSONDecodeError:
        return {}
    if not isinstance(items, list):
        return {}

    parsed: dict[int, list[SemanticFinding]] = {}
    for item in items:
        if not isinstance(item, dict):
            continue
        idx = item.get("id")
        wrong = str(item.get("wrong") or "").strip()
        right = str(item.get("right") or "").strip()
        category = str(item.get("category") or "typo").strip().lower()
        reason = str(item.get("reason") or "").strip()
        code_ref = str(item.get("code_reference") or "").strip()
        if not isinstance(idx, int) or not (0 <= idx < len(batch_lines)):
            continue
        if len(wrong) < 2 or not right or wrong == right:
            continue
        src = batch_lines[idx]
        if wrong not in src:
            continue
        if category not in ("typo", "logic"):
            category = "logic" if len(wrong) >= 8 else "typo"
        parsed.setdefault(idx, []).append(
            SemanticFinding(
                category=category,
                wrong=wrong,
                right=right,
                reason=reason or f"建议将 \"{wrong}\" 修正为 \"{right}\"",
                code_reference=code_ref,
            )
        )
    return parsed


def _call_chat_completions(
    cfg: LlmConfig,
    messages: list[dict[str, str]],
    *,
    max_tokens: int = 1200,
    client_factory: Callable[..., httpx.Client] | None = None,
) -> str:
    endpoint = cfg.base_url.rstrip("/") + "/chat/completions"
    headers = {
        "Authorization": f"Bearer {cfg.api_key}",
        "Content-Type": "application/json",
    }
    payload = {
        "model": cfg.model,
        "messages": messages,
        "temperature": 0.0,
        "max_tokens": max_tokens,
    }
    factory = client_factory or httpx.Client
    last_exc: Exception | None = None
    for attempt in range(2):
        try:
            with factory(timeout=cfg.timeout_seconds) as client:
                resp = client.post(endpoint, headers=headers, json=payload)
                if resp.status_code in (429, 502, 503, 504) and attempt == 0:
                    continue
                resp.raise_for_status()
                data = resp.json()
            break
        except httpx.TimeoutException as exc:
            last_exc = exc
            if attempt == 0:
                continue
            raise
    else:
        if last_exc is not None:
            raise last_exc
        data = {}
    choices = data.get("choices") or []
    if not choices:
        return ""
    msg = choices[0].get("message") or {}
    return str(msg.get("content") or "")


def test_llm_connection(
    cfg: LlmConfig,
    *,
    client_factory: Callable[..., httpx.Client] | None = None,
) -> tuple[bool, str]:
    """验证当前配置与 API Key 是否可正常连通并获得模型响应。"""
    if not cfg.api_key.strip():
        return False, "请先填写 API Key。"
    try:
        reply = _call_chat_completions(
            cfg,
            [{"role": "user", "content": "请回复 OK"}],
            max_tokens=16,
            client_factory=client_factory,
        )
        if reply.strip():
            return True, f"连接成功（模型 {cfg.model} 响应正常）"
        return False, "接口返回空响应，请检查模型名称或网关地址。"
    except httpx.HTTPStatusError as exc:
        code = exc.response.status_code
        detail = exc.response.text[:160].strip()
        return False, f"接口返回 HTTP {code}: {detail}"
    except Exception as exc:
        return False, f"连接失败：{exc}"


def proofread_lines(
    unique_lines: list[str],
    *,
    cfg: LlmConfig | None = None,
    cache_path: Path | None = None,
    client_factory: Callable[..., httpx.Client] | None = None,
) -> dict[str, list[SemanticFinding]]:
    """对去重后的中文句子列表执行批量语义校对（带磁盘缓存与安全降级）。"""
    config = cfg or load_llm_config()
    if not config.enabled or not config.api_key.strip() or not unique_lines:
        return {}

    cpath = cache_path or get_cache_path()
    results: dict[str, list[SemanticFinding]] = {}
    uncached: list[str] = []

    with _CACHE_LOCK:
        cache = _load_cache(cpath)
        for line in unique_lines[: config.max_unique_lines]:
            key = _make_cache_key(config.model, line)
            if key in cache:
                findings = [
                    SemanticFinding(
                        category=str(d.get("category", "typo")),
                        wrong=str(d.get("wrong", "")),
                        right=str(d.get("right", "")),
                        reason=str(d.get("reason", "")),
                        code_reference=str(d.get("code_reference", "")),
                    )
                    for d in cache[key]
                    if d.get("wrong") and d.get("wrong") in line and d.get("right")
                ]
                if findings:
                    results[line] = findings
            else:
                uncached.append(line)

    if not uncached:
        return results

    batches = [
        uncached[i : i + config.batch_size]
        for i in range(0, len(uncached), config.batch_size)
    ]

    def _run_batch(batch: list[str]) -> tuple[list[str], dict[int, list[SemanticFinding]], bool]:
        numbered = "\n".join(f"{idx}: {txt}" for idx, txt in enumerate(batch))
        messages = [
            {"role": "system", "content": _SYSTEM_PROMPT},
            {"role": "user", "content": f"请审查以下施工图文字：\n{numbered}"},
        ]
        try:
            content = _call_chat_completions(cfg=config, messages=messages, client_factory=client_factory)
            return batch, _parse_llm_findings(content, batch), True
        except Exception:
            return batch, {}, False

    batch_outputs: list[tuple[list[str], dict[int, list[SemanticFinding]], bool]] = []
    if len(batches) == 1 or config.max_concurrency <= 1:
        for b in batches:
            batch_outputs.append(_run_batch(b))
    else:
        with ThreadPoolExecutor(max_workers=min(config.max_concurrency, len(batches))) as pool:
            futs = [pool.submit(_run_batch, b) for b in batches]
            for fut in as_completed(futs):
                batch_outputs.append(fut.result())

    new_cache_entries: dict[str, list[dict[str, str]]] = {}
    for batch, parsed_map, ok in batch_outputs:
        if not ok:
            continue
        for idx, line in enumerate(batch):
            f_list = parsed_map.get(idx, [])
            key = _make_cache_key(config.model, line)
            new_cache_entries[key] = [asdict(f) for f in f_list]
            if f_list:
                results[line] = f_list

    if new_cache_entries:
        with _CACHE_LOCK:
            cache = _load_cache(cpath)
            cache.update(new_cache_entries)
            _save_cache(cpath, cache)

    return results


SECTION_PROMPT_VERSION = "sec-v4"
_STD_CODE_NORM_RE = re.compile(
    r"(?<![A-Za-z0-9])((?:GB/?T?|JGJ/?T?|CJJ/?T?|CECS|DB\d+/?T?)\s*[-－]?\s*\d{3,6}(?:[-－]\d{2,4})?)(?![0-9A-Za-z.\-])",
    re.IGNORECASE,
)

_SECTION_SYSTEM_PROMPT = """你是一位资深的建筑、室内装修与机电施工图审图总工，负责对整段或跨区域汇总的施工图技术说明进行**工程逻辑冲突**与**关键做法/现行规范漏项**审查。

请结合输入中提供的【图纸已引用规范】和编号条款，仅报告**确凿无疑、具有工程实际危害或设计依据矛盾**的三类问题：
1. "conflict"（前后或跨表技术矛盾）：
   - 同一部位/通用要求前后自相矛盾（例如：总则写"严禁使用木龙骨"，后文吊顶写"采用防腐木龙骨"；或一处写"甲级防火门"，另一处同部位写"乙级防火门"或"普通木门"；或防水等级、防火等级、管材规格相互打架）。
   - 注意：不同房间、不同区域或不同楼层本就会采用不同做法（如卫生间贴地砖、办公区铺地胶），**绝不能**把不同区域的合理差异误报为矛盾！
2. "omission"（关键构造或现行强制规范漏项）：
   - 出现特定专业或高风险场所（如成品冷库、人防出入口、机房气体灭火、消火栓/喷淋系统、地下室/卫生间/屋面防水、无障碍设施、公共空间消防疏散等），但整段/全图明显缺失对应关键安全构造说明（如冷库缺失防冻胀保温/门防结露/内开应急防反锁提示；卫生间或屋面做法表缺失防水层；防火墙穿管缺失防火封堵说明等），或明显漏引核心现行国家强制性通用规范（如《建筑防火通用规范》GB 55037-2022、《消防设施通用规范》GB 55036-2022、《建筑与市政工程防水通用规范》GB 55030-2022、《民用建筑通用规范》GB 55031-2022）。
   - 严格核对【图纸已引用规范】清单：**已在清单中出现过的规范编号绝不能再报“漏引”**！
3. "logic"（跨行或参数常识失真）：
   - 明显违背工程常识或施工可执行性的参数错误（例如“3mm厚C20细石混凝土垫层”、“DN15消火栓立管”、“非阻燃木饰面用于A级防火疏散走道”）。

条文引用来源要求（非常重要）：
- 凡涉及国家或行业标准/强制条文的问题，必须在 `code_reference` 中写明**《规范全称》标准编号 + 具体条文号或章节**（例如：`《建筑防火通用规范》GB 55037-2022 第6章` 或 `《建筑内部装修设计防火规范》GB 50222-2017 第4.0.1条`），并在 `reason` 或 `suggestion` 中一并阐明**正确的条文引用来源及其核心控制要求**。
- **严谨原则**：只写你确定无疑的条文号；若对具体到小数点的子条号不够确定，请只写出确认的**规范全称 + 编号 + 章/节**（如“第4章”“第3.2节”“相关强制性条文”），**严禁编造或猜测具体条文号**！
- **现行有效国标基准清单（防幻觉约束）**：以下标准均为现行有效版本，严禁将它们误判为过时，也严禁编造不存在的更新年份：
  - 全文强制通用规范：《建筑防火通用规范》GB 55037-2022、《消防设施通用规范》GB 55036-2022、《民用建筑通用规范》GB 55031-2022、《建筑与市政工程防水通用规范》GB 55030-2022、《建筑与市政工程无障碍通用规范》GB 55019-2021、《建筑节能与可再生能源利用通用规范》GB 55015-2021、《建筑电气与智能化通用规范》GB 55024-2022、《住宅项目规范》GB 55038-2025
  - 常用现行配套标准：《建筑内部装修设计防火规范》GB 50222-2017、《民用建筑工程室内环境污染控制标准》GB 50325-2020（含2023局部修订）、《民用建筑设计统一标准》GB 50352-2019、《建筑装饰装修工程质量验收标准》GB 50210-2018、《建筑设计防火规范》GB 50016-2014（2018年版）、《建筑照明设计标准》GB/T 50034-2024、《民用建筑电气设计标准》GB 51348-2019

严格排除（绝不误报）：
- 不要挑剔行文风格、排版顺序或不同功能分区的正常做法差异。
- 不要对已经满足最高或通用强制指标的表述吹毛求疵（例如已注明“应急照明持续供电/放电时间≥90min”已覆盖 1.5h 要求，不要反过来报未区分0.5h/1.0h）。
- 不要把 CAD 拆行排版导致的句子跨行断开（某行末尾停在半句、下一行紧接着续写）当成缺字或语义残缺；应将相邻连续行合起来理解完整句意。
- `anchor_id` 必须是输入编号中真实存在的整数；`related_id` 若填写也必须是另一个真实存在且不同于 `anchor_id` 的整数，否则设为 null。
- 只有在能确定给出精确原位替换短语时才填写 `wrong` 和 `right`（且 `wrong` 必须一字不差出现在 `anchor_id` 对应行中）；若属于整体缺失或需人工复核的矛盾，请把 `wrong` 和 `right` 留空 `""`，把建议写在 `suggestion` 中。
- 若本段文字工程逻辑自洽、无确凿冲突或明显漏项，请务必返回空数组 `[]`。

输出格式：只返回严格 JSON 数组，不要附带任何解释。
每条格式示例：
{"category": "conflict", "anchor_id": 12, "related_id": 2, "title": "吊顶龙骨做法与总则禁用要求矛盾", "reason": "第2条总则明确严禁使用木龙骨，但第12条造型吊顶注明采用防腐木龙骨。依据《建筑内部装修设计防火规范》GB 50222-2017 第4章及《建筑防火通用规范》GB 55037-2022，装修材料燃烧性能等级须满足对应部位限值要求。", "code_reference": "《建筑内部装修设计防火规范》GB 50222-2017 第4章；《建筑防火通用规范》GB 55037-2022", "suggestion": "建议将造型吊顶统一修改为轻钢龙骨等A级不燃基层材料，并对照 GB 50222-2017 复核顶棚装修耐火等级。", "wrong": "防腐木龙骨", "right": "轻钢龙骨"}"""


def _norm_std_token(code: str) -> str:
    return re.sub(r"[\s\-－/]+", "", code).upper()


def _parse_section_findings(
    raw_content: str,
    lines: list[str],
    existing_standards: list[str],
) -> list[SectionAuditFinding]:
    """容错解析整段审校 JSON，严格校验行号、引号防幻觉及已引用规范过滤。"""
    cleaned = _THINK_BLOCK_RE.sub("", raw_content).strip()
    cleaned = _CODE_FENCE_RE.sub("", cleaned).strip()
    if not cleaned.startswith("["):
        m = _JSON_ARRAY_RE.search(cleaned)
        if not m:
            return []
        cleaned = m.group(0)

    try:
        items = json.loads(cleaned)
    except json.JSONDecodeError:
        return []
    if not isinstance(items, list):
        return []

    existing_norm = {_norm_std_token(s) for s in existing_standards if s}
    findings: list[SectionAuditFinding] = []
    seen_keys: set[tuple[str, int, int | None, str]] = set()

    for item in items:
        if not isinstance(item, dict):
            continue
        anchor_id = item.get("anchor_id")
        if not isinstance(anchor_id, int) or not (0 <= anchor_id < len(lines)):
            continue
        anchor_text = lines[anchor_id]

        raw_rel = item.get("related_id")
        related_id: int | None = None
        related_text = ""
        if isinstance(raw_rel, int) and 0 <= raw_rel < len(lines) and raw_rel != anchor_id:
            related_id = raw_rel
            related_text = lines[related_id]

        category = str(item.get("category") or "logic").strip().lower()
        if category not in ("conflict", "omission", "logic"):
            category = "conflict" if related_id is not None else "logic"

        title = str(item.get("title") or "").strip()
        reason = str(item.get("reason") or "").strip()
        code_ref = str(item.get("code_reference") or "").strip()
        suggestion = str(item.get("suggestion") or "").strip()
        if not title or not reason:
            continue

        # 确定性过滤：若报告“漏引/缺失某规范”且该规范编号已在全图中出现，则丢弃该条误报
        if category == "omission" and code_ref:
            ref_tokens = {_norm_std_token(m.group(1)) for m in _STD_CODE_NORM_RE.finditer(code_ref)}
            if ref_tokens and ref_tokens.issubset(existing_norm) and any(
                kw in (title + reason) for kw in ("未引", "漏引", "缺少规范", "未见引用", "规范缺失")
            ):
                continue

        wrong = str(item.get("wrong") or "").strip()
        right = str(item.get("right") or "").strip()
        if wrong and (len(wrong) < 2 or not right or wrong == right or wrong not in anchor_text):
            wrong = ""
            right = ""

        dedup_key = (category, anchor_id, related_id, title)
        if dedup_key in seen_keys:
            continue
        seen_keys.add(dedup_key)

        findings.append(
            SectionAuditFinding(
                category=category,
                anchor_id=anchor_id,
                anchor_text=anchor_text,
                related_id=related_id,
                related_text=related_text,
                title=title,
                reason=reason,
                code_reference=code_ref,
                suggestion=suggestion or reason,
                wrong=wrong,
                right=right,
            )
        )
    return findings


def audit_sections(
    sections: list[list[str]],
    *,
    existing_standards: list[str] | None = None,
    cfg: LlmConfig | None = None,
    cache_path: Path | None = None,
    client_factory: Callable[..., httpx.Client] | None = None,
) -> dict[int, list[SectionAuditFinding]]:
    """对多个上下文文本块并发执行工程逻辑冲突与规范漏项审校（带磁盘缓存与安全降级）。"""
    config = cfg or load_llm_config()
    if not config.enabled or not config.api_key.strip() or not sections:
        return {}

    stds = sorted({s.strip() for s in (existing_standards or []) if s and s.strip()})
    std_summary = "、".join(stds[:40]) if stds else "（图纸未识别到显式国标编号）"

    cpath = cache_path or get_cache_path()
    results: dict[int, list[SectionAuditFinding]] = {}
    uncached: list[tuple[int, list[str], str]] = []

    with _CACHE_LOCK:
        cache = _load_cache(cpath)
        for sec_idx, sec_lines in enumerate(sections):
            if not sec_lines:
                continue
            payload_sig = std_summary + "\n" + "\n".join(sec_lines)
            ckey = _make_cache_key(config.model, payload_sig, namespace=SECTION_PROMPT_VERSION)
            if ckey in cache:
                parsed: list[SectionAuditFinding] = []
                for d in cache[ckey]:
                    aid = d.get("anchor_id")
                    if not isinstance(aid, int) or not (0 <= aid < len(sec_lines)):
                        continue
                    rid = d.get("related_id")
                    if not isinstance(rid, int) or not (0 <= rid < len(sec_lines)) or rid == aid:
                        rid = None
                    wrong = str(d.get("wrong") or "")
                    right = str(d.get("right") or "")
                    if wrong and (wrong not in sec_lines[aid] or not right or wrong == right):
                        wrong = ""
                        right = ""
                    parsed.append(
                        SectionAuditFinding(
                            category=str(d.get("category") or "logic"),
                            anchor_id=aid,
                            anchor_text=sec_lines[aid],
                            related_id=rid,
                            related_text=sec_lines[rid] if rid is not None else "",
                            title=str(d.get("title") or ""),
                            reason=str(d.get("reason") or ""),
                            code_reference=str(d.get("code_reference") or ""),
                            suggestion=str(d.get("suggestion") or ""),
                            wrong=wrong,
                            right=right,
                        )
                    )
                if parsed:
                    results[sec_idx] = parsed
            else:
                uncached.append((sec_idx, sec_lines, ckey))

    if not uncached:
        return results

    def _run_section(item: tuple[int, list[str], str]) -> tuple[int, str, list[SectionAuditFinding], bool]:
        sec_idx, sec_lines, ckey = item
        numbered = "\n".join(f"{i}: {txt}" for i, txt in enumerate(sec_lines))
        user_msg = (
            f"【图纸已引用规范】\n{std_summary}\n\n"
            f"【待审施工图说明/做法片段】\n{numbered}"
        )
        messages = [
            {"role": "system", "content": _SECTION_SYSTEM_PROMPT},
            {"role": "user", "content": user_msg},
        ]
        try:
            content = _call_chat_completions(
                cfg=config,
                messages=messages,
                max_tokens=1600,
                client_factory=client_factory,
            )
            return sec_idx, ckey, _parse_section_findings(content, sec_lines, stds), True
        except Exception:
            return sec_idx, ckey, [], False

    outputs: list[tuple[int, str, list[SectionAuditFinding], bool]] = []
    if len(uncached) == 1 or config.max_concurrency <= 1:
        for item in uncached:
            outputs.append(_run_section(item))
    else:
        with ThreadPoolExecutor(max_workers=min(config.max_concurrency, len(uncached))) as pool:
            futs = [pool.submit(_run_section, item) for item in uncached]
            for fut in as_completed(futs):
                outputs.append(fut.result())

    outputs.sort(key=lambda x: x[0])
    new_cache_entries: dict[str, list[dict[str, Any]]] = {}
    for sec_idx, ckey, found, ok in outputs:
        if not ok:
            continue
        new_cache_entries[ckey] = [asdict(f) for f in found]
        if found:
            results[sec_idx] = found

    if new_cache_entries:
        with _CACHE_LOCK:
            cache = _load_cache(cpath)
            cache.update(new_cache_entries)
            _save_cache(cpath, cache)

    return results


STANDARD_LOOKUP_VERSION = "std-v2"
_CLAUSE_HINT_RE = re.compile(r"(第\s*[0-9一二三四五六七八九十]+(?:\.\d+)*\s*[章节条款]|表\s*\d+(?:\.\d+)*|附录\s*[A-Z])")

_BUILTIN_STANDARD_NOTES: dict[str, tuple[str, str, str, str]] = {
    "GB550372022": (
        "《建筑防火通用规范》GB 55037-2022",
        "现行国家全文强制性工程建设规范（2023-06-01 实施），已替代原 GB 50016 等规范中的防火强制性条文。",
        "涵盖建筑总平面布局、耐火等级与耐火极限、防火分隔与装修材料燃烧性能、安全疏散（含门开启方向、防反锁及应急措施）、消防救援及消防用电（如应急照明连续供电时间要求）等强制控制指标。",
        "关联《建筑内部装修设计防火规范》GB 50222-2017、《消防设施通用规范》GB 55036-2022。",
    ),
    "GB550362022": (
        "《消防设施通用规范》GB 55036-2022",
        "现行国家全文强制性工程建设规范（2023-03-01 实施），替代原各专业消防设计规范中的强条。",
        "规定消防给水与消火栓系统、自动喷水灭火系统、火灾自动报警与应急广播、防烟排烟及建筑灭火器配置等系统性能、联动控制与管材设置要求。",
        "关联《建筑防火通用规范》GB 55037-2022、《消防应急照明和疏散指示系统技术标准》GB 51309-2018。",
    ),
    "GB550302022": (
        "《建筑与市政工程防水通用规范》GB 55030-2022",
        "现行国家全文强制性工程建设规范（2023-04-01 实施），统一替代原屋面、地下、室内防水规范强条。",
        "明确规定工程防水等级、设计工作年限、防水做法层数与材料厚度要求；第 5 章对屋面、有水房间及外墙等部位的排水坡度、防水层涂刷高度与泛水上翻做法作出强制限定。",
        "关联《住宅室内防水工程技术标准》JGJ/T 298-2013、《屋面工程技术规范》GB 50345-2012。",
    ),
    "GB550312022": (
        "《民用建筑通用规范》GB 55031-2022",
        "现行国家全文强制性工程建设规范（2023-03-01 实施），整合替代《民用建筑设计通则》GB 50352 原强条。",
        "规定民用建筑场地安全、防滑地面、楼梯护栏防护、门窗安全、无障碍通行基本净宽与设施配置等通用强制要求。",
        "关联《民用建筑设计统一标准》GB 50352-2019、《建筑与市政工程无障碍通用规范》GB 55019-2021。",
    ),
    "GB502222017": (
        "《建筑内部装修设计防火规范》GB 50222-2017",
        "现行国家标准（替代 GB 50222-95 / 2001），装修防火强条须同时对照 GB 55037-2022 执行。",
        "按建筑物类别与使用部位分别规定顶棚、墙面、地面、隔断及固定家具装修材料的最低燃烧性能等级（A / B1 / B2），第 4 章为一般民用建筑通用分级规定。",
        "关联《建筑防火通用规范》GB 55037-2022 装修防火规定。",
    ),
    "GB500382005": (
        "《人民防空地下室设计规范》GB 50038-2005",
        "现行国家标准，规定防空地下室建筑、结构、暖通、给排水与电气防护设计要求。",
        "第 3 章（建筑设计）与第 4 章重点规定人防出入口防护密闭门与密闭门设置、门槛及通道净宽尺寸、防毒通道、洗消及防护等级封堵要求。",
        "关联《人民防空工程设计防火规范》GB 50098-2009。",
    ),
    "GB550192021": (
        "《建筑与市政工程无障碍通用规范》GB 55019-2021",
        "现行国家全文强制性工程建设规范，已统一替代原 GB 50763-2012 强制性条文。",
        "规定无障碍出入口坡度、轮椅回转空间（直径不小于 1500mm）、无障碍卫生间尺寸与抓杆配置、无障碍电梯轿厢与盲文按钮高度等强制指标。",
        "关联《民用建筑通用规范》GB 55031-2022。",
    ),
    "GB550012021": (
        "《工程结构通用规范》GB 55001-2021",
        "现行国家全文强制性工程建设规范，替代原结构荷载与可靠性标准强制条文。",
        "规定结构承载能力极限状态基本表达式（荷载效应设计值 S 不应大于结构抗力设计值 R，即 S ≤ R）及各类荷载分项系数、组合值系数。",
        "关联《建筑结构可靠性设计统一标准》GB 50068-2018。",
    ),
}

_STANDARD_LOOKUP_PROMPT = """你是一位权威的建筑与室内工程规范检索顾问。用户正在核查施工图问题涉及的国家/行业标准条文，请给出客观、准确、可溯源的条文依据说明。

准确性强约束（严禁编造或张冠李戴）：
- 《建筑内部装修设计防火规范》GB 50222-2017 为现行强制性国家标准（2018-04-01 实施，替代 GB 50222-95），严禁误称为推荐性标准；
- 《民用建筑通用规范》编号为 GB 55031-2022，严禁写成 GB 55033；
- 《建筑防火通用规范》编号为 GB 55037-2022，《消防设施通用规范》编号为 GB 55036-2022；
- 凡编号为 GB（非 GB/T）的标准均不得称为推荐性标准。

输出要求：只返回严格 JSON 对象，不要包含 Markdown 代码块之外的多余解释：
{
  "standard_title": "《规范全称》标准编号（如《建筑与市政工程防水通用规范》GB 55030-2022）",
  "status_note": "现行效力状态与废止/替代沿革说明（如是否现行全文强制规范、何时实施、替代了哪部旧规范）",
  "clause_text": "涉及章节或具体条文的原文要求与核心强制控制参数；如对逐字原文或末位条号不完全确定，请如实写明“核心条文要点（请对照正式出版文本核验）：...”并说明确定无疑的指标，严禁编造具体条号或虚构原文。",
  "related_clauses": "相关专业（建筑/结构/给排水/暖通/电气/室内装修）配合执行的关联规范及条文"
}"""


def lookup_standard_clause(
    standard_ref: str,
    issue_context: str = "",
    *,
    cfg: LlmConfig | None = None,
    cache_path: Path | None = None,
    client_factory: Callable[..., httpx.Client] | None = None,
) -> dict[str, Any]:
    """查询工程规范条文的正式出处、核心指标及外部官网/全文搜索链接（支持缓存与离线兜底）。"""
    from urllib.parse import quote_plus

    clean_ref = standard_ref.strip()
    m_code = _STD_CODE_NORM_RE.search(clean_ref)
    std_code = re.sub(r"\s+", " ", m_code.group(1)).strip().upper() if m_code else clean_ref
    m_clause = _CLAUSE_HINT_RE.search(clean_ref)
    clause_hint = re.sub(r"\s+", "", m_clause.group(1)) if m_clause else ""

    openstd_url = f"https://openstd.samr.gov.cn/bzgk/gb/std_list?p.p2={quote_plus(std_code)}"
    search_kw = f"{std_code} {clause_hint} 条文 原文".strip()
    search_url = f"https://www.baidu.com/s?wd={quote_plus(search_kw)}"

    norm_key = _norm_std_token(std_code)
    builtin = _BUILTIN_STANDARD_NOTES.get(norm_key)

    config = cfg or load_llm_config()
    if config.enabled and config.api_key.strip() and clean_ref:
        cpath = cache_path or get_cache_path()
        sig = f"{clean_ref}\n{issue_context.strip()[:240]}"
        ckey = _make_cache_key(config.model, sig, namespace=STANDARD_LOOKUP_VERSION)
        with _CACHE_LOCK:
            cache = _load_cache(cpath)
            cached_val = cache.get(ckey)
        if isinstance(cached_val, dict) and cached_val.get("clause_text"):
            return {
                "standard_ref": clean_ref,
                "standard_code": std_code,
                "clause_hint": clause_hint,
                "standard_title": str(cached_val.get("standard_title") or clean_ref),
                "status_note": str(cached_val.get("status_note") or ""),
                "clause_text": str(cached_val.get("clause_text") or ""),
                "related_clauses": str(cached_val.get("related_clauses") or ""),
                "openstd_url": openstd_url,
                "search_url": search_url,
                "from_ai": True,
            }

        user_prompt = (
            f"请查询并返回以下工程规范的条文依据与原文要点：\n"
            f"规范引用：{clean_ref}\n"
            f"审图问题上下文：{issue_context.strip()[:400] or '施工图合规核查'}"
        )
        try:
            raw = _call_chat_completions(
                cfg=config,
                messages=[
                    {"role": "system", "content": _STANDARD_LOOKUP_PROMPT},
                    {"role": "user", "content": user_prompt},
                ],
                max_tokens=1100,
                client_factory=client_factory,
            )
            cleaned = _THINK_BLOCK_RE.sub("", raw).strip()
            cleaned = _CODE_FENCE_RE.sub("", cleaned).strip()
            if not cleaned.startswith("{"):
                m_obj = _JSON_OBJECT_RE.search(cleaned)
                if m_obj:
                    cleaned = m_obj.group(0)
            parsed = json.loads(cleaned)
            if isinstance(parsed, dict) and str(parsed.get("clause_text") or "").strip():
                payload = {
                    "standard_title": str(parsed.get("standard_title") or clean_ref).strip(),
                    "status_note": str(parsed.get("status_note") or "").strip(),
                    "clause_text": str(parsed.get("clause_text") or "").strip(),
                    "related_clauses": str(parsed.get("related_clauses") or "").strip(),
                }
                with _CACHE_LOCK:
                    cache = _load_cache(cpath)
                    cache[ckey] = payload  # type: ignore[assignment]
                    _save_cache(cpath, cache)
                return {
                    "standard_ref": clean_ref,
                    "standard_code": std_code,
                    "clause_hint": clause_hint,
                    "openstd_url": openstd_url,
                    "search_url": search_url,
                    "from_ai": True,
                    **payload,
                }
        except Exception:
            pass

    if builtin is not None:
        title, status_note, clause_text, related = builtin
    else:
        title = clean_ref or std_code
        status_note = "请点击下方按钮前往国家标准公开平台或在线检索正式条文文本，也可绑定本地规范 PDF 目录直接打开原件。"
        clause_text = f"当前引用的标准为 {clean_ref}（{clause_hint or '通用章节'}）。未启用在线 AI 条文解析或暂未收录于内置离线摘要。"
        related = "建议同时核对相关专业的全文强制性工程建设通用规范（GB 550xx 系列）。"

    return {
        "standard_ref": clean_ref,
        "standard_code": std_code,
        "clause_hint": clause_hint,
        "standard_title": title,
        "status_note": status_note,
        "clause_text": clause_text,
        "related_clauses": related,
        "openstd_url": openstd_url,
        "search_url": search_url,
        "from_ai": False,
    }
