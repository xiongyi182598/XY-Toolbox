using ReviewTool.Core.Standards;
using Xunit;

namespace ReviewTool.Core.Tests;

public sealed class StandardsMapAcceptanceTests
{
    private static string GetMapPath() => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..", "..", "..", "StandardsMap.json"));

    [Fact]
    public void Acceptance1_GB55037_BaseJump_MustPointToOfficialPdfPage1()
    {
        var svc = new StandardsMapService(GetMapPath());
        var res = svc.Resolve("《建筑防火通用规范》GB 55037—2022");

        Assert.True(res.FoundStandard);
        Assert.Equal("GB55037-2022", res.NormalizedCode);
        Assert.Equal(1, res.PdfPage);
        Assert.Equal("https://js.119.gov.cn/group1/M00/01/D6/rBPe7Wi5YSWATAAkABU9IFBisPA109.pdf#page=1", res.OnlinePdfUrl);
        Assert.Equal("https://gf.cabr-fire.com/list-1538.htm", res.OnlineHtmlTocUrl);
    }

    [Fact]
    public void Acceptance2_GB55037_Clause65_MustJumpToPage53AndArticle41888_Never1534()
    {
        var svc = new StandardsMapService(GetMapPath());

        var r65 = svc.Resolve("GB 55037-2022 第 6.5 条");
        Assert.True(r65.FoundStandard);
        Assert.True(r65.FoundClause);
        Assert.Equal(53, r65.PdfPage);
        Assert.Equal("https://js.119.gov.cn/group1/M00/01/D6/rBPe7Wi5YSWATAAkABU9IFBisPA109.pdf#page=53", r65.OnlinePdfUrl);
        Assert.Equal("https://gf.cabr-fire.com/article-41888.htm", r65.OnlineHtmlClauseUrl);
        Assert.DoesNotContain("1534", r65.PrimaryOnlineUrl!);
        Assert.DoesNotContain("1534", r65.OnlineHtmlTocUrl!);

        // 6.5.2 未单列时应归到 6.5 -> 第 53 页
        var r652 = svc.Resolve("GB55037－2022", "第 6.5.2 条");
        Assert.True(r652.FoundClause);
        Assert.Equal("6.5", r652.NormalizedClause);
        Assert.Equal(53, r652.PdfPage);

        // 6.5.5 -> 第 54 页
        var r655 = svc.Resolve("GB 55037-2022 第 6.5.5 条");
        Assert.Equal(54, r655.PdfPage);
    }

    [Fact]
    public void Acceptance3_GB55036_MustPointToList1534Only()
    {
        var svc = new StandardsMapService(GetMapPath());
        var res = svc.Resolve("GB 55036-2022");

        Assert.True(res.FoundStandard);
        Assert.Equal("GB55036-2022", res.NormalizedCode);
        Assert.Equal("https://gf.cabr-fire.com/list-1534.htm", res.PrimaryOnlineUrl);
    }

    [Fact]
    public void Acceptance4_GB50222_Clause511_MustPointToPdfPage12AndTable13()
    {
        var svc = new StandardsMapService(GetMapPath());
        var res = svc.Resolve("GB 50222-2017 第 5.1.1 条");

        Assert.True(res.FoundStandard);
        Assert.True(res.FoundClause);
        Assert.Equal(12, res.PdfPage);
        Assert.Equal(13, res.Clause?.TablePage);
        Assert.Equal("https://pyso.newswz.cn/upload/202207/202207141825246822.pdf#page=12", res.PrimaryOnlineUrl);
    }

    [Fact]
    public void Acceptance5_GB50222_Clause521_MustPointToPdfPage14()
    {
        var svc = new StandardsMapService(GetMapPath());
        var res = svc.Resolve("GB50222-2017 第 5.2.1 条");

        Assert.True(res.FoundStandard);
        Assert.True(res.FoundClause);
        Assert.Equal(14, res.PdfPage);
        Assert.Equal("https://pyso.newswz.cn/upload/202207/202207141825246822.pdf#page=14", res.PrimaryOnlineUrl);
    }

