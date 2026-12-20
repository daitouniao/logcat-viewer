using Avalonia.Threading;
using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 文件外部变更监测生命周期与重载（tasks 2.1–2.4）：装载成功启动 / 换文件、采集、关闭、
/// 重载失败停止；代次与路径校验；确认后的整份重载与失败错误提示；手动重载门控。
/// 监测器经工厂注入（手动调度推进），装载走真实引擎（TempScope 口径）。
/// </summary>
[Collection("app-storage")]
public class MainViewModelReloadTests
{
    static readonly DateTime BaseWrite = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>手动调度：注册的 tick 可反复推进（复刻重复轮询语义）。</summary>
    sealed class ManualScheduler
    {
        readonly List<Action> _ticks = [];

        public IDisposable Schedule(TimeSpan _, Action tick)
        {
            _ticks.Add(tick);
            return new Stub();
        }

        public void Advance()
        {
            foreach (var tick in _ticks.ToArray())
            {
                tick();
            }
        }

        sealed class Stub() : IDisposable
        {
            public void Dispose() { }
        }
    }

    /// <summary>监测器工厂：记录创建实例，戳源测试可控（不经真实文件事件）。</summary>
    sealed class FakeMonitorFactory
    {
        FileStamp? _current = new(1, BaseWrite);

        public List<FileChangeMonitor> Created { get; } = [];

        public ManualScheduler Scheduler { get; } = new();

        public FileChangeMonitor Create(string path)
        {
            var monitor = new FileChangeMonitor(path, _ => _current, Scheduler.Schedule);
            Created.Add(monitor);
            return monitor;
        }

        public void SetStamp(long length) => _current = new FileStamp(length, BaseWrite.AddSeconds(length));

        public void SetMissing() => _current = null;
    }

    static LocalizationService MakeLocalization()
    {
        var zh = new Dictionary<string, string>
        {
            ["Status.Ready"] = "READY",
            ["Status.Loading"] = "LOADING {0}",
            ["Status.Loaded"] = "LOADED {0}",
            ["Status.Empty"] = "EMPTY",
            ["Encoding.Utf8"] = "UTF-8",
            ["Error.Load.NotFound"] = "NOTFOUND",
            ["Error.LoadFailed"] = "LOADFAILED",
            ["Error.OpenFailed"] = "OPENFAILED {0}",
            ["Error.LogcoreMissing"] = "MISSING {0}",
        };
        return new LocalizationService(zh, zh, new NullSettings(), () => "zh-CN");
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    static string WriteLog(string root, int rows)
    {
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < rows; i++)
        {
            builder.Append($"11-24 10:00:{(i / 60 % 60):D2}.{(i * 7 % 1000):D3}  1  1 I Tag : message {i}\n");
        }
        var path = Path.Combine(root, $"reload-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    static async Task PumpUntil(Task task, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs(null);
        Assert.True(task.IsCompletedSuccessfully, "任务未在时限内完成");
        await task;
    }

    /// <summary>重载流程时限：并行全量下引擎首次装载可能抖动，放宽到 30 s 防误报。</summary>
    static readonly TimeSpan ReloadTimeout = TimeSpan.FromSeconds(30);

    static async Task PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            if (condition())
            {
                return;
            }
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs(null);
        Assert.True(condition(), "条件未在时限内满足");
    }

    // ── 2.1 监测生命周期 ──

