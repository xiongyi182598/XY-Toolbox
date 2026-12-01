# 核心审查内核（review-engine）

独立于 CAD 宿主的施工图审查服务端，采用 **Python 3.11+ / FastAPI** 构建。支持单机本地伴随进程模式与云端 Docker 集群模式，同时为 CAD 插件端与未来 Web 端提供同构 RESTful API。

## 规划模块结构

```text
review-engine/
├── pyproject.toml                 # 依赖与代码规范（FastAPI / Pydantic v2 / Shapely / NetworkX）
├── app/
│   ├── main.py                    # FastAPI 入口与生命周期管理
│   ├── api/                       # /v1/review, /v1/profiles, /v1/exemptions 接口路由
│   ├── schemas/                   # Pydantic v2 模型（与根目录 schemas/*.schema.json 严格对齐）
│   ├── core/
│   │   ├── normalizer.py          # 非标图层/块名/物料编码映射到统一本体（Profile 驱动）
│   │   ├── spatial_index.py       # R-Tree 空间索引与分幅图框隔离器
│   │   └── geometry.py            # 净距、碰撞、平行墙体配对、疏散折线 Visibility Graph
│   ├── rules/
│   │   ├── l0_hygiene/            # L0 制图规范与清洁度规则
│   │   ├── l1_cross_ref/          # L1 索引闭环、门窗表、材料表双向核对
│   │   ├── l2_domain/             # L2 建筑强条与室内深化逻辑规则
│   │   └── l3_mep_coord/          # L3 综合天花与机电末端协同规则
│   ├── ai/                        # 可选 AI 增强层：冷启动映射、VLM 兜底、规范 RAG 建议
│   └── exemptions/                # 项目级误报白名单与几何哈希比对器
└── tests/                         # 基于 JSON 快照（fixtures）的零 CAD 依赖纯单测
```

## 关键工程约束

1. **几何零幻觉原则**：所有尺寸、净宽、面积、碰撞、索引闭环 100% 由确定性几何与图论算法判定，禁止交给大模型猜测。
2. **契约优先**：任何输入/输出字段变更必须同步更新根目录 `schemas/*.schema.json`。
3. **无状态审图计算**：规则执行器保持纯函数式（输入 `DrawingSnapshot` + `TenantProfile`，输出 `ReviewResult`），便于未来多图并发调度。
