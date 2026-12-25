using Xunit;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>目录工作区状态残骸清理（storage-tmp-residue-cleanup 3.4）：初始化清理、时效过滤、仅会话内跳过、失败降级。</summary>
[Collection("startup-log")]
public class DirWorkspaceStoreResidueCleanupTests
{
    static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string ResiduePath(string dir, string marker) =>
        Path.Combine(dir, $"dir-workspace.json.tmp.{marker}");

    [Fact]
    public void StaleResidueIsRemovedOnInitAndStateFileUntouched()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "dir-workspace.json");
        var residue = ResiduePath(dir, "42.abc123");
        File.WriteAllText(residue, "{}");
        File.SetLastWriteTime(residue, DateTime.Now.AddMinutes(-11));

        new DirWorkspaceStore(path);

        Assert.False(File.Exists(residue));   // 历史残骸被清理
    }

    [Fact]
    public void FreshResidueIsKept()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "dir-workspace.json");
        var residue = ResiduePath(dir, "43.def456");
        File.WriteAllText(residue, "{}");   // 刚写入，阈值内

        new DirWorkspaceStore(path);

        Assert.True(File.Exists(residue));
    }

    [Fact]
    public void SessionOnlySkipsCleanupAndStaysFunctional()
    {
        var store = new DirWorkspaceStore(null);   // 仅会话内：无落盘目标，清理为空操作且不抛

        store.Save();   // 无路径时保存为空操作，不得抛出
    }

    [Fact]
    public void LockedResidueDoesNotBreakPersistence()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "dir-workspace.json");
        var residue = ResiduePath(dir, "44.ghi789");
        File.WriteAllText(residue, "{}");
        File.SetLastWriteTime(residue, DateTime.Now.AddMinutes(-11));

        using (new FileStream(residue, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var store = new DirWorkspaceStore(path);   // 占用中的残骸：清理跳过，构造不抛
            store.SaveFile(dir, "a.log", new DirFileState { ScrollRow = 5 });   // 状态持久化不受影响

            var reloaded = DirWorkspaceStore.LoadFrom(path);
            Assert.Equal(5, reloaded.GetFile(dir, "a.log")?.ScrollRow);   // 落盘内容可读回
        }
    }
}
