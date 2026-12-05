# AutoCAD 施工图智能翻图与工作流自动化引擎 — 扩展开发规范（优化版）

## 1. 架构、编译与集成铁律（零破坏约束）

1. **目录物理隔离**：所有新增代码必须全部放在独立的 `WorkflowEngine/` 目录下（命名空间前缀 `XY_Deepening_Toolbox.WorkflowEngine` 或 `WorkflowEngine.*`），严禁重构或破坏现有业务模块。
2. **统一编译与打包（100% 兼容原有主体）**：
   - 所有源码统一纳入 [compile.ps1](file:///D:/RuanJian/XY工具箱_纯净独立绿色版/compile.ps1) 的 `$sources` 列表，由 `.NET Framework 4.x csc.exe` 直接编译进核心 `XY_Toolbox.dll` / `XY_Toolbox_<ver>.dll`。
   - **严格 C# 5 语法约束**：禁止使用字符串插值 `$""`、`?.` 空传播、`nameof`、`out var` 及表达式体成员等 C# 6+ 语法。
   - **零外部依赖**：JSON 序列化（`.workflow.json` 与 AI 请求）统一使用已引用的 `System.Web.Extensions`（`JavaScriptSerializer`）及原生 `HttpWebRequest`，禁止引入 `Newtonsoft.Json` 等第三方 DLL。
   - **无需 `.csproj` / MSBuild**：沿用项目统一 `make_release.py` 白名单与 `XGX` 在线热更新体系，无需改动打包或安装脚本。
3. **热重载转发（`XCZ` 兼容）**：命令入口（`XYFT` / `XYWF`）方法首行必须调用 `if (Commands.TryForwardToLatestType(...)) return;`，保证热更注入新 DLL 后零重启生效。
4. **适配器桥接**：复用现有【图层映射（`LayerAlignmentEngine` / `ViewportCloneService`）】、【图纸对比 Diff（`DrawingCompareEngine`）】、【属性视觉中心对齐（`AttributeModifyService`）】时，必须在 `WorkflowEngine/Adapters/` 下编写包装类调用现有方法。
5. **事件防重入作用域锁**：创建 `WorkflowRuntimeState`（含 `IsReplaying` 状态与 `using (WorkflowRuntimeState.EnterReplayScope())` 的 `IDisposable` + `try-finally` 自动复位保护）。旧监听入口（`ImeAutoSwitchManager`、`WorkTimeTrackerService`、`SyncShortcutsToDocumentIfNeeded`）仅允许添加 `if (WorkflowRuntimeState.IsReplaying) return;` 单行跳过保护。
6. **独立瞬态图形管理**：封装独立的 `WorkflowTransientHost`，按 `DBObject` 引用列表逐一添加与擦除瞬态预览图形，严禁清空全局其它模块的瞬态图层。
7. **UI 最小侵入（适配窄侧边栏 + 无 BAML）**：
   - 现有 `PaletteSet` + `ToolboxControl` 为 `132~210px` 窄条快捷栏，不在窄栏内强塞复杂表单；仅在侧边栏新增入口按钮 **`🔁 翻图工作流`**（命令 `XYFT` / `XYWF`），点击弹出独立非模态 WPF 工作台（`Application.ShowModelessWindow`）。
   - 界面采用内嵌 XAML 字符串 + `XamlReader.Parse(...)` 构建（与 `TextFilterDialog` / `AttributeModifyDialog` 一致），无需外部 `.xaml` 编译或维护。

---

## 2. 核心目录结构

```text
WorkflowEngine/
├── Adapters/       # 桥接 LayerAlignmentEngine, ViewportCloneService, DrawingCompareEngine, AttributeModifyService, AiGatewayAdapter, WorkflowTransientHost
├── Commands/       # WorkflowCommands (XYFT / XYWF，含 TryForwardToLatest 转发)
├── Models/         # WorkflowPipeline, StepNode, RoomFingerprint, AnchorConstraint, AuditIssue
├── Operators/      # 原子算子 (XrefConvert, SmartMirror, TopologyMatch, LayoutSync, RuleAudit)
├── Recorder/       # 快照差分提取器 (T0/T1 归一化语义指纹 Diff-to-Workflow)
├── Engine/         # WorkflowRuntimeState, 单事务 Undo 控制 + 幽灵预览执行器, Side-Database 批处理调度
└── UI/             # WorkflowWorkbenchDialog.cs (内嵌 XAML + XamlReader.Parse) & WorkflowViewModel.cs
```

---

## 3. 核心业务算子实战规范

### 3.1 底图一键转 Xref (`XrefConvertOperator`)
- 通过 `LayerAlignmentAdapter` 筛选当前 `ModelSpace` 中的建筑/结构底图图层图元。
- **前置安全校验**：
  - 检测到未分解的天正自定义实体（Proxy/Custom Entity）时提示确认或跳过保护，防止跨库丢失；
  - 剥离删图元前，先检测并解除挂载在被剥离图元上的关联标注（保留标注几何位置，防止出现黄色感叹号或尺寸归零）。
- 使用 `WblockCloneObjects` 导出为同目录下 `Xref_Base_[原文件名].dwg`（自动 Z 轴拍平 + Purge 清理）。
- 删除原图对应图元，在 `(0,0,0)` 以 `Overlay` 模式挂载并置于绘图顺序最底层。
- 遍历所有 Layout 视口，将原冻结的建筑图层自动映射追加为 `XrefName|LayerName`。

### 3.2 镜像户型与智能防反字 (`SmartMirrorOperator`)
- **全局与局部镜像**：支持沿指定轴线整体镜像，或按封闭房间多段线轮廓单独执行局部原地镜像。
- **双轨块翻转与防反字护盾**：
  - **动态块**：严禁对动态块使用负缩放矩阵，计算新插入点后修改 `DynamicBlockReferencePropertyCollection` 中的 `Flip` 参数；
  - **静态导出块（如天正 `$DorLib...`）**：允许正常镜像几何后，必须对块内属性文字执行**真实包围盒视觉中心正反向映射**（消除 `MIRRTEXT=0` 下 `BaseLeft` 锚点错位），确保镜像/旋转门块编号严格对称；
  - **普通文字与引线**：`DBText`/`MText` 镜像后强制 `IsMirroredInX = false` 并反转左右对齐；`MLeader` 反转着陆线方向防止穿字。
- **填充角度补偿**：指定铺装图层的 `Hatch` 镜像后执行 `180° - 原角度` 角度补偿。

### 3.3 变异户型拓扑匹配与约束求解 (`TopologyMatchOperator`)
- **轮廓提取容错**：优先识别封闭多段线；若房间由零散墙线围合，提供边界追踪/区域拾取兜底。
- **带方向指纹匹配**：提取房间**面积（容差 ±15%）、长宽比、主轴方向角、门窗洞口数及主门洞方位向量**作为指纹，防止对称房或旋转 90° 的房间误匹配。
- **安全约束求解（禁非等比拉伸图块）**：
  - 家具/洁具 `BlockReference` **禁止非等比拉伸**（防床/马桶变形）；
  - `CenterBetweenWalls` 执行**居中平移**（如床/沙发按墙距居中，可选按预设规格库替换固定尺寸图块）；`SnapToCorner` 执行**贴墙角 `0mm` 对齐**（如衣柜/洁具）。
- **异常处理**：匹配失败或差异超限的变异区域跳过修改，自动生成红色云线（Revision Cloud）并记入待确认清单。

### 3.4 模型 ↔ 布局空间同步 (`LayoutSyncOperator`)
- 操作 `Viewport` 前先检查并临时解除 `Locked`，同步完成后恢复原锁定状态。
- 利用 `WCS -> DCS -> PCS` 矩阵，根据模型空间户型新包围盒同步更新对应 Layout `Viewport` 的 `ViewCenter` 与异形裁剪边界（`NonRectClipEntityId` 多段线顶点）。
- 同步调整布局空间标注与引线并执行 `DIMREGEN`（仅在活跃文档前端模式调用，Side-Database 批处理跳过无图形环境调用并在日志提示）；自动批量替换图签属性块中的户型名称与图号。

### 3.5 逆向快照提取 (`SnapshotDiffRecorder`)
- 不录制鼠标零碎操作：改造前扫描目标区域生成 `T0` **语义快照**（图层 + 块名 + 相对所属房间包围盒的归一化坐标 `(u, v)` + 主方向角），人工改完一处后点击提取生成 `T1`，对比差异自动序列化为可编辑、可勾选排序的 `.workflow.json`。

### 3.6 冲突审图与 AI 副驾兜底 (`RuleAuditOperator` & `AiGatewayAdapter`)
- **硬规则碰撞检测**：检测家具/洁具与结构柱、门开启扇弧线的几何碰撞（`IntersectWith`），检测开关是否落在门扇开启背后；问题全部生成红色云线并接入冲突导航列表（支持双击 `ZoomToBounds` 飞跃定位）。
- **AI 副驾按需异步触发（绝不阻塞 CAD 主事务，不盲目自动改图）**：
  - 新底图图层映射命中率 `< 80%` 时，异步将去重图层名发送至兼容 OpenAI 格式的 LLM 接口补全映射，经用户确认后写入本地 CSV 缓存；
  - 发生几何碰撞时，截取冲突区域局部图发给 VLM，返回结构化微调建议供设计师勾选采纳后再启动 `DocumentLock` 事务执行。
- **后台批处理限制说明**：基于 `Database.ReadDwgFile` 的无界面批处理仅执行确定性几何/属性/Xref/图签操作，不运行依赖活跃视图与屏幕截图的 `TransientManager` 预览及 VLM 视觉分析。
