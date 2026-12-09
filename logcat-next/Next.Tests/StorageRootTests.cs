using Xunit;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// 持久化根解析（tasks 1.2）：分支覆盖、同根布局、临时目录不跟根。
/// change next-storage-root-unify：用户应用数据目录不再是候选——应用目录不可写即降级仅会话内，
/// 且降级携带探测失败原因供明示。
/// </summary>
public class StorageRootTests
{
    sealed class FixedProbe(params string[] writable) : IDirectoryProbe
    {
        public DirectoryProbeResult Probe(string directory) =>
            writable.Contains(directory, StringComparer.OrdinalIgnoreCase)
                ? DirectoryProbeResult.Ok()
                : DirectoryProbeResult.Fail(DirectoryProbeFailure.Unauthorized, "denied");
    }

    static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void UsesExecutableDirectoryWhenWritable()
    {
        var exe = Path.Combine(TempRoot(), "exe");
        var temp = Path.Combine(TempRoot(), "temp");

        var resolved = StorageRootResolver.Resolve([exe], new FixedProbe(exe), temp);

        Assert.False(resolved.SessionOnly);
        Assert.Null(resolved.FallbackReason);
        var roots = resolved.Roots;
        Assert.Equal(exe, roots.Root);
        Assert.Equal(Path.Combine(exe, "next-settings.json"), roots.SettingsPath);
        Assert.Equal(Path.Combine(exe, "next-startup.log"), roots.LogPath);
        Assert.Equal(Path.Combine(exe, "cache", "core"), roots.CacheDir);
        Assert.Equal(Path.Combine(exe, "temp"), roots.TempDir);
    }

    [Fact]
    public void DefaultCandidatesOnlyExecutableDirectory()
    {
        // 新语义核心：候选列表只含应用所在目录——用户应用数据目录彻底退出候选，
        // 其可写与否不再影响降级行为（由 SessionOnlyCarriesLastProbeFailure 覆盖降级路径）
        var candidates = StorageRootResolver.DefaultCandidates();

        var candidate = Assert.Single(candidates);
        Assert.Equal(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), candidate);
    }

    [Fact]
    public void SessionOnlyCarriesLastProbeFailureAsFallbackReason()
    {
        var exe = Path.Combine(TempRoot(), "exe");
        var temp = Path.Combine(TempRoot(), "temp");

        var resolved = StorageRootResolver.Resolve([exe], new FixedProbe(), temp);

        Assert.True(resolved.SessionOnly);
        Assert.NotNull(resolved.FallbackReason);
        var reason = resolved.FallbackReason!;
        Assert.False(reason.Writable);
        Assert.Equal(DirectoryProbeFailure.Unauthorized, reason.Failure);
        Assert.Equal("denied", reason.Detail);
    }

    [Fact]
    public void RepeatedResolveResultsAreIndependent()
    {
        // 纯函数无全局状态：先降级再可写，两次结果互不污染（运行期不变由装配侧调用一次保证）
        var exe = Path.Combine(TempRoot(), "exe");
        var temp = Path.Combine(TempRoot(), "temp");

        var first = StorageRootResolver.Resolve([exe], new FixedProbe(), temp);
        var second = StorageRootResolver.Resolve([exe], new FixedProbe(exe), temp);

        Assert.True(first.SessionOnly);
        Assert.False(second.SessionOnly);
        Assert.Null(second.FallbackReason);
        Assert.Equal(exe, second.Roots.Root);
    }

    [Fact]
    public void RealProbeRejectsPathThatIsAFile()
    {
        var file = Path.Combine(TempRoot(), "file");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");

        var result = new FileSystemProbe().Probe(file);

        Assert.False(result.Writable);
    }
}
