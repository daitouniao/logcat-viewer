using Avalonia.Threading;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 目录内 LRU 快速切换（dir-timeline tasks 4.2）：先落盘再关旧开新、LRU 排序、
/// 切回状态恢复。切换本体 = LoadFileAsync 顶替旧源（单文档约束）。
/// </summary>
[Collection("app-storage")]
public class DirWorkspaceSwitcherTests
{
    [Fact]
    public async Task SwitchClosesOldOpensNew()
    {
        var store = new DirWorkspaceStore(null);   // 内存态
        var ws = new DirWorkspaceController(store, @"D:\logs");

        // 打开 A 并落盘状态
        ws.OnOpened(@"D:\logs\a.log");
        ws.PersistCurrent(new FilterSnapshotSettings { Tag = "FromA" }, 10);

        // 切到 B：A 的状态已先行落盘（切换发起时保存），当前文档改为 B
        ws.OnOpened(@"D:\logs\b.log");
        ws.PersistCurrent(new FilterSnapshotSettings { Tag = "FromB" }, 20);

        Assert.Equal("b.log", ws.CurrentRel);
        Assert.Equal("FromA", ws.StateOf(@"D:\logs\a.log")?.Filter?.Tag);
        Assert.Equal(10, ws.StateOf("a.log")?.ScrollRow);
        Assert.Equal("FromB", ws.StateOf("b.log")?.Filter?.Tag);
        Assert.Equal(["b.log", "a.log"], ws.LruOrder);

        // 主视图同一时刻只持有一份文档：装载 B 后旧源被顶替（单文档内存约束）
        using var scope = new TempScope();
        var vm = new MainViewModel(MakeLocalization());
        var loadA = vm.LoadFileAsync(WriteLog(scope.Root, "a.log", "11-14 12:00:01.000  1  2 I Tag: a\n"));
        await PumpUntil(loadA);
        Assert.True(loadA.IsCompletedSuccessfully);
        var first = vm.Provider;
        Assert.NotNull(first);

        var loadB = vm.LoadFileAsync(WriteLog(scope.Root, "b.log", "11-14 13:00:00.000  1  2 I Tag: b\n"));
        await PumpUntil(loadB);
        Assert.True(loadB.IsCompletedSuccessfully);
        Assert.NotNull(vm.Provider);
        Assert.NotSame(first, vm.Provider);   // 双文档并存不存在
    }

    [Fact]
    public void LruOrder()
    {
        var store = new DirWorkspaceStore(null);
        var ws = new DirWorkspaceController(store, @"D:\logs");

        ws.OnOpened(@"D:\logs\a.log");
        ws.OnOpened(@"D:\logs\b.log");
        ws.OnOpened(@"D:\logs\c.log");
        ws.OnOpened(@"D:\logs\a.log");   // 重开 A 置前

        Assert.Equal(["a.log", "c.log", "b.log"], ws.LruOrder);

        // 循环切换目标：当前 A → forward 取更旧的 C，backward 环回取最旧的 B（环形循环）
        Assert.Equal("c.log", ws.NextInLru(forward: true));
        Assert.Equal("b.log", ws.NextInLru(forward: false));
    }

    [Fact]
    public async Task StateRestoredOnReturn()
    {
        using var scope = new TempScope();
        var store = new DirWorkspaceStore(null);
        var ws = new DirWorkspaceController(store, scope.Root);
        var vm = new MainViewModel(MakeLocalization());

        var a = WriteLog(scope.Root, "a.log", "11-14 12:00:01.000  1  2 I Tag: a\n11-14 12:00:02.000  1  2 I Tag: a2\n");
        ws.OnOpened(a);
        ws.PersistCurrent(new FilterSnapshotSettings { Tag = "KeepMe", LevelMask = 0 }, 1);

        // 切回 A：恢复每文件状态——过滤快照写回条件输入
        await PumpUntil(vm.LoadFileAsync(a));
        Assert.Equal("KeepMe", ws.StateOf(a)?.Filter?.Tag);
        await PumpUntil(vm.RestoreDirWorkspaceSnapshotAsync(ws.StateOf(a)?.Filter));

        // 快照回读确认条件已写入过滤控制器（自动生效链路随后重建视图）
        Assert.Equal("KeepMe", vm.CaptureDirWorkspaceSnapshot()?.Tag);
    }

    static async Task PumpUntil(Task task, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            await Task.Delay(20);
        }
        Assert.True(task.IsCompleted, "任务未在期限内完成（Dispatcher 泵送不足）");
    }

    static LocalizationService MakeLocalization()
    {
        var zh = new Dictionary<string, string>
        {
            ["Status.Ready"] = "READY",
            ["Status.Loading"] = "LOADING {0}",
            ["Status.Empty"] = "EMPTY",
            ["Status.Loaded"] = "LOADED {0}",
            ["Encoding.Utf8"] = "UTF-8",
            ["Error.LogcoreMissing"] = "MISSING {0}",
            ["Error.LoadFailed"] = "LOADFAILED {0} {1}",
            ["Error.OpenFailed"] = "OPENFAILED {0}",
        };
        return new LocalizationService(zh, zh, new NullSettings(), () => "zh-CN");
    }

    static string WriteLog(string root, string name, string content)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, content);
        return path;
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    /// <summary>每例独立持久化根（与 MainViewModelLifecycleTests 同法）。</summary>
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-dirs_ws-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (IOException) { }
        }
    }
}
