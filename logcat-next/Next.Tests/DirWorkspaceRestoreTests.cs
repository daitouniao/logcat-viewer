using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>跨会话恢复（dir-timeline tasks 4.3）：重启后打开同目录同文件恢复过滤与滚动位置。</summary>
public class DirWorkspaceRestoreTests
{
    [Fact]
    public void RestoreAfterRestart()
    {
        var path = TempPath("dws-restart");
        try
        {
            // 会话一：打开 A 设置过滤与滚动（变更即落盘），随后进程结束
            var filter = new FilterSnapshotSettings { Tag = "Net", Pid = "1000", MarkedOnly = true };
            var sessionStore = new DirWorkspaceStore(path);
            sessionStore.SaveFile("run", "a.log", new DirFileState { Filter = filter, ScrollRow = 555 });
            sessionStore.TouchLru("run", "a.log");

            // 会话二（重启）：新实例从磁盘加载，状态完整恢复
            var restarted = DirWorkspaceStore.LoadFrom(path);
            var state = restarted.GetFile("run", "a.log");
            Assert.NotNull(state);
            Assert.Equal("Net", state!.Filter?.Tag);
            Assert.Equal("1000", state.Filter?.Pid);
            Assert.True(state.Filter?.MarkedOnly);
            Assert.Equal(555, state.ScrollRow);

            // LRU 跨会话保留，切回顺序可复现
            Assert.Equal(["a.log"], restarted.For("run").Lru);
        }
        finally
        {
            Cleanup(path);
        }
    }

    static string TempPath(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "dir-workspace.json");
    }

    static void Cleanup(string path)
    {
        try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch (IOException) { }
    }
}
