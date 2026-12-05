using Xunit;
using Next.App.Services;

namespace Next.Tests;

/// <summary>拖放路径判定（design D3 / spec 拖入内容的接受范围与多文件取舍）。</summary>
public class FileDropResolverTests
{
    [Fact]
    public void ReturnsSingleFilePath()
    {
        var path = FileDropResolver.Resolve([@"C:\logs\app.log"]);

        Assert.Equal(@"C:\logs\app.log", path);
    }

    [Fact]
    public void ReturnsFirstOfMultipleFiles()
    {
        var path = FileDropResolver.Resolve([@"C:\logs\a.log", @"C:\logs\b.log", @"C:\logs\c.log"]);

        Assert.Equal(@"C:\logs\a.log", path);
    }

    [Fact]
    public void SkipsMissingLocalPathAndTakesNext()
    {
        var path = FileDropResolver.Resolve([null, @"", @"C:\logs\b.log"]);

        Assert.Equal(@"C:\logs\b.log", path);
    }

    [Fact]
    public void SkipsDirectory()
    {
        var dir = AppContext.BaseDirectory;   // 确定存在的目录
        var path = FileDropResolver.Resolve([dir, @"C:\logs\b.log"]);

        Assert.Equal(@"C:\logs\b.log", path);
    }

    [Fact]
    public void ReturnsNullForEmptySet()
    {
        Assert.Null(FileDropResolver.Resolve([]));
    }

    [Fact]
    public void SkipsWhitespacePaths()
    {
        var path = FileDropResolver.Resolve(["   ", "\t", @"C:\logs\b.log"]);

        Assert.Equal(@"C:\logs\b.log", path);
    }

    [Fact]
    public void ReturnsNullWhenOnlyUnavailableCandidates()
    {
        Assert.Null(FileDropResolver.Resolve([null, "", "  "]));
    }
}
