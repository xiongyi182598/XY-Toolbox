"""跨文件审图与 L1-REF-003 / L1-REF-001 降噪单元测试。"""

from __future__ import annotations

from fastapi.testclient import TestClient

from app.core.engine import ReviewEngine
from app.main import app
from app.schemas import (
    BlockInfo,
    DocumentMetadata,
    DrawingEntity,
    DrawingSnapshot,
    SheetFrame,
    TableCell,
    TableInfo,
    TextInfo,
)


def _meta() -> DocumentMetadata:
    return DocumentMetadata(unit="mm", host_name="AutoCAD", host_version="2024")


def _make_text(doc_id: str, handle: str, text: str, bbox: tuple[float, float, float, float], sheet_id: str | None = None) -> DrawingEntity:
    return DrawingEntity(
        uid=f"{doc_id}:Model:{handle}",
        handle=handle,
        layout_name="Model",
        sheet_id=sheet_id,
        entity_type="text",
        semantic_role="unclassified",
        layer="0",
        color_index=256,
        linetype="ByLayer",
        z_min=0.0,
        z_max=0.0,
        bbox=bbox,
        text_info=TextInfo(raw_text=text, plain_text=text, height=3.5),
        geometry_hash=f"h-{doc_id}-{handle}",
    )


def _make_title_block(
    doc_id: str,
    handle: str,
    sheet_id: str,
    drawing_no: str,
    drawing_title: str,
    bbox: tuple[float, float, float, float] = (0.0, 0.0, 1000.0, 700.0),
) -> tuple[SheetFrame, DrawingEntity]:
    tb_uid = f"{doc_id}:Model:{handle}"
    tb = DrawingEntity(
        uid=tb_uid,
        handle=handle,
        layout_name="Model",
        sheet_id=sheet_id,
        entity_type="block_ref",
        semantic_role="title_block",
        layer="A-TITLE",
        color_index=256,
        linetype="ByLayer",
        z_min=0.0,
        z_max=0.0,
        bbox=bbox,
        block_info=BlockInfo(
            block_name="XY_TITLE",
            effective_name="XY_TITLE",
            attributes={"图号": drawing_no, "图名": drawing_title},
        ),
        geometry_hash=f"h-{doc_id}-{handle}",
    )
    sheet = SheetFrame(
        sheet_id=sheet_id,
        layout_name="Model",
        drawing_no=drawing_no,
        drawing_title=drawing_title,
        title_block_uid=tb_uid,
        bbox=bbox,
    )
    return sheet, tb


def _make_catalog_table(
    doc_id: str,
    handle: str,
    sheet_id: str,
    rows: list[tuple[str, str, str]],
) -> DrawingEntity:
    cells = [
        TableCell(row=0, col=0, text="序号"),
        TableCell(row=0, col=1, text="图号"),
        TableCell(row=0, col=2, text="图纸名称"),
    ]
    for r_idx, (seq, dno, title) in enumerate(rows, start=1):
        cells.extend([
            TableCell(row=r_idx, col=0, text=seq),
            TableCell(row=r_idx, col=1, text=dno),
            TableCell(row=r_idx, col=2, text=title),
        ])
    return DrawingEntity(
        uid=f"{doc_id}:Model:{handle}",
        handle=handle,
        layout_name="Model",
        sheet_id=sheet_id,
        entity_type="unknown",
        semantic_role="table",
        layer="A-TEXT",
        color_index=256,
        linetype="ByLayer",
        z_min=0.0,
        z_max=0.0,
        bbox=(100.0, 100.0, 600.0, 500.0),
        table_info=TableInfo(rows=len(rows) + 1, cols=3, cells=cells),
        geometry_hash=f"h-{doc_id}-{handle}",
    )


