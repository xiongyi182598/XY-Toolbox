using System.Text.Json;
using ReviewTool.Core.Contracts;
using Xunit;

namespace ReviewTool.Core.Tests;

public class ContractRoundTripTests
{
    [Fact]
    public void DrawingSnapshot_CanDeserialize_PythonFixture()
    {
        var fixturePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "..",
            "review-engine", "tests", "fixtures", "sample_snapshot.json"));

        Assert.True(File.Exists(fixturePath), $"找不到测试夹具: {fixturePath}");

        var json = File.ReadAllText(fixturePath);
        var snapshot = JsonSerializer.Deserialize<DrawingSnapshot>(json);

        Assert.NotNull(snapshot);
        Assert.Equal("1.0.0", snapshot!.SchemaVersion);
        Assert.Equal("doc-demo-001", snapshot.DocId);
        Assert.Equal(2, snapshot.Sheets.Count);
        Assert.Equal(8, snapshot.Entities.Count);
        Assert.True(snapshot.Entities.Last().IsReadonlyXref);
    }
}