    [Fact]
    public async Task MonitorStartsAfterLoad()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 2);

        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);

        Assert.Equal(path, vm.MonitoredPathForTest);
        var monitor = vm.FileMonitorForTest;
        Assert.NotNull(monitor);
        Assert.Equal(path, monitor!.Path);
        Assert.False(monitor.IsStopped);
        Assert.Single(factory.Created);
    }

    [Fact]
    public async Task StopsOnFileSwitch()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var pathA = WriteLog(scope.Root, 1);
        var pathB = WriteLog(scope.Root, 2);

        await PumpUntil(vm.LoadFileAsync(pathA), ReloadTimeout);
        var monitorA = vm.FileMonitorForTest;
        Assert.NotNull(monitorA);

        await PumpUntil(vm.LoadFileAsync(pathB), ReloadTimeout);

        Assert.True(monitorA!.IsStopped);
        Assert.Equal(pathB, vm.MonitoredPathForTest);
        Assert.Equal(pathB, vm.FileMonitorForTest!.Path);
    }

    [Fact]
    public async Task StopsOnCaptureStart()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var monitor = vm.FileMonitorForTest;
        Assert.NotNull(monitor);

        vm.ResetForCaptureForTest();   // 开始采集走同一重置路径（StartCaptureAsync → ResetForCapture）

        Assert.True(monitor!.IsStopped);
        Assert.Null(vm.FileMonitorForTest);
    }

    [Fact]
    public async Task StopsOnDocumentClose()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var monitor = vm.FileMonitorForTest;
        Assert.NotNull(monitor);

        vm.OnWindowClosed();

        Assert.True(monitor!.IsStopped);
        Assert.Null(vm.FileMonitorForTest);
    }

    [Fact]
    public async Task StopsAfterReloadFailure()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var monitor = vm.FileMonitorForTest;
        Assert.NotNull(monitor);
        File.Delete(path);

        await PumpUntil(vm.ReloadCurrentFileAsync(), ReloadTimeout);

        Assert.True(monitor!.IsStopped);
        Assert.Null(vm.FileMonitorForTest);   // 失败不重启监测
    }

    // ── 2.2 代次与路径校验 ──

    [Fact]
    public async Task IgnoresStaleGeneration()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var pathA = WriteLog(scope.Root, 1);
        var pathB = WriteLog(scope.Root, 2);
        await PumpUntil(vm.LoadFileAsync(pathA), ReloadTimeout);
        var monitorA = vm.FileMonitorForTest;
        await PumpUntil(vm.LoadFileAsync(pathB), ReloadTimeout);
        var confirms = new List<(string Path, bool Missing)>();
        vm.ConfirmFileChanged = (p, missing) =>
        {
            confirms.Add((p, missing));
            return Task.FromResult(true);
        };

        // 旧监测回调：监测器已换代，即使路径恰为当前文档也不提示
        vm.RaiseFileChangedForTest(monitorA, pathB, FileChangeKind.Modified);
        await PumpUntil(() => true, TimeSpan.FromMilliseconds(100));

        Assert.Empty(confirms);
    }

    [Fact]
    public async Task IgnoresOtherPath()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var confirms = new List<(string Path, bool Missing)>();
        vm.ConfirmFileChanged = (p, missing) =>
        {
            confirms.Add((p, missing));
            return Task.FromResult(true);
        };

        vm.RaiseFileChangedForTest(vm.FileMonitorForTest, "other.log", FileChangeKind.Modified);
        await PumpUntil(() => true, TimeSpan.FromMilliseconds(100));

        Assert.Empty(confirms);
        Assert.False(vm.FileMonitorForTest!.IsStopped);   // 路径不匹配不消耗一次性提示
    }

    // ── 2.3 确认后的整份重载 ──

    [Fact]
    public async Task ConfirmReloadsSamePath()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var oldMonitor = vm.FileMonitorForTest;
        var confirms = new List<(string Path, bool Missing)>();
        vm.ConfirmFileChanged = (p, missing) =>
        {
            confirms.Add((p, missing));
            return Task.FromResult(true);
        };

        File.AppendAllText(path, "11-24 10:00:01.000  1  1 I Tag : message x\n");
        factory.SetStamp(2);   // 模拟外部追加后的戳变化
        factory.Scheduler.Advance();

        await PumpUntil(
            () => vm.TotalRows == 2
                && vm.FileMonitorForTest is not null
                && !ReferenceEquals(vm.FileMonitorForTest, oldMonitor),
            ReloadTimeout);

        var confirm = Assert.Single(confirms);
        Assert.Equal(path, confirm.Path);
        Assert.False(confirm.Missing);
        Assert.Equal(path, vm.MonitoredPathForTest);   // 重载成功以新基线重启
    }

    [Fact]
    public async Task CancelKeepsDocumentAndStaysSilent()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var confirms = new List<(string Path, bool Missing)>();
        vm.ConfirmFileChanged = (p, missing) =>
        {
            confirms.Add((p, missing));
            return Task.FromResult(false);
        };

        factory.SetStamp(2);
        factory.Scheduler.Advance();
        await PumpUntil(() => confirms.Count == 1, ReloadTimeout);
        factory.SetStamp(3);
        factory.Scheduler.Advance();
        await PumpUntil(() => true, TimeSpan.FromMilliseconds(100));

        Assert.Single(confirms);   // 取消后本装载周期不再打扰
        Assert.Equal(1ul, vm.TotalRows);   // 当前文档保持不变
        Assert.Null(vm.FileMonitorForTest);
    }

    [Fact]
    public async Task ReloadRestoresFilterFromSnapshot()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var query = new ReloadQueryStub();
        var vm = new MainViewModel(MakeLocalization(), openQuery: _ => query, createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, ReloadTimeout);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 1000 }, 1000);
        vm.SetPathsForTest(null, path);
        vm.FilterText = "hit";
        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));
        Assert.True(vm.IsFilterActive);

        await PumpUntil(vm.ReloadCurrentFileAsync(), ReloadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, ReloadTimeout);

        Assert.True(vm.IsFilterActive);   // 重载复用装载路径：按快照恢复过滤（本 change D3）
        Assert.Equal("hit", vm.FilterText);
        Assert.Equal(1ul, vm.TotalRows);
    }

    [Fact]
    public async Task ReloadFailureShowsExistingError()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        File.Delete(path);

        await PumpUntil(vm.ReloadCurrentFileAsync(), ReloadTimeout);

        Assert.Equal("NOTFOUND", vm.StatusText);   // 走既有装载失败文案
        // plan 阶段失败发生在 commit 之前：不进入装载，旧文档视图保留（无半新半旧内容）
        Assert.NotNull(vm.Provider);
        Assert.Equal(1ul, vm.TotalRows);
    }

    // ── 2.4 手动重新加载入口与门控 ──

    [Fact]
    public void ManualReloadEnabledOnlyForLoadedFile()
    {
        var vm = new MainViewModel(MakeLocalization());
        Assert.False(vm.CanReloadFile);   // 无文件文档

        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10);
        vm.SetPathsForTest(null, "opened.log");
        Assert.True(vm.CanReloadFile);   // 装载完成、非采集 / 导出 / 装载中

        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.False(vm.CanReloadFile);   // 采集期禁用

        vm.SetCaptureStateForTest(CaptureState.Idle);
        Assert.True(vm.CanReloadFile);
    }

    [Fact]
    public async Task ManualReloadRunsWithoutChanges()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        var oldMonitor = vm.FileMonitorForTest;
        Assert.NotNull(oldMonitor);

        await PumpUntil(vm.ReloadCurrentFileAsync(), ReloadTimeout);

        Assert.Equal(1ul, vm.TotalRows);   // 文件无变化也整份重载
        Assert.StartsWith("LOADED 1", vm.StatusText);
        Assert.Contains("UTF-8", vm.StatusText);   // 状态栏编码段随装载回执（design D7）
        Assert.True(oldMonitor!.IsStopped);
        Assert.NotNull(vm.FileMonitorForTest);   // 重载成功以新基线重启监测
        Assert.Equal(path, vm.MonitoredPathForTest);
    }

    [Fact]
    public async Task ManualReloadBlockedDuringCapture()
    {
        using var scope = new TempScope();
        var factory = new FakeMonitorFactory();
        var vm = new MainViewModel(MakeLocalization(), createFileMonitor: factory.Create);
        var path = WriteLog(scope.Root, 1);
        await PumpUntil(vm.LoadFileAsync(path), ReloadTimeout);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.False(vm.CanReloadFile);

        await vm.ReloadCurrentFileAsync();   // 门控拒绝：不启动第二次装载
        Dispatcher.UIThread.RunJobs(null);

        Assert.Equal(1ul, vm.TotalRows);
        Assert.Equal(CaptureState.Capturing, vm.CaptureState);
    }

    /// <summary>假查询源：过滤套用与清除断言（真实引擎查询不经此路径）。</summary>
    sealed class ReloadQueryStub : IQueryPageSource, IDisposable
    {
        public ulong RowCount => 0;

        public long? Resolve(long docRow) => 0;

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;

        public void Dispose() { }
    }

    /// <summary>每例独立持久化根，并装配 AppStorage（装载流程读取 Roots/Settings）。</summary>
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-reload-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
