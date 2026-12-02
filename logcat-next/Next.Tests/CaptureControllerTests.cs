using System.Text;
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

        public int FeedCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int PromoteCalls { get; private set; }
        public int CloseCalls { get; private set; }
        public TimeSpan StopDelay { get; init; } = TimeSpan.Zero;

        public LogcorePageRow[] GetPage(long start, int count) => [];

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
        }

        public void Promote() => PromoteCalls++;

        public void Close() => CloseCalls++;

        public void Dispose() { }
    }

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
}
