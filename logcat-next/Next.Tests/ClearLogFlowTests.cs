using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>采集态清空日志（next-clear-logcat tasks 2.x/3.x/4.x）。</summary>
public class ClearLogFlowTests
{
    static readonly Dictionary<string, string> Keys = new()
    {
        ["Status.Ready"] = "Ready",
        ["Status.CaptureStarting"] = "Starting {0}",
        ["Status.CaptureRunning"] = "Capturing · {0} · {1:N0} rows",
        ["Status.CaptureFailed"] = "Capture failed: {0}",
        ["Status.CaptureStopFailed"] = "Stop failed",
        ["Status.CaptureEmpty"] = "No rows",
        ["Status.ClearLogSucceeded"] = "Device log cleared",
        ["Status.ClearLogFailed"] = "Clear failed: {0}",
        ["Status.ClearLogCaptureRestarted"] = "Cleared and restarted capture",
        ["Status.ClearLogPartial"] = "Capture restarted, clear failed: {0}",
        ["Status.ClearLogRestartFailed"] = "Restart failed: {0}",
        ["Status.ClearLogStopFailed"] = "Clear not completed: {0}",
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.Empty"] = "Empty",
        ["Status.Filtering"] = "Filtering…",
        ["Status.CaptureFilterSwitching"] = "Re-evaluating filter…",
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

    static LocalizationService Loc() => new(Keys, Keys, new Settings(), () => "zh-CN");

    sealed class Adb : IAdbService
    {
        public int ClearCalls { get; private set; }
        public bool FailClear { get; set; }
        public Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>([new AdbDevice("S", "Pixel", true)]);
        public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token) =>
            Task.Delay(Timeout.Infinite, token);
        public Task ClearLogAsync(string serial, CancellationToken token)
        {
            ClearCalls++;
            if (FailClear) throw new InvalidOperationException("adb failed");
            return Task.CompletedTask;
        }
    }

    sealed class Session : ICaptureSession
    {
        public ulong Rows { get; private set; } = 5;
        public string? CapturePath => "capture.log";
        public LogcoreSource? Source => null;
        public int CloseCalls { get; private set; }
        public bool FailClose { get; set; }
        public LogcorePageRow[] GetPage(long start, int count) => [];
        public void Feed(IReadOnlyList<byte[]> lines) => Rows += (ulong)lines.Count;
        public void Stop() { }
        public void Promote() { }
        public void Close()
        {
            CloseCalls++;
            if (FailClose) throw new InvalidOperationException("close failed");
        }
        public void Dispose() { }
    }

    static MainViewModel Vm(Adb adb, Func<Task>? restart = null)
    {
        var vm = new MainViewModel(Loc(), _ => new StubQuery(), adb: adb);
        vm.SelectedDevice = new AdbDevice("S", "Pixel", true);
        vm.RestartCaptureForTest = restart ?? (() =>
        {
            vm.SetCaptureStateForTest(CaptureState.Capturing);
            return Task.CompletedTask;
        });
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        return vm;
    }

    public sealed class StubQuery : IQueryPageSource
    {
        public ulong RowCount => 0;
        public long? Resolve(long docRow) => null;
        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;
        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

    [Fact]
    public async Task CancelConfirmHasNoEffect()
    {
        var adb = new Adb();
        var first = new Session();
        var vm = Vm(adb);
        vm.ConfirmCaptureClear = () => Task.FromResult(false);

        await vm.ClearLogAsync();

        Assert.Equal(0, adb.ClearCalls);
        Assert.Equal(CaptureState.Capturing, vm.CaptureState);
    }

    [Fact]
    public async Task ConfirmStartsOrchestration()
    {
        var adb = new Adb();
        var first = new Session();
        var second = new Session();
        var vm = Vm(adb);
        vm.ConfirmCaptureClear = () => Task.FromResult(true);

        await vm.ClearLogAsync();

        Assert.Equal(1, adb.ClearCalls);
        Assert.Equal(CaptureState.Capturing, vm.CaptureState);
        Assert.Contains("Cleared and restarted", vm.StatusText);
    }

    [Fact]
    public async Task ClearBufferFailureKeepsCapture()
    {
        var adb = new Adb { FailClear = true };
        var vm = Vm(adb);
        vm.ConfirmCaptureClear = () => Task.FromResult(true);

        await vm.ClearLogAsync();

        Assert.Equal(CaptureState.Capturing, vm.CaptureState);
        Assert.Contains("clear failed", vm.StatusText);
    }

    [Fact]
    public async Task RestartFailureReturnsToIdle()
    {
        var adb = new Adb();
        var vm = Vm(adb, () => throw new InvalidOperationException("restart failed"));
        vm.ConfirmCaptureClear = () => Task.FromResult(true);

        await vm.ClearLogAsync();

        Assert.Equal(CaptureState.Idle, vm.CaptureState);
        Assert.Contains("Restart failed", vm.StatusText);
    }

