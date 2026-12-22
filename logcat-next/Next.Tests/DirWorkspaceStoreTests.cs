using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>目录工作区存储（dir-timeline tasks 4.1）：变更即落盘、原子写、损坏重建。</summary>
[Collection("app-storage")]
public class DirWorkspaceStoreTests
{
    [Fact]
    public void PersistsOnChange()
    {
        var path = TempPath("dws-persist");
        try
        {
            var store = new DirWorkspaceStore(path);
            var filter = new FilterSnapshotSettings { Tag = "TagA", Pid = "42" };
            store.SaveFile(@"D:\logs\run1", "a.log", new DirFileState { Filter = filter, ScrollRow = 123 });
            store.TouchLru(@"D:\logs\run1", "a.log");

            // 重新加载（模拟下一次访问）：状态与 LRU 均在
            var reloaded = DirWorkspaceStore.LoadFrom(path);
            var state = reloaded.GetFile(@"D:\logs\run1\", "a.log");
            Assert.NotNull(state);
            Assert.Equal("TagA", state!.Filter?.Tag);
            Assert.Equal(123, state.ScrollRow);
            Assert.Equal(["a.log"], reloaded.For(@"D:\logs\run1").Lru);
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void AtomicWriteSurvivesCorruptFile()
    {
        var path = TempPath("dws-corrupt");
        var dir = Path.GetDirectoryName(path)!;
        try
        {
            // 先写一份合法数据
            var store = new DirWorkspaceStore(path);
            store.SaveFile("dir", "a.log", new DirFileState { ScrollRow = 7 });
            Assert.True(File.Exists(path));

            // 文件损坏：重建为空，不抛异常
            File.WriteAllText(path, "{ not valid json !!");
            var rebuilt = DirWorkspaceStore.LoadFrom(path);
            Assert.Null(rebuilt.GetFile("dir", "a.log"));

            // 重建后可正常写入（不留半写临时文件）
            rebuilt.SaveFile("dir", "b.log", new DirFileState { ScrollRow = 9 });
            var reread = DirWorkspaceStore.LoadFrom(path);
            Assert.Equal(9, reread.GetFile("dir", "b.log")?.ScrollRow);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp.*"));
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
