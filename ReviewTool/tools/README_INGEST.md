# 规范入库操作指南（新增第 N 本标准只需 3 步，不改代码）

以新增 **GB50016-2014《建筑设计防火规范》** 为例：

1. **放置本地 PDF（可选）**  
   将规范 PDF 放入 `D:\RuanJian\XY-Toolbox\ReviewTool\StandardsCache\`，文件名为 `GB50016-2014.pdf`。

2. **生成标准 JSON 条目并核对**  
   使用入库小工具自动抓取章节映射（或提取 PDF 正文首次出现页码）：
   ```powershell
   python D:\RuanJian\XY-Toolbox\ReviewTool\tools\ingest_standard.py --code GB50016-2014 --name "建筑设计防火规范" --html-toc "https://gf.cabr-fire.com/list-991.htm"
   ```
   > 如需同时解析本地 PDF 的 `pdf_page`，可加 `--pdf "路径\GB50016-2014.pdf"`（需已安装 `pypdf` 或 `pymupdf`）。
   人工核对输出的 1~2 条章节页码 / `article-xxxxx.htm` 无误后，粘贴进 `D:\RuanJian\XY-Toolbox\ReviewTool\StandardsMap.json` 的 `"standards"` 节点下。

3. **即时生效**  
   无需重新编译代码，直接在 CAD 审图弹窗中点击该规范条文，即可按 `本地PDF > PDF直链#page= > HTML单章 > HTML总目录` 精确跳转。