    [Fact]
    public void GateAllowsCapturingButNotStopping()
    {
        var vm = Vm(new Adb());
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.True(vm.CanClearLog);
        vm.SetCaptureStateForTest(CaptureState.Stopping);
        Assert.False(vm.CanClearLog);
    }

    [Fact]
    public async Task NoDialogWithoutCapture()
    {
        var adb = new Adb();
        var vm = Vm(adb);
        vm.SetCaptureStateForTest(CaptureState.Idle);
        vm.ConfirmCaptureClear = () => throw new InvalidOperationException("不应弹确认");

        await vm.ClearLogAsync();

        Assert.Equal(1, adb.ClearCalls);
        Assert.Contains("Device log cleared", vm.StatusText);
    }

    [Fact]
    public void ConfirmKeysPresentInBothLanguages()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Strings");
        var zh = File.ReadAllText(Path.Combine(root, "Strings.zh-CN.json"));
        var en = File.ReadAllText(Path.Combine(root, "Strings.en.json"));
        foreach (var key in new[] { "Capture.ClearConfirmText", "Status.ClearLogCaptureRestarted" })
        {
            Assert.Contains(key, zh);
            Assert.Contains(key, en);
        }
    }
}

/// <summary>丢弃路径与停流失败分支（tasks 1.1/2.1）。</summary>
public class ClearDiscardTests
{
    sealed class Adb : IAdbService
    {
        public int ClearCalls { get; private set; }
        public Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>([]);
        public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token) =>
            Task.Delay(Timeout.Infinite, token);
        public Task ClearLogAsync(string serial, CancellationToken token) { ClearCalls++; return Task.CompletedTask; }
    }

    sealed class Session : ICaptureSession
    {
        public ulong Rows { get; private set; } = 5;
        public string? CapturePath => "capture.log";
        public LogcoreSource? Source => null;
        public int CloseCalls { get; private set; }
        public int StopCalls { get; private set; }
        public bool FailClose { get; set; }
        public LogcorePageRow[] GetPage(long start, int count) => [];
        public void Feed(IReadOnlyList<byte[]> lines) => Rows += (ulong)lines.Count;
        public void Stop() => StopCalls++;
        public void Promote() { }
        public void Close() { CloseCalls++; if (FailClose) throw new InvalidOperationException("close failed"); }
        public void Dispose() { }
    }

    static readonly Dictionary<string, string> Keys = new()
    {
        ["Status.Ready"] = "Ready",
        ["Status.CaptureStarting"] = "Starting {0}",
        ["Status.CaptureRunning"] = "Capturing · {0} · {1:N0} rows",
        ["Status.CapturePromoted"] = "Stopped · {0} · {1:N0} rows",
        ["Status.CaptureFailed"] = "Failed: {0}",
        ["Status.CaptureStopFailed"] = "Stop failed",
        ["Status.CaptureEmpty"] = "No rows",
        ["Status.ClearLogSucceeded"] = "Cleared",
        ["Status.ClearLogFailed"] = "Clear failed: {0}",
        ["Status.ClearLogCaptureRestarted"] = "Cleared and restarted capture",
        ["Status.ClearLogPartial"] = "Partial: {0}",
        ["Status.ClearLogRestartFailed"] = "Restart failed: {0}",
        ["Status.ClearLogStopFailed"] = "Clear not completed: {0}",
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.Empty"] = "Empty",
        ["Status.Filtering"] = "Filtering…",
        ["Status.CaptureFilterSwitching"] = "Re-evaluating…",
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

    static LocalizationService Loc() => new(Keys, Keys, new Settings(), () => "zh-CN");

    [Fact]
    public async Task DiscardClosesSourceWithoutPromote()
    {
        var session = new Session();
        var controller = new CaptureController(new Adb(), "tmp", _ => session);
        await controller.StartAsync("S");

        await controller.DiscardAsync();

        Assert.Equal(1, session.CloseCalls);
        Assert.Equal(0, session.StopCalls);
        Assert.Equal(CaptureState.Idle, controller.State);
        Assert.Null(controller.CapturePath);
    }

    [Fact]
    public async Task StopPhaseFailureKeepsContentAndSkipsDeviceClear()
    {
        var session = new Session { FailClose = true };
        var controller = new CaptureController(new Adb(), "tmp", _ => session);
        await controller.StartAsync("S");
        var adb = new Adb();
        var vm = new MainViewModel(Loc(), _ => new ClearLogFlowTests.StubQuery(), adb: adb);
        vm.SelectedDevice = new AdbDevice("S", "Pixel", true);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.SetCaptureControllerForTest(controller);
        vm.ConfirmCaptureClear = () => Task.FromResult(true);
        vm.StopFallbackForTest = () => Task.CompletedTask;

        await vm.ClearLogAsync();

        Assert.Equal(0, adb.ClearCalls);
        Assert.Contains("Clear not completed", vm.StatusText);
    }
}
