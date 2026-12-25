using Xunit;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>清理助手直测（storage-tmp-residue-cleanup design D3）：返回删除计数、空目录与缺失目录短路。</summary>
[Collection("startup-log")]
public class AtomicWriteResidueTests
{
    static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void CleanupReturnsDeletedCountAndSkipsFreshAndForeignFiles()
    {
        var dir = TempDirectory();
        var target = Path.Combine(dir, "next-settings.json");
        var stale1 = Path.Combine(dir, "next-settings.json.tmp.42.aaa");
        var stale2 = Path.Combine(dir, "next-settings.json.tmp.43.bbb");
        var fresh = Path.Combine(dir, "next-settings.json.tmp.44.ccc");
        var foreign = Path.Combine(dir, "unrelated.json.tmp.42.ddd");   // 前缀不符：非本目标残骸
        foreach (var path in new[] { stale1, stale2, fresh, foreign })
        {
            File.WriteAllText(path, "{}");
        }
        File.SetLastWriteTime(stale1, DateTime.Now.AddMinutes(-11));
        File.SetLastWriteTime(stale2, DateTime.Now.AddMinutes(-11));

        var removed = AtomicWriteResidue.Cleanup(target);

        Assert.Equal(2, removed);                    // 只计删掉的过时残骸
        Assert.False(File.Exists(stale1));
        Assert.False(File.Exists(stale2));
        Assert.True(File.Exists(fresh));             // 阈值内保留
        Assert.True(File.Exists(foreign));           // 前缀不符不碰
    }

    [Fact]
    public void CleanupReturnsZeroWhenDirectoryMissing()
    {
        var removed = AtomicWriteResidue.Cleanup(
            Path.Combine(TempDirectory(), "no-such-dir", "next-settings.json"));

        Assert.Equal(0, removed);
    }
}
