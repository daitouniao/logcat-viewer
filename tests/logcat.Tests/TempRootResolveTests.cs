using System.IO;
using Xunit;

namespace logcat.Tests;

/// <summary>TempRoot.ResolveRoot 三分支（D2）：不碰进程环境变量，以参数直喂。</summary>
public class TempRootResolveTests
{
    [Fact]
    public void 未置位_回溯仓库根下默认路径()
    {
        var root = TempRoot.ResolveRoot(null);
        Assert.Equal(TempRoot.ResolveRoot(string.Empty), root);
        // 默认根：…/tests/logcat.Tests/tmp，且不在测试运行目录（bin）之下
        Assert.EndsWith(
            Path.Combine("tests", "logcat.Tests", "tmp"),
            root,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            Path.Combine("bin", "Debug"),
            root,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 置位_返回自定义目录且自动创建()
    {
        var custom = Path.Combine(Path.GetTempPath(), $"logcat-test-root-{Guid.NewGuid():N}");
        try
        {
            Assert.False(Directory.Exists(custom));
            Assert.Equal(custom, TempRoot.ResolveRoot(custom));
            Assert.True(Directory.Exists(custom));
        }
        finally
        {
            // 不删：该目录可能落在会拦截删除的环境里，清理交给系统临时目录策略
        }
    }

    [Fact]
    public void 置位_路径被同名文件占用_直接抛不回退()
    {
        var blocker = Path.Combine(Path.GetTempPath(), $"logcat-test-root-{Guid.NewGuid():N}");
        File.WriteAllText(blocker, "x");
        // 同名文件占用 → CreateDirectory 抛 IOException（Windows 口径），不静默回退
        Assert.Throws<IOException>(() => TempRoot.ResolveRoot(blocker));
    }
}
