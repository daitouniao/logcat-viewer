using System.Text.Json;
using Xunit;
using Next.Interop;

namespace Next.Tests;

/// <summary>维护请求组装（tasks 2.2）：目录按解析结果写入、可选上限缺省不写。</summary>
public class MaintenanceRequestTests
{
    [Fact]
    public void BuildsRequestWithAbsoluteDirs()
    {
        var cache = Path.Combine(Path.GetTempPath(), "maint-cache");
        var temp = Path.Combine(Path.GetTempPath(), "maint-temp");

        var json = LogcoreMaintenance.BuildRequest(cache, temp);

        using var doc = JsonDocument.Parse(json);
        var cacheDir = doc.RootElement.GetProperty("cacheDir").GetString();
        var tempDir = doc.RootElement.GetProperty("tempDir").GetString();
        Assert.Equal(cache, cacheDir);
        Assert.Equal(temp, tempDir);
        Assert.True(Path.IsPathRooted(cacheDir));
        Assert.True(Path.IsPathRooted(tempDir));
    }

    [Fact]
    public void OmitsOptionalLimits()
    {
        var json = LogcoreMaintenance.BuildRequest(
            Path.Combine(Path.GetTempPath(), "maint-cache"),
            Path.Combine(Path.GetTempPath(), "maint-temp"));

        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("entryLimitBytes", out _));
        Assert.False(doc.RootElement.TryGetProperty("dirLimitBytes", out _));
    }
}