def test_single_file_partial_catalog_noise_reduction() -> None:
    """单文件仅含目录与1张图框时，目录其余条目不应刷屏报 error，而是折叠为1条 info。"""
    doc_id = "docA"
    sheet, tb = _make_title_block(doc_id, "A1", "S1", "ML-01", "图纸目录")
    cat_title = _make_text(doc_id, "A2", "图纸目录", (200.0, 600.0, 300.0, 620.0), sheet_id="S1")
    table = _make_catalog_table(
        doc_id,
        "A3",
        "S1",
        [
            ("1", "ML-01", "图纸目录"),
            ("2", "1F-BLP-01", "一层平面布置图"),
            ("3", "1F-BLP-02", "二层平面布置图"),
            ("4", "1F-CL-01", "一层天花布置图"),
        ],
    )
    callout = DrawingEntity(
        uid=f"{doc_id}:Model:A4",
        handle="A4",
        layout_name="Model",
        sheet_id="S1",
        entity_type="text",
        semantic_role="detail_callout",
        layer="A-ANNO",
        color_index=256,
        linetype="ByLayer",
        z_min=0.0,
        z_max=0.0,
        bbox=(300.0, 300.0, 320.0, 310.0),
        text_info=TextInfo(raw_text="1/1F-CL-01", plain_text="1/1F-CL-01", height=3.5),
        geometry_hash="h-callout",
    )
    snap = DrawingSnapshot(
        doc_id=doc_id,
        doc_name="01_目录.dwg",
        profile_id="default-interior-cn",
        metadata=_meta(),
        sheets=[sheet],
        entities=[tb, cat_title, table, callout],
    )

    result = ReviewEngine().run(snap)
    ref003_issues = [i for i in result.issues if i.rule_id == "L1-REF-003"]
    ref001_issues = [i for i in result.issues if i.rule_id == "L1-REF-001"]

    assert all(i.severity != "error" for i in ref003_issues), f"不应有缺失 error: {ref003_issues}"
    assert any(i.severity == "info" and "单文件局部审查" in i.title for i in ref003_issues)
    # L1-REF-001 目标图号存在于目录中，单文件模式应跳过死索引误报
    assert len(ref001_issues) == 0


def test_title_normalization_and_auxiliary_sheet_filter() -> None:
    """图名层号/中文数字归一化应匹配，且参考图框不应误报未列入目录。"""
    doc_id = "docNorm"
    sh_cat, tb_cat = _make_title_block(doc_id, "B1", "S1", "ML-01", "图纸目录", (0, 0, 1000, 700))
    sh_plan, tb_plan = _make_title_block(doc_id, "B2", "S2", "1F-BLP-01", "1F-平面布置图", (1200, 0, 2200, 700))
    sh_det, tb_det = _make_title_block(doc_id, "B3", "S3", "DT-01", "节点大样图1", (2400, 0, 3400, 700))
    sh_aux, tb_aux = _make_title_block(doc_id, "B4", "S4", "REF-01", "参考图例", (3600, 0, 4600, 700))

    cat_title = _make_text(doc_id, "B5", "图纸目录", (200.0, 600.0, 300.0, 620.0), sheet_id="S1")
    table = _make_catalog_table(
        doc_id,
        "B6",
        "S1",
        [
            ("1", "ML-01", "图纸目录"),
            ("2", "1F-BLP-01", "一层平面布置图"),
            ("3", "DT-01", "节点大样图（一）"),
        ],
    )
    snap = DrawingSnapshot(
        doc_id=doc_id,
        doc_name="01_合集.dwg",
        profile_id="default-interior-cn",
        metadata=_meta(),
        sheets=[sh_cat, sh_plan, sh_det, sh_aux],
        entities=[tb_cat, tb_plan, tb_det, tb_aux, cat_title, table],
    )

    result = ReviewEngine().run(snap)
    ref003_issues = [i for i in result.issues if i.rule_id == "L1-REF-003"]
    assert ref003_issues == [], f"不应产生图名不一致或参考图框误报: {ref003_issues}"


