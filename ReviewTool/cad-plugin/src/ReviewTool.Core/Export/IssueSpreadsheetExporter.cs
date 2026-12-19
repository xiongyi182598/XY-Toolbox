using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using ReviewTool.Core.Contracts;

namespace ReviewTool.Core.Export;

/// <summary>
/// 零第三方依赖审图问题清单导出器：支持原生 Excel (.xlsx OpenXML) 与 UTF-8 BOM CSV (.csv)。
/// </summary>
public static class IssueSpreadsheetExporter
{
    private static readonly string[] Headers =
    {
        "序号",
        "问题级别",
        "规则编号",
        "规则层级",
        "所在图幅",
        "问题标题",
        "问题描述",
        "整改建议",
        "参考规范与条文来源",
        "涉及原文出处",
        "图纸坐标 (X, Y)",
        "支持自动修复",
    };

    private static readonly double[] ColumnWidths =
    {
        7, 10, 14, 10, 16, 34, 52, 46, 36, 48, 22, 14,
    };

    public static void Export(string filePath, IReadOnlyList<ReviewIssue> issues, string? docName = null)
    {
        var rows = BuildRows(issues, docName);
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".csv")
        {
            WriteCsv(filePath, rows);
        }
        else
        {
            WriteXlsx(filePath, rows);
        }
    }

    private static List<string[]> BuildRows(IReadOnlyList<ReviewIssue> issues, string? docName)
    {
        var list = new List<string[]>(issues.Count + 1) { Headers };
        for (int i = 0; i < issues.Count; i++)
        {
            var iss = issues[i];
            var severityLabel = iss.Severity switch
            {
                "error" => "错误",
                "warning" => "警告",
                _ => "提示",
            };
            var sheetLabel = !string.IsNullOrWhiteSpace(iss.SheetId)
                ? iss.SheetId!
                : (!string.IsNullOrWhiteSpace(docName) ? docName! : "-");
            var anchorsText = BuildAnchorsText(iss);
            var coordsText = BuildCoordsText(iss);
            var canFix = iss.FixActions.Any(a => a.ActionType != "manual_guide") ? "是" : "否";

            list.Add(new[]
            {
                (i + 1).ToString(),
                severityLabel,
                iss.RuleId,
                iss.RuleLayer,
                sheetLabel,
                iss.Title,
                iss.Description,
                iss.Suggestion ?? string.Empty,
                iss.CodeReference ?? string.Empty,
                anchorsText,
                coordsText,
                canFix,
            });
        }
        return list;
    }

    private static string BuildAnchorsText(ReviewIssue issue)
    {
        if (issue.SourceAnchors.Count == 0)
            return string.Empty;

        var parts = new List<string>(issue.SourceAnchors.Count);
        foreach (var a in issue.SourceAnchors)
        {
            var text = string.IsNullOrWhiteSpace(a.Excerpt) ? (a.Uid ?? string.Empty) : a.Excerpt;
            parts.Add($"[{a.Label}] {text}");
        }
        return string.Join(Environment.NewLine, parts);
    }

    private static string BuildCoordsText(ReviewIssue issue)
    {
        var coords = new List<string>();
        foreach (var b in issue.HighlightBBoxes)
        {
            if (b.Length == 4)
            {
                var cx = (b[0] + b[2]) * 0.5;
                var cy = (b[1] + b[3]) * 0.5;
                coords.Add($"({cx:F1}, {cy:F1})");
            }
        }
        return string.Join("; ", coords.Distinct().Take(4));
    }

    private static void WriteCsv(string filePath, List<string[]> rows)
    {
        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            for (int c = 0; c < row.Length; c++)
            {
                if (c > 0) sb.Append(',');
                var val = row[c] ?? string.Empty;
                if (val.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                {
                    sb.Append('"').Append(val.Replace("\"", "\"\"")).Append('"');
                }
                else
                {
                    sb.Append(val);
                }
            }
            sb.AppendLine();
        }
        // 使用带 BOM 的 UTF-8，确保 Excel 与 WPS 直接双击打开不乱码
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static void WriteXlsx(string filePath, List<string[]> rows)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipText(zip, "[Content_Types].xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """);

        WriteZipText(zip, "_rels/.rels",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);

        WriteZipText(zip, "xl/workbook.xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="审图问题清单" sheetId="1" r:id="rId1"/>
              </sheets>
            </workbook>
            """);

        WriteZipText(zip, "xl/_rels/workbook.xml.rels",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """);

        WriteZipText(zip, "xl/styles.xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <fonts count="2">
                <font><sz val="10"/><name val="Microsoft YaHei UI"/></font>
                <font><b/><sz val="10"/><color rgb="FFFFFFFF"/><name val="Microsoft YaHei UI"/></font>
              </fonts>
              <fills count="3">
                <fill><patternFill patternType="none"/></fill>
                <fill><patternFill patternType="gray125"/></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FF165DFF"/></patternFill></fill>
              </fills>
              <borders count="2">
                <border><left/><right/><top/><bottom/><diagonal/></border>
                <border>
                  <left style="thin"><color rgb="FFD9DCE2"/></left>
                  <right style="thin"><color rgb="FFD9DCE2"/></right>
                  <top style="thin"><color rgb="FFD9DCE2"/></top>
                  <bottom style="thin"><color rgb="FFD9DCE2"/></bottom>
                  <diagonal/>
                </border>
              </borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="3">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="0" fontId="1" fillId="2" borderId="1" xfId="0" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1">
                  <alignment horizontal="center" vertical="center" wrapText="1"/>
                </xf>
                <xf numFmtId="0" fontId="0" fillId="0" borderId="1" xfId="0" applyFont="1" applyBorder="1" applyAlignment="1">
                  <alignment vertical="top" wrapText="1"/>
                </xf>
              </cellXfs>
            </styleSheet>
            """);

        WriteZipText(zip, "xl/worksheets/sheet1.xml", BuildWorksheetXml(rows));
    }

    private static string BuildWorksheetXml(List<string[]> rows)
    {
        var sb = new StringBuilder();
        var lastCol = ColumnName(Headers.Length);
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        sb.Append("""<sheetViews><sheetView tabSelected="1" workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
        sb.Append("""<cols>""");
        for (int i = 0; i < ColumnWidths.Length; i++)
        {
            sb.Append($"""<col min="{i + 1}" max="{i + 1}" width="{ColumnWidths[i]}" customWidth="1"/>""");
        }
        sb.Append("""</cols><sheetData>""");

        for (int r = 0; r < rows.Count; r++)
        {
            var rowNum = r + 1;
            var styleIdx = r == 0 ? 1 : 2;
            var rowAttr = r == 0 ? """ ht="24" customHeight="1" """ : string.Empty;
            sb.Append($"""<row r="{rowNum}"{rowAttr}>""");
            var cols = rows[r];
            for (int c = 0; c < cols.Length; c++)
            {
                var cellRef = $"{ColumnName(c + 1)}{rowNum}";
                var clean = SanitizeXmlText(cols[c] ?? string.Empty);
                var escaped = SecurityElement.Escape(clean) ?? string.Empty;
                sb.Append($"""<c r="{cellRef}" t="inlineStr" s="{styleIdx}"><is><t xml:space="preserve">{escaped}</t></is></c>""");
            }
            sb.Append("</row>");
        }

        sb.Append("</sheetData>");
        sb.Append($"""<autoFilter ref="A1:{lastCol}{rows.Count}"/>""");
        sb.Append("</worksheet>");
        return sb.ToString();
    }

    private static string ColumnName(int oneBasedIndex)
    {
        var name = string.Empty;
        var n = oneBasedIndex;
        while (n > 0)
        {
            n--;
            name = (char)('A' + (n % 26)) + name;
            n /= 26;
        }
        return name;
    }

    private static string SanitizeXmlText(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void WriteZipText(ZipArchive zip, string entryPath, string content)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content.TrimStart());
    }
}
