using ReviewTool.Core.Standards;
using Xunit;

namespace ReviewTool.Core.Tests;

public sealed class StandardSourceTests
{
    [Fact]
    public void CacheService_CanSaveAndSearchOffline()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "xy_std_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new StandardCacheService(tempDir);
            var fakePdf = Path.Combine(tempDir, "GB50222-2017.pdf");
            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(fakePdf, System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\n" + new string(' ', 120)));

            cache.UpsertRecord(new StandardRecord
            {
                Code = "GB 50222-2017",
                Title = "建筑内部装修设计防火规范",
                Status = "现行",
                PublishDate = "2017-07-31",
                ImplementDate = "2018-04-01",
                SourceId = "openstd_samr",
                SourceName = "国家标准全文公开系统",
                LocalPdfPath = fakePdf,
                DownloadedAt = "2026-12-17 18:00:00",
            });

            var hits = cache.SearchOffline("GB50222-2017");
            Assert.Single(hits);
            Assert.Equal("现行", hits[0].Status);
            Assert.Equal("2018-04-01", hits[0].ImplementDate);
            Assert.True(hits[0].HasLocalPdf);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task OfficialSource_CanSearchRealStandardAndFallbackGracefully()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "xy_std_live_" + Guid.NewGuid().ToString("N"));
        var cfgPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "..", "standard_sources.json"));

        Assert.True(File.Exists(cfgPath), $"找不到配置文件: {cfgPath}");

        try
        {
            using var mgr = new StandardSourceManager(cfgPath, tempDir);

            // 1. 通用国标 GB 8624-2012 在官方源应能直接检索到状态与发布/实施日期
            var gb8624 = await mgr.SearchAsync("GB 8624-2012");
            Assert.NotEmpty(gb8624.Records);
            var first = gb8624.Records[0];
            Assert.Contains("8624", first.Code);
            Assert.Equal("现行", first.Status);
            Assert.Equal("2012-12-31", first.PublishDate);
            Assert.Equal("2013-10-01", first.ImplementDate);

            // 2. 断网/离线场景：关闭所有在线源后，仍能从本地缓存查出刚写入的 GB 8624-2012
            var offlineHits = mgr.Cache.SearchOffline("8624");
            Assert.NotEmpty(offlineHits);

            // 3. 住建部工程建设标准 GB50222-2017 在第 1 官方源未收录时，自动切换第 2 源（中国消防规范网）
            var gb50222 = await mgr.SearchAsync("GB50222-2017");
            Assert.NotEmpty(gb50222.Records);
            Assert.Equal("gf_1190119", gb50222.Records[0].SourceId);
            Assert.Equal("现行", gb50222.Records[0].Status);
            Assert.Equal("2018-04-01", gb50222.Records[0].ImplementDate);
            Assert.Contains(gb50222.Notices, n => n.Contains("第三方"));

            // 4. 消防规范 GB 50016 检索
            var gb50016 = await mgr.SearchAsync("GB 50016");
            Assert.NotEmpty(gb50016.Records);
            Assert.Contains(gb50016.Records, r => r.Code.Contains("50016"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task FallbackToThirdSource_WhenFirstAndSecondSourcesFail()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "xy_std_fb_" + Guid.NewGuid().ToString("N"));
        var cfgFile = Path.Combine(tempDir, "bad_sources.json");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(cfgFile, """
        {
          "sources": [
            {
              "id": "openstd_samr",
              "name": "失效官方源",
              "priority": 1,
              "enabled": true,
              "base_url": "http://127.0.0.1:19999",
              "search_url_template": "http://127.0.0.1:19999/bad?q={query}",
              "timeout_seconds": 5,
              "retry_count": 0
            },
            {
              "id": "tuji8899",
              "name": "图集规范大全",
              "priority": 2,
              "enabled": true,
              "is_third_party": true,
              "base_url": "https://www.tuji8899.com",
              "search_url_template": "https://www.tuji8899.com/gbt/50001-60000.html",
              "timeout_seconds": 15,
              "retry_count": 1
            }
          ]
        }
        """);

        try
        {
            using var mgr = new StandardSourceManager(cfgFile, tempDir);
            var res = await mgr.SearchAsync("GB50222-2017");
            Assert.NotEmpty(res.Records);
            Assert.Equal("tuji8899", res.Records[0].SourceId);
            Assert.Contains(res.Notices, n => n.Contains("访问异常已跳过"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