def test_cross_file_review_and_sheet_id_collision_isolation() -> None:
    """多文件跨图审图：即使不同 DWG 的 sheet_id 同名，也能准确聚合核对缺失与重号。"""
    sh1, tb1 = _make_title_block("doc1", "C1", "Model_Sheet_1", "ML-01", "图纸目录")
    cat_title = _make_text("doc1", "C2", "图纸目录", (200.0, 600.0, 300.0, 620.0), sheet_id="Model_Sheet_1")
    table = _make_catalog_table(
        "doc1",
        "C3",
        "Model_Sheet_1",
        [
            ("1", "ML-01", "图纸目录"),
            ("2", "1F-BLP-01", "一层平面图"),
            ("3", "1F-BLP-02", "二层平面图"),
        ],
    )
    snap1 = DrawingSnapshot(
        doc_id="doc1",
        doc_name="01_目录.dwg",
        profile_id="default-interior-cn",
        metadata=_meta(),
        sheets=[sh1],
        entities=[tb1, cat_title, table],
    )

    sh2, tb2 = _make_title_block("doc2", "D1", "Model_Sheet_1", "1F-BLP-01", "1F平面图")
    snap2 = DrawingSnapshot(
        doc_id="doc2",
        doc_name="02_平面.dwg",
        profile_id="default-interior-cn",
        metadata=_meta(),
        sheets=[sh2],
        entities=[tb2],
    )

    result = ReviewEngine().run_cross_file([snap1, snap2], project_id="proj-01")
    assert result.review_mode == "cross_file"
    assert len(result.doc_summaries) == 2

    ref003_errors = [i for i in result.issues if i.rule_id == "L1-REF-003" and i.severity == "error"]
    assert len(ref003_errors) == 1
    assert "1F-BLP-02" in ref003_errors[0].description
    assert ref003_errors[0].doc_id == "doc1"


def test_cross_file_api_session_and_batch_endpoints() -> None:
    """验证项目会话缓存接口与无状态批量跨文件接口。"""
    client = TestClient(app)

    sh1, tb1 = _make_title_block("d1", "E1", "S1", "ML-01", "图纸目录")
    cat_title = _make_text("d1", "E2", "图纸目录", (200.0, 600.0, 300.0, 620.0), sheet_id="S1")
    table = _make_catalog_table(
        "d1",
        "E3",
        "S1",
        [("1", "ML-01", "图纸目录"), ("2", "1F-BLP-01", "一层平面图")],
    )
    snap1 = DrawingSnapshot(
        doc_id="d1",
        doc_name="A.dwg",
        profile_id="default-interior-cn",
        metadata=_meta(),
        sheets=[sh1],
        entities=[tb1, cat_title, table],
    )

    sh2, tb2 = _make_title_block("d2", "F1", "S1", "1F-BLP-01", "一层平面图")
    snap2 = DrawingSnapshot(
        doc_id="d2",
        doc_name="B.dwg",
        profile_id="default-interior-cn",
        metadata=_meta(),
        sheets=[sh2],
        entities=[tb2],
    )

    r1 = client.post("/v1/projects/p-test/snapshots", json=snap1.model_dump(mode="json"))
    assert r1.status_code == 200
    assert r1.json()["doc_count"] == 1

    r2 = client.post("/v1/projects/p-test/snapshots", json=snap2.model_dump(mode="json"))
    assert r2.status_code == 200
    assert r2.json()["doc_count"] == 2

    rev = client.post("/v1/projects/p-test/review", json={})
    assert rev.status_code == 200
    data = rev.json()
    assert data["review_mode"] == "cross_file"
    assert [i for i in data["issues"] if i["rule_id"] == "L1-REF-003"] == []

    del_res = client.delete("/v1/projects/p-test")
    assert del_res.status_code == 200

    batch_res = client.post(
        "/v1/review/cross-file",
        json={
            "project_id": "p-batch",
            "snapshots": [snap1.model_dump(mode="json"), snap2.model_dump(mode="json")],
        },
    )
    assert batch_res.status_code == 200
    assert batch_res.json()["review_mode"] == "cross_file"
