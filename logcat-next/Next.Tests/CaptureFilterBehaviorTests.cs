using System.Text.Json;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>采集态过滤控制器行为（tasks 2.x / 4.x / 5.x）。</summary>
public class CaptureFilterBehaviorTests
{
    static readonly Dictionary<string, string> Keys = new()
    {
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.Filtering"] = "Filtering…",
        ["Status.CaptureFilterSwitching"] = "Re-evaluating filter…",
        ["Status.CaptureRunning"] = "Capturing · {0} · {1:N0} rows",
        ["Status.CaptureEmpty"] = "No rows",
        ["Filter.Counter"] = "Hits {0:N0} / {1:N0} · {2}",
        ["Filter.Duration.SubMillisecond"] = "< 1 ms",
        ["Filter.Duration.Milliseconds"] = "{0} ms",
        ["Filter.Duration.Seconds"] = "{0:0.0} s",
        ["Error.FilterFailed"] = "Filter failed",
        ["Error.FilterFailedReason"] = "Filter failed: {0}",
    };

    sealed class Settings : ISettingsService
    {
        public string? Lang => null;
        public void SetLanguage(string langCode) { }
    }

    static LocalizationService Loc() =>
        new(Keys, Keys, new Settings(), () => "zh-CN");

    sealed class Query : IQueryPageSource, IDisposable
    {
        readonly long[] _hits;
        readonly Opener? _owner;
        public Query(long[] hits, Opener? owner = null, int ord = 0)
        {
            _hits = hits;
            _owner = owner;
            Ord = ord;
        }
        public int Ord { get; }
        public bool Disposed { get; private set; }
        public ulong RowCount => (ulong)_hits.Length;
        public long? Resolve(long docRow) => _hits.Length == 0 ? null : _hits[Math.Clamp((int)docRow, 0, _hits.Length - 1)];
        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;
        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
        public void Dispose()
        {
            if (_owner is { } owner)
            {
                // 可观察的释放耗时：断言「释放完成先于开启」的时序锚点
                Thread.Sleep(owner.DisposeDelayMs);
                owner.LogDispose(Ord);
            }
            Disposed = true;
        }
    }

    sealed class Opener
    {
        readonly List<string> _log = [];
        public int FailOn { get; set; }
        public ManualResetEventSlim? Gate { get; set; }
        public int DisposeDelayMs { get; set; }
        public int BusyFailures { get; set; }
        public int LifecycleFailures { get; set; }
        public int LifecycleCode { get; set; }
        public Action? OnOpen { get; set; }
        public int Opens { get; private set; }
        public List<Query> Created { get; } = [];
        public IReadOnlyList<string> Log => _log;

        public void LogDispose(int ord) => _log.Add($"dispose{ord}");

        public IQueryPageSource Open(string payload)
        {
            Opens++;
            Gate?.Wait(TimeSpan.FromSeconds(5));
            OnOpen?.Invoke();
            if (Opens <= BusyFailures)
            {
                throw new LogcoreException(
                    LogcoreErrorCodes.Busy,
                    new Dictionary<string, JsonElement>());
            }
            if (Opens <= LifecycleFailures)
            {
                throw new LogcoreException(
                    LifecycleCode,
                    new Dictionary<string, JsonElement>());
            }
            if (Opens == FailOn)
            {
                throw new InvalidOperationException("fail");
            }
            var query = new Query([0, 1, 2], this, Opens);
            Created.Add(query);
            _log.Add($"open{Opens}");
            return query;
        }
    }

    static FilterController Controller(Opener opener)
    {
        var c = new FilterController(Loc(), opener.Open) { LiveMode = true };
        c.Input = "hit";
        return c;
    }

    [Fact]
    public async Task ReleaseCompletesBeforeNextOpen()
    {
        var opener = new Opener { DisposeDelayMs = 100 };
        var controller = Controller(opener);
        await controller.ApplyAsync(0, 100);
        controller.Input = "next";

        await controller.ApplyAsync(0, 100);

        Assert.Equal(2, opener.Opens);
        Assert.Equal(["open1", "dispose1", "open2"], opener.Log);   // 释放完成先于下一次开启
        Assert.Single(opener.Created.Where(q => !q.Disposed));
    }

    [Fact]
    public async Task FailureFallsBackToFull()
    {
        var opener = new Opener { FailOn = 2 };
        var controller = Controller(opener);
        await controller.ApplyAsync(0, 100);
        controller.Input = "next";

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Null(controller.View);
        Assert.False(controller.IsActive);
        Assert.True(controller.HasError);
    }