    [Fact]
    public void Acceptance6_BackupUrlPresent_AndLocalPdfTakesPriority()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "xy_map_local_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var localFile = Path.Combine(tempDir, "GB55037-2022.pdf");
            File.WriteAllBytes(localFile, new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D });

            var svc = new StandardsMapService(GetMapPath());
            var res = svc.Resolve("GB 55037-2022 第 6.5 条", localDir: tempDir);

            Assert.Equal(localFile, res.LocalPdfPath);
            Assert.EndsWith("GB55037-2022.pdf#page=53", res.LocalPdfTargetUrl);
            Assert.NotNull(res.OnlineBackupPdfUrl);
            Assert.Contains("fjase.cn", res.OnlineBackupPdfUrl);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Acceptance7_UnknownStandard_MustReportUnconfiguredAndNeverGuessOrSearch()
    {
        var svc = new StandardsMapService(GetMapPath());
        var res = svc.Resolve("GB 99999-2025 第 3.1 条");

        Assert.False(res.FoundStandard);
        Assert.Null(res.PrimaryOnlineUrl);
        Assert.Equal("未配置跳转地址", res.FallbackNotice);
    }

    [Fact]
    public void ExtensionTest_AddNewStandardInJsonOnly_ZeroCodeChange_MustJumpAccurately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "xy_ext_std_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var customMap = Path.Combine(tempDir, "StandardsMap.json");
            File.WriteAllText(customMap, """
            {
              "version": "2026-12-17",
              "standards": {
                "GB50016-2014": {
                  "name": "建筑设计防火规范",
                  "local_pdf": "GB50016-2014.pdf",
                  "pdf_url": "https://example.com/GB50016-2014.pdf",
                  "html_toc": "https://gf.cabr-fire.com/list-991.htm",
                  "clauses": {
                    "5.4": {
                      "pdf_page": 45,
                      "html": "https://gf.cabr-fire.com/article-99999.htm"
                    },
                    "5.5": {
                      "html": ""
                    }
                  }
                }
              }
            }
            """);

            var svc = new StandardsMapService(customMap);

            // 1. 新增规范有精确 pdf_page 时，直接一次跳准 #page=45
            var r54 = svc.Resolve("《建筑设计防火规范》GB 50016—2014 第 5.4.10 条");
            Assert.True(r54.FoundStandard);
            Assert.Equal("GB50016-2014", r54.NormalizedCode);
            Assert.Equal(45, r54.PdfPage);
            Assert.Equal("https://example.com/GB50016-2014.pdf#page=45", r54.PrimaryOnlineUrl);

            // 2. 兜底测试：故意不填 pdf_page，必须用 #search=5.5.12 定位且提示未配置精确页码
            var r55 = svc.Resolve("GB50016-2014 第 5.5.12 条");
            Assert.True(r55.FoundStandard);
            Assert.Equal("https://example.com/GB50016-2014.pdf#search=5.5.12", r55.PrimaryOnlineUrl);
            Assert.Contains("#search=5.5.12", r55.FallbackNotice);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Acceptance_GB50325_Clauses_MustJumpToTextFragments()
    {
        var svc = new StandardsMapService(GetMapPath());

        var r604 = svc.Resolve("《民用建筑工程室内环境污染控制标准》GB 50325-2020 第 6.0.4 条");
        Assert.True(r604.FoundStandard);
        Assert.True(r604.FoundClause);
        Assert.Equal("https://www.yuanlin8.com/guifan/jianzhu/6168849e.html#:~:text=6.0.4", r604.PrimaryOnlineUrl);

        foreach (var clause in new[] { "1.0.4", "3.2", "3.3", "3.4" })
        {
            var r = svc.Resolve($"GB 50325-2020 第 {clause} 条");
            Assert.True(r.FoundStandard);
            Assert.True(r.FoundClause);
            Assert.Equal($"https://www.yuanlin8.com/guifan/jianzhu/6168849e.html#:~:text={clause}", r.PrimaryOnlineUrl);
        }

        // 未配置的具体条文（如 5.2.1）走 HTML #:~:text= 兜底，不死弹窗
        var rFallback = svc.Resolve("GB 50325-2020 第 5.2.1 条");
        Assert.True(rFallback.FoundStandard);
        Assert.True(rFallback.IsFallbackJump);
        Assert.Equal("https://www.yuanlin8.com/guifan/jianzhu/6168849e.html#:~:text=5.2.1", rFallback.PrimaryOnlineUrl);
    }

    [Fact]
    public async Task Acceptance_AutoIngestAndPersist_WorksForNewStandardWithoutCodeChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "xy_ingest_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var tempMap = Path.Combine(tempDir, "StandardsMap.json");
            File.WriteAllText(tempMap, """{ "version": "2026-12-17", "standards": {} }""");
            var srcCfg = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "standard_sources.json"));

            var svc = new StandardsMapService(tempMap);

            // 1. 删掉 GB50016-2014 时先确认未命中
            Assert.False(svc.Resolve("GB 50016-2014 第 5.4.1 条").FoundStandard);

            // 2. 触发第 3 级通用自动入库
            var (ok, normCode, entry, _) = await svc.AutoIngestStandardAsync("GB 50016-2014", srcCfg);
            Assert.True(ok);
            Assert.Equal("GB50016-2014", normCode);
            Assert.NotNull(entry);
            Assert.NotEmpty(entry!.Clauses);

            // 3. 确认入库保存后，下次 Resolve 直接第 1 级精确命中
            svc.SaveStandardToMap(normCode, entry);
            var after = svc.Resolve("GB 50016-2014 第 5.4.1 条");
            Assert.True(after.FoundStandard);
            Assert.True(after.FoundClause);
            Assert.Contains("article-", after.PrimaryOnlineUrl!);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
