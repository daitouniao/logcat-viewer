using Xunit;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>设置存储残骸清理（storage-tmp-residue-cleanup 3.1–3.3）：初始化清理、时效过滤、失败降级。</summary>
[Collection("startup-log")]
public class SettingsStoreResidueCleanupTests
{
    static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string ResiduePath(string dir, string marker) =>
        Path.Combine(dir, $"next-settings.json.tmp.{marker}");

    [Fact]
    public void StaleResidueIsRemovedOnInitAndOtherFilesUntouched()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "next-settings.json");
        File.WriteAllText(path, "{ \"SchemaVersion\": 1 }");
        var residue = ResiduePath(dir, "42.abc123");
        File.WriteAllText(residue, "{}");
        File.SetLastWriteTime(residue, DateTime.Now.AddMinutes(-11));
        var bystander = Path.Combine(dir, "unrelated.txt");
        File.WriteAllText(bystander, "keep");

        new JsonNextSettingsStore(path);

        Assert.False(File.Exists(residue));       // 历史残骸被清理
        Assert.True(File.Exists(path));           // 设置文件本身不受影响
        Assert.True(File.Exists(bystander));      // 非残骸文件不受影响
    }

    [Fact]
    public void FreshResidueIsKept()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "next-settings.json");
        var residue = ResiduePath(dir, "43.def456");
        File.WriteAllText(residue, "{}");   // 刚写入，最后写入时间在阈值内：可能是并存实例在途写入

        new JsonNextSettingsStore(path);

        Assert.True(File.Exists(residue));   // 阈值内不删除（spec：不误删活跃临时文件）
    }

    [Fact]
    public void LockedResidueDoesNotBreakStore()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "next-settings.json");
        var residue = ResiduePath(dir, "44.ghi789");
        File.WriteAllText(residue, "{}");
        File.SetLastWriteTime(residue, DateTime.Now.AddMinutes(-11));

        using (new FileStream(residue, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var store = new JsonNextSettingsStore(path);   // 占用中的残骸：清理跳过，构造不抛
            Assert.True(File.Exists(residue));             // 删不掉的残骸保留
            Assert.Null(store.Load());                     // 设置文件缺失按无设置处理
            store.Save(new NextSettings { Lang = "zh-CN" }); // 保存不受影响
        }

        var reloaded = new JsonNextSettingsStore(path).Load();   // 锁释放后再构造：残骸此时被回收
        Assert.NotNull(reloaded);
        Assert.Equal("zh-CN", reloaded!.Lang);
        Assert.False(File.Exists(residue));
    }
}