    [Fact]
    public async Task ClearPendingReleaseAwaitedByNextOpen()
    {
        var opener = new Opener { DisposeDelayMs = 100 };
        var controller = Controller(opener);
        await controller.ApplyAsync(0, 100);
        controller.Clear(null);
        controller.Input = "hit";

        await controller.ApplyAsync(0, 100);

        Assert.Equal(2, opener.Opens);
        Assert.Equal(["open1", "dispose1", "open2"], opener.Log);   // 清除的释放完成先于下一次开启
    }

    // ── BUSY 重试与静默分流（tasks 2.x，design D3/D4）──

    [Fact]
    public async Task BusyRetriedSilentlyUntilSuccess()
    {
        var opener = new Opener { BusyFailures = 1 };
        var controller = Controller(opener);

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal(2, opener.Opens);              // 首次 BUSY 后自动重试一次
        Assert.True(controller.IsActive);
        Assert.False(controller.HasError);          // 全程无失败痕迹
        Assert.Null(controller.ErrorReasonKey);
    }

    [Fact]
    public async Task BusyExhaustedFallsBackSilently()
    {
        var opener = new Opener { BusyFailures = 99 };
        var controller = Controller(opener);

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Null(controller.View);               // 回落全量采集视图
        Assert.False(controller.IsActive);
        Assert.False(controller.HasError);          // 静默：不置任何错误
        Assert.Null(controller.ErrorReasonKey);
        Assert.Equal("hit", controller.Input);      // 输入保留
    }

    [Theory]
    [InlineData(LogcoreErrorCodes.Stopped)]
    [InlineData(LogcoreErrorCodes.Closed)]
    [InlineData(LogcoreErrorCodes.Failed)]
    [InlineData(LogcoreErrorCodes.HandleInvalid)]
    [InlineData(LogcoreErrorCodes.InvalidState)]
    public async Task LifecycleFailureFallsBackSilentlyWithoutRetry(int code)
    {
        var opener = new Opener { LifecycleFailures = 1, LifecycleCode = code };
        var controller = Controller(opener);

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Equal(1, opener.Opens);              // 生命周期码不重试
        Assert.Null(controller.View);
        Assert.False(controller.HasError);
        Assert.Null(controller.ErrorReasonKey);
    }

