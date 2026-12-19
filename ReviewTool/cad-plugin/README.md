# CAD 插件端（cad-plugin）

负责连接 CAD 宿主进程（AutoCAD 2020~2026 / 预留中望 ZWCAD & 浩辰 GstarCAD 适配），定位为**轻量哑终端（Thin Client）**。

## 规划模块结构

```text
cad-plugin/
├── Directory.Build.props          # 统一版本号、双目标框架 (net48;net8.0-windows) 与编码规范
├── src/
│   ├── ReviewTool.Core/           # 纯 C# 契约模型（对应 schemas/*.schema.json）与 HTTP/IPC 客户端
│   ├── ReviewTool.Abstractions/   # 宿主无关接口：ICadHostAdapter / IEntityExtractor / IFixExecutor
│   ├── ReviewTool.Host.AutoCAD/   # AutoCAD 实现（acdbmgd / acmgd / TransientManager / 代理无痕处理）
│   └── ReviewTool.UI/             # WPF 审图侧边栏（PaletteSet 停靠、问题树、豁免管理、一键修复）
└── tests/
    └── ReviewTool.Core.Tests/     # 协议序列化与坐标变换单元测试
```

## 关键工程约束

1. **禁止业务耦合**：不得在 `ReviewTool.Host.*` 或 `ReviewTool.UI` 中硬编码规范逻辑，所有规则判定由 `review-engine` 返回。
2. **零图纸污染高亮**：问题高亮必须使用 `TransientManager` 瞬态图形层，不得向用户图纸数据库写入临时圆圈/云线。
3. **原子级撤回**：所有批量“一键修复”必须运行在单个 `DocumentLock` + 统一 Undo 组内，支持单次 `Ctrl+Z` 回滚。
4. **国产 CAD 隔离**：涉及 `Autodesk.AutoCAD.*` 的引用严格限制在 `ReviewTool.Host.AutoCAD` 程序集内。
