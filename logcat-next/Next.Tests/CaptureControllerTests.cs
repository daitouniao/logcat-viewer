using System.Text;
using System.Text.Json;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>采集控制器（tasks 5.1/5.2/5.4）：状态机、串行化、原地提升与零行收尾。</summary>
public class CaptureControllerTests
{
    sealed class FakeAdb : IAdbService
    {
        public Func<string, Action<string>, CancellationToken, Task>? Stream { get; set; }

        public Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>([]);

        public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token) =>
            Stream?.Invoke(serial, onLine, token) ?? Task.CompletedTask;

        public Task ClearLogAsync(string serial, CancellationToken token) => Task.CompletedTask;
    }

    sealed class FakeSession : ICaptureSession
    {
        public ulong Rows { get; set; }

        public string? CapturePath { get; init; } = @"C:\tmp\capture.log";

        public LogcoreSource? Source => null;

        public List<string> Lines { get; } = [];

        /// <summary>下一次 PollEvents 返回的事件（用于模拟受理期/采集期引擎错误事件）。</summary>
        public List<LogcoreEvent> Events { get; } = [];

        public int FeedCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int PromoteCalls { get; private set; }
        public int CloseCalls { get; private set; }
        public TimeSpan StopDelay { get; init; } = TimeSpan.Zero;

        /// <summary>非 null 时 Stop 抛该异常（模拟落盘失败 / 引擎已失败）。</summary>
        public Exception? StopError { get; init; }

        public LogcorePageRow[] GetPage(long start, int count) => [];

        public IReadOnlyList<LogcoreEvent> PollEvents() => [.. Events];

        public void Feed(IReadOnlyList<byte[]> lines)
        {
            FeedCalls++;
            foreach (var line in lines)
            {
                Lines.Add(Encoding.UTF8.GetString(line));
            }
            Rows += (ulong)lines.Count;
        }

        public void Stop()
        {
            StopCalls++;
            if (StopDelay > TimeSpan.Zero)
            {
                Thread.Sleep(StopDelay);
            }
            if (StopError is { } error)
            {
                throw error;
            }
        }

        public void Promote() => PromoteCalls++;

        public void Close() => CloseCalls++;

        public void Dispose() { }
    }

    static LogcoreEvent ErrorEvent(int code, string? path = null, int? osError = null)
    {
        var parameters = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (path is not null)
        {
            parameters["path"] = JsonSerializer.SerializeToElement(path);
        }
        if (osError is { } os)
        {
            parameters["osError"] = JsonSerializer.SerializeToElement(os);
        }
        return new LogcoreEvent { Type = "error", Code = code, Params = parameters };
    }

    static string MissingCapturePath() =>
        Path.Combine(Path.GetTempPath(), $"next-capture-missing-{Guid.NewGuid():N}.log");

    static FakeAdb BlockingAdb()
    {
        var adb = new FakeAdb();
        adb.Stream = async (_, onLine, token) =>
        {
            onLine("line-a");
            onLine("line-b");
            await Task.Delay(Timeout.Infinite, token);
        };
        return adb;
    }

    /// <summary>不产生任何行的长跑取流（零行停止用）。</summary>
    static FakeAdb SilentAdb()
    {
        var adb = new FakeAdb();
        adb.Stream = (_, _, token) => Task.Delay(Timeout.Infinite, token);
        return adb;
    }

    [Fact]
    public async Task CaptureController_StartCreatesDeviceSource()
    {
        string? request = null;
        var session = new FakeSession();
        var controller = new CaptureController(
            BlockingAdb(), @"C:\tmp", json => { request = json; return session; });

        await controller.StartAsync("SER-9");

        Assert.NotNull(request);
        Assert.Contains("\"kind\":\"Device\"", request);
        Assert.Contains("SER-9", request);
        using (var doc = System.Text.Json.JsonDocument.Parse(request!))
        {
            Assert.Equal(
                @"C:\tmp",
                doc.RootElement.GetProperty("options").GetProperty("tempDir").GetString());
        }
        Assert.Equal(CaptureState.Capturing, controller.State);
        Assert.Same(session, controller.Session);

        await controller.StopAsync();
        controller.Dispose();
    }

    [Fact]
    public async Task CaptureController_SerializesLifecycle()
    {
        var session = new FakeSession { StopDelay = TimeSpan.FromMilliseconds(150) };
        var controller = new CaptureController(BlockingAdb(), @"C:\tmp", _ => session);
        await controller.StartAsync("SER-1");
        await controller.FlushAsync();
        Assert.Equal(["line-a", "line-b"], session.Lines);

        var first = controller.StopAsync();
        var second = controller.StopAsync();
        var outcomes = await Task.WhenAll(first, second);

        Assert.Equal(1, session.StopCalls);
        Assert.All(outcomes, outcome => Assert.Equal(CaptureStopResult.Promoted, outcome.Result));
        Assert.Equal(CaptureState.Promoted, controller.State);
        controller.Dispose();
    }

    [Fact]
    public async Task StopPromotesSameHandle()
    {
        var session = new FakeSession();
        var controller = new CaptureController(BlockingAdb(), @"C:\tmp", _ => session);
        await controller.StartAsync("SER-1");
        await controller.FlushAsync();

        var outcome = await controller.StopAsync();

        Assert.Equal(CaptureStopResult.Promoted, outcome.Result);
        Assert.Equal(1, session.PromoteCalls);
        Assert.Same(session, controller.Session);   // 同一会话原地提升，不复制不重开
        controller.Dispose();
    }

    [Fact]
    public async Task StopKeepsRowsAndNumbers()
    {
        var session = new FakeSession();
        var controller = new CaptureController(BlockingAdb(), @"C:\tmp", _ => session);
        await controller.StartAsync("SER-1");
        await controller.FlushAsync();
        session.Rows = 42;

        var outcome = await controller.StopAsync();

        Assert.Equal(42ul, outcome.Rows);
        Assert.Equal(42ul, controller.Rows);
        controller.Dispose();
    }

    [Fact]
    public async Task ZeroRowStopReturnsToIdle()
    {
        var session = new FakeSession { Rows = 0 };
        var controller = new CaptureController(SilentAdb(), @"C:\tmp", _ => session);
        await controller.StartAsync("SER-1");

        var outcome = await controller.StopAsync();

        Assert.Equal(CaptureStopResult.Empty, outcome.Result);
        Assert.Equal(1, session.CloseCalls);
        Assert.Equal(0, session.PromoteCalls);
        Assert.Equal(CaptureState.Idle, controller.State);
        Assert.Null(controller.Session);
        controller.Dispose();
    }

    /// <summary>
    /// 受理期引擎错误（典型：临时目录不可写 → IO_ERROR/osError=5）：启动即失败并关闭句柄，
    /// 不进入「采集中」的假状态，也不再取流推入；原因文本保留错误码与系统错误原文。
    /// </summary>
    [Fact]
    public async Task StartFailsFastWhenEngineRejectsCapture()
    {
        var session = new FakeSession { CapturePath = MissingCapturePath() };
        session.Events.Add(ErrorEvent(LogcoreErrorCodes.IoError, path: @"C:\tmp", osError: 5));
        var controller = new CaptureController(BlockingAdb(), @"C:\tmp", _ => session);

        var error = await Assert.ThrowsAsync<CaptureEngineFailureException>(
            () => controller.StartAsync("SER-1"));

        Assert.Contains("IO_ERROR", error.Detail);
        Assert.Contains("osError=5", error.Detail);
        Assert.Equal(CaptureState.Idle, controller.State);
        Assert.Null(controller.Session);
        Assert.Equal(1, session.CloseCalls);
        Assert.Equal(0, session.FeedCalls);
        controller.Dispose();
    }

    /// <summary>
    /// 失败但没有采集文件（受理失败 / 文件被删）：收尾返回 Aborted 并关闭句柄回到空闲，
    /// 宿主不得再去复制不存在的文件；行数归零，不保留伪视图。
    /// </summary>
    [Fact]
    public async Task StopWithoutCaptureFileAbortsInsteadOfRecovering()
    {
        var missing = MissingCapturePath();
        var session = new FakeSession
        {
            CapturePath = missing,
            Rows = 3,
            StopError = new LogcoreException(LogcoreErrorCodes.Failed, new Dictionary<string, JsonElement>()),
        };
        var controller = new CaptureController(BlockingAdb(), @"C:\tmp", _ => session);
        await controller.StartAsync("SER-1");
        await controller.FlushAsync();

        var outcome = await controller.StopAsync();

        Assert.Equal(CaptureStopResult.Aborted, outcome.Result);
        Assert.Equal(CaptureState.Idle, controller.State);
        Assert.Null(controller.Session);
        Assert.Equal(1, session.CloseCalls);
        Assert.Equal(0, session.PromoteCalls);
        Assert.IsType<LogcoreException>(outcome.Error);
        Assert.False(File.Exists(missing));
        controller.Dispose();
    }

    /// <summary>落盘失败但采集文件确实存在：交回 Failed 供宿主复制兜底，句柄保留（重试 / 另存为可用）。</summary>
    [Fact]
    public async Task StopFailureWithCaptureFileKeepsRecoverableFile()
    {
        var file = Path.Combine(Path.GetTempPath(), $"next-capture-{Guid.NewGuid():N}.log");
        await File.WriteAllTextAsync(file, "line\n");
        try
        {
            var session = new FakeSession
            {
                CapturePath = file,
                Rows = 1,
                StopError = new LogcoreException(LogcoreErrorCodes.IoError, new Dictionary<string, JsonElement>()),
            };
            var controller = new CaptureController(BlockingAdb(), @"C:\tmp", _ => session);
            await controller.StartAsync("SER-1");
            await controller.FlushAsync();

            var outcome = await controller.StopAsync();

            Assert.Equal(CaptureStopResult.Failed, outcome.Result);
            Assert.Equal(file, outcome.CapturePath);
            Assert.Equal(CaptureState.Failed, controller.State);
            Assert.True(File.Exists(file));
            Assert.Equal(0, session.CloseCalls);   // 句柄留给宿主兜底完成后释放
            controller.Dispose();
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}