    [Fact]
    public async Task BusyRetryAbandonedWhenResetSupersedes()
    {
        var opener = new Opener();
        var controller = Controller(opener);
        opener.OnOpen = () => controller.Reset();   // 首次开启发起时装载新文件顶替

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Busy, action);    // 晚到请求按代次丢弃
        Assert.False(controller.HasError);          // 顶替方接管，不提示错误
    }

    [Fact]
    public async Task SilentFallbackRestoresCaptureStatus()
    {
        var opener = new Opener { BusyFailures = 99 };
        var vm = Vm(opener, out _);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.SetStatusForTest("Status.CaptureRunning", "dev", 0ul);   // 模拟采集启动设定的消息键
        vm.FilterText = "hit";

        await vm.ApplyFilterAsync(0);

        Assert.StartsWith("Capturing", vm.StatusText);      // 消息区恢复采集状态，不显示错误
        Assert.DoesNotContain("Filter failed", vm.StatusText);
    }

    [Fact]
    public async Task UpdateLiveCountsKeepsElapsed()
    {
        var opener = new Opener();
        var controller = Controller(opener);
        await controller.ApplyAsync(0, 100);
        var elapsed = controller.Elapsed;

        controller.UpdateLiveCounts(17, 500);

        Assert.Equal(17ul, controller.HitCount);
        Assert.Equal(500, ((FilterPageProvider)controller.View!).DocRows);
        Assert.Equal(elapsed, controller.Elapsed);
    }

    // ── 宿主门控 / 防抖 / 状态 ──

    sealed class StubAdb : IAdbService
    {
        public Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>([]);
        public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token) => Task.CompletedTask;
        public Task ClearLogAsync(string serial, CancellationToken token) => Task.CompletedTask;
    }

    sealed class Scheduler : IDisposable
    {
        public TimeSpan LastDelay { get; private set; }
        public Action? Due { get; private set; }
        public IDisposable Schedule(TimeSpan delay, Action due) { LastDelay = delay; Due = due; return this; }
        public void Fire() => Due?.Invoke();
        public void Dispose() { }
    }

    static MainViewModel Vm(Opener opener, out Scheduler scheduler)
    {
        var s = new Scheduler();
        scheduler = s;
        var vm = new MainViewModel(Loc(), opener.Open, s.Schedule, adb: new StubAdb());
        vm.AttachDocumentForTest(new StubView(), 100);
        return vm;
    }

    sealed class StubView : IViewRowSource
    {
        public ulong TotalRows { get; private set; } = 100;
        public event Action? Changed { add { } remove { } }
        public LogcorePageRow? TryGetRow(long index) => null;
        public LogcorePageRow? TryGetCachedRow(long index) => null;
        public bool HasFailedPages => false;
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) => Task.FromResult<LogcorePageRow[]?>([]);
        public void Prefetch(long start, int count) { }
    }

    [Fact]
    public void CaptureUsesLongerDebounceAndGates()
    {
        var vm = Vm(new Opener(), out var scheduler);
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        vm.FilterText = "hit";

        Assert.Equal(TimeSpan.FromMilliseconds(1000), scheduler.LastDelay);
        Assert.True(vm.TextFilterEnabled);
        Assert.True(vm.FilterEnabled);
        Assert.False(vm.MarkedOnlyEnabled);
        Assert.False(vm.CanSaveAs);
    }

    [Fact]
    public void StartingAndStoppingDisableFilterEntry()
    {
        var vm = Vm(new Opener(), out _);
        vm.SetCaptureStateForTest(CaptureState.Starting);
        Assert.False(vm.TextFilterEnabled);
        Assert.False(vm.FilterEnabled);
        vm.SetCaptureStateForTest(CaptureState.Stopping);
        Assert.False(vm.TextFilterEnabled);
        Assert.False(vm.FilterEnabled);
    }

    [Fact]
    public void EnterBypassesAutoApplyDelay()
    {
        var vm = Vm(new Opener(), out var scheduler);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FilterText = "hit";
        var due = scheduler.Due;

        var action = vm.ApplyFilterAsync(0).GetAwaiter().GetResult();

        Assert.Equal(FilterAction.Applied, action);
        Assert.Same(due, scheduler.Due);   // 未产生新的待生效计时
    }

    [Fact]
    public async Task CaptureApplyUsesHitCountAsViewRows()
    {
        var vm = Vm(new Opener(), out _);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FilterText = "hit";

        var action = await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal(3ul, vm.ViewRowCount);
        Assert.Equal(100ul, vm.TotalRows);
        Assert.Equal(3ul, vm.IsFilterActive ? vm.ViewRowCount : 0ul);
    }

    [Fact]
    public void CaptureFilterKeysPresentInBothLanguages()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Strings");
        var zh = File.ReadAllText(Path.Combine(root, "Strings.zh-CN.json"));
        var en = File.ReadAllText(Path.Combine(root, "Strings.en.json"));

        Assert.Contains("Status.CaptureFilterSwitching", zh);
        Assert.Contains("Status.CaptureFilterSwitching", en);
    }

    [Fact]
    public async Task SwitchingStatusIsLocalized()
    {
        using var gate = new ManualResetEventSlim(false);
        var opener = new Opener { Gate = gate };
        var vm = Vm(opener, out _);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FilterText = "hit";
        var task = vm.ApplyFilterAsync(0);
        while (!vm.IsFiltering)
        {
            await Task.Delay(5);
        }
        Assert.Contains("Re-evaluating", vm.StatusText);
        gate.Set();
        await task;
    }
}

/// <summary>选择边界与清除过滤位置（tasks 4.3/4.6、spec 行选择）。</summary>
public class CaptureSelectionTests
{
    [Fact]
    public async Task AppendKeepsSelection()
    {
        var opener = new CaptureFilterBehaviorTestsProbe();
        var controller = new FilterController(ProbeLoc(), opener.Open) { LiveMode = true };
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);
        var view = controller.View;

        controller.UpdateLiveCounts(6, 200);

        Assert.Same(view, controller.View);   // 同一 Provider 对象，窗口不会重置选择
    }

    [Fact]
    public async Task ReplaceClearsSelection()
    {
        var opener = new CaptureFilterBehaviorTestsProbe();
        var controller = new FilterController(ProbeLoc(), opener.Open) { LiveMode = true };
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);
        var view = controller.View;
        controller.Input = "next";

        await controller.ApplyAsync(0, 100);

        Assert.NotSame(view, controller.View);   // 结果集整体替换，窗口据此重置选择
    }

    sealed class CaptureFilterBehaviorTestsProbe
    {
        public IQueryPageSource Open(string payload) => new ProbeQuery();
    }

    sealed class ProbeQuery : IQueryPageSource, IDisposable
    {
        public ulong RowCount => 3;
        public long? Resolve(long docRow) => 0;
        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;
        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
        public void Dispose() { }
    }

    static LocalizationService ProbeLoc() => new(
        new Dictionary<string, string>(), new Dictionary<string, string>(),
        new ProbeSettings(), () => "zh-CN");

    sealed class ProbeSettings : ISettingsService
    {
        public string? Lang => null;
        public void SetLanguage(string langCode) { }
    }
}
