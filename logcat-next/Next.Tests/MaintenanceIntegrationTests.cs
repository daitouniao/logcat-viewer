using Xunit;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 真实 logcore.dll 的维护与收尾（tasks 2.4 / 5.1 / 5.2）。
/// 前置：cargo build（开发树回退即可命中 logcore/target/debug）。
/// </summary>
public class MaintenanceIntegrationTests
{
    [Fact]
    public void RejectsRelativeCacheDir()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"maint-rel-{Guid.NewGuid():N}");
        var request = LogcoreMaintenance.BuildRequest("cache", tempDir);

        var error = Assert.Throws<LogcoreException>(() => LogcoreMaintenance.Maintain(request));

        Assert.Equal(LogcoreErrorCodes.InvalidArg, error.Code);
        Assert.Equal("cacheDir", error.Field);
        Assert.False(Directory.Exists(tempDir), "请求被拒时不得触发目录操作");
    }

    [Fact]
    public void CleansOrphanArtifactsAndIsIdempotent()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"maint-int-{Guid.NewGuid():N}");
        var cache = Path.Combine(baseDir, "cache");
        var temp = Path.Combine(baseDir, "temp");
        var corrupt = Path.Combine(cache, "bad_0123456789abcdef.lcs");
        var residue = Path.Combine(cache, "bad_0123456789abcdef.lcs.tmp-42");
        var spool = Path.Combine(temp, "logcat_spool_7");
        var capture = Path.Combine(temp, "logcat_live_20261114_120000_8.log");
        try
        {
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(temp);
            File.WriteAllBytes(corrupt, [1, 2, 3]);
            File.WriteAllBytes(residue, [4, 5]);
            Directory.CreateDirectory(spool);
            File.WriteAllText(Path.Combine(spool, "a.log"), "x");
            File.WriteAllText(capture, "y");

            var request = LogcoreMaintenance.BuildRequest(cache, temp);
            var first = LogcoreMaintenance.Maintain(request);
            Assert.Equal("Ok", first.Status);
            Assert.True(first.RemovedCorrupt >= 1, "损坏缓存条目应被清理");
            Assert.True(first.RemovedTempWrites >= 1, "写入残留应被清理");
            Assert.True(first.RemovedOrphans >= 2, "无主暂存与采集残留应被清理");
            Assert.True(first.FreedBytes > 0, "释放字节数应为正");
            Assert.False(File.Exists(corrupt));
            Assert.False(File.Exists(residue));
            Assert.False(Directory.Exists(spool));
            Assert.False(File.Exists(capture));

            var second = LogcoreMaintenance.Maintain(request);
            Assert.Equal(0ul, second.RemovedCorrupt);
            Assert.Equal(0ul, second.RemovedTempWrites);
            Assert.Equal(0ul, second.RemovedOrphans);
        }
        finally
        {
            TryDeleteDirectory(baseDir);
        }
    }

    [Fact]
    public void ShutdownIsIdempotent()
    {
        LogcoreMaintenance.Shutdown();
        LogcoreMaintenance.Shutdown();
    }

    static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
    }
}
