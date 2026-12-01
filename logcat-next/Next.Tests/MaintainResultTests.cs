using System.Text.Json;
using Xunit;
using Next.Interop;

namespace Next.Tests;

/// <summary>维护结果解析（tasks 2.3）：成功 / 部分失败状态与七项统计。</summary>
public class MaintainResultTests
{
    static MaintainResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return MaintainResult.Parse(doc.RootElement);
    }

    [Fact]
    public void ParsesOkStats()
    {
        var result = Parse("""
        {"status":"Ok","removedCorrupt":1,"removedTempWrites":2,"removedOrphans":3,
         "skippedInUse":4,"evicted":5,"kept":6,"freedBytes":7}
        """);

        Assert.Equal("Ok", result.Status);
        Assert.False(result.IsPartial);
        Assert.Equal(1ul, result.RemovedCorrupt);
        Assert.Equal(2ul, result.RemovedTempWrites);
        Assert.Equal(3ul, result.RemovedOrphans);
        Assert.Equal(4ul, result.SkippedInUse);
        Assert.Equal(5ul, result.Evicted);
        Assert.Equal(6ul, result.Kept);
        Assert.Equal(7ul, result.FreedBytes);
    }

    [Fact]
    public void ParsesPartial()
    {
        var result = Parse("""
        {"status":"Partial","removedCorrupt":0,"removedTempWrites":0,"removedOrphans":0,
         "skippedInUse":0,"evicted":0,"kept":2,"freedBytes":0}
        """);

        Assert.Equal("Partial", result.Status);
        Assert.True(result.IsPartial);
        Assert.Equal(2ul, result.Kept);
    }

    [Fact]
    public void ParsesSkippedInUse()
    {
        var result = Parse("""
        {"status":"Ok","removedCorrupt":0,"removedTempWrites":0,"removedOrphans":0,
         "skippedInUse":9,"evicted":0,"kept":0,"freedBytes":0}
        """);

        Assert.Equal(9ul, result.SkippedInUse);
    }
}
