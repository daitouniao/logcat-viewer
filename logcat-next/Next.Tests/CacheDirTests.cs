using System.Text.Json.Nodes;
using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>请求目录（tasks 4.1 / 4.2）：缓存走持久化根，临时目录保持系统临时目录。</summary>
public class CacheDirTests
{
    sealed class AlwaysProbe : IDirectoryProbe
    {
        public DirectoryProbeResult Probe(string directory) => DirectoryProbeResult.Ok();
    }

    sealed class NeverProbe : IDirectoryProbe
    {
        public DirectoryProbeResult Probe(string directory) =>
            DirectoryProbeResult.Fail(DirectoryProbeFailure.Unauthorized, "denied");
    }

    static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));

    static JsonNode Request(StorageRoots roots) =>
        JsonNode.Parse(LogFileLoader.BuildRequest(@"C:\logs\a.log", roots))!;

    [Fact]
    public void RequestUsesPersistentCacheDir()
    {
        var root = TempRoot();
        var temp = Path.Combine(Path.GetTempPath(), "logcat-next");
        var roots = StorageRootResolver.Resolve([root], new AlwaysProbe(), temp).Roots;
        try
        {
            var json = Request(roots);
            Assert.Equal(roots.CacheDir, (string)json["options"]!["sidecar"]!["dir"]!);
            Assert.Equal(roots.TempDir, (string)json["options"]!["tempDir"]!);
            Assert.Equal(Path.Combine(root, "cache", "core"), roots.CacheDir);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void FallsBackToTempWhenSessionOnly()
    {
        var temp = Path.Combine(Path.GetTempPath(), "logcat-next");
        var roots = StorageRootResolver.Resolve([TempRoot()], new NeverProbe(), temp).Roots;

        var json = Request(roots);

        Assert.True(roots.SessionOnly);
        Assert.Equal(Path.Combine(temp, "sidecar"), roots.CacheDir);
        Assert.Equal(roots.CacheDir, (string)json["options"]!["sidecar"]!["dir"]!);
    }

    [Fact]
    public void TempDirSitsUnderPersistentRoot()
    {
        var root = TempRoot();
        var systemTemp = Path.GetTempPath();
        var roots = StorageRootResolver.Resolve([root], new AlwaysProbe(), Path.Combine(systemTemp, "logcat-next")).Roots;
        try
        {
            Assert.Equal(Path.Combine(root, "temp"), roots.TempDir);
            Assert.False(roots.SessionOnly);
        }
        finally
        {
            TryDelete(root);
        }
    }

    static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // 测试清理失败不影响判定
        }
    }
}
