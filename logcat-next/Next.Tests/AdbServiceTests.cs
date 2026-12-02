using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>ADB 服务（tasks 3.1/3.2）：只列在线设备、server 自愈、逐行取流与取消。</summary>
public class AdbServiceTests
{
    sealed class FakeGateway : IAdbGateway
    {
        public bool Running { get; set; } = true;
        public int StartCalls { get; private set; }
        public List<AdbDevice> Devices { get; } = [];
        public List<(string Serial, string Command)> Executed { get; } = [];

        public Func<string, Action<string>, CancellationToken, Task>? Stream { get; set; }

        public bool IsServerRunning() => Running;

        public Task StartServerAsync(CancellationToken token)
        {
            StartCalls++;
            Running = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>(Devices);

        public Task StreamShellAsync(
            string serial, string command, Action<string> onOutput, CancellationToken token) =>
            Stream?.Invoke(serial, onOutput, token) ?? Task.CompletedTask;

        public Task ExecuteShellAsync(string serial, string command, CancellationToken token)
        {
            Executed.Add((serial, command));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AdbServiceListsOnlineDevices()
    {
        var gateway = new FakeGateway();
        gateway.Devices.Add(new AdbDevice("S1", "Pixel_7", true));
        gateway.Devices.Add(new AdbDevice("S2", "Offline", false));
        var service = new AdbService(gateway);

        var online = await service.ListOnlineDevicesAsync(CancellationToken.None);

        Assert.Single(online);
        Assert.Equal("S1", online[0].Serial);
        Assert.Equal("Pixel_7", online[0].Model);
        Assert.Equal(0, gateway.StartCalls);
    }

    [Fact]
    public async Task AdbServiceStartsServerWhenDown()
    {
        var gateway = new FakeGateway { Running = false };
        var service = new AdbService(gateway);

        await service.ListOnlineDevicesAsync(CancellationToken.None);

        Assert.Equal(1, gateway.StartCalls);
    }

    [Fact]
    public async Task AdbStreamYieldsLines()
    {
        var gateway = new FakeGateway();
        gateway.Stream = (serial, line, token) =>
        {
            Assert.Equal("S1", serial);
            line("line-1");
            line("line-2");
            return Task.CompletedTask;
        };
        var service = new AdbService(gateway);
        var seen = new List<string>();

        await service.StreamLogAsync("S1", seen.Add, CancellationToken.None);

        Assert.Equal(["line-1", "line-2"], seen);
    }

    [Fact]
    public async Task AdbStreamStopsOnCancel()
    {
        var gateway = new FakeGateway();
        gateway.Stream = async (_, line, token) =>
        {
            line("before");
            await Task.Delay(Timeout.Infinite, token);   // 模拟长跑 logcat
        };
        var service = new AdbService(gateway);
        using var cts = new CancellationTokenSource();

        var stream = service.StreamLogAsync("S1", _ => { }, cts.Token);
        await Task.Delay(50);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);
    }

    [Fact]
    public async Task ClearLogUsesLogcatClear()
    {
        var gateway = new FakeGateway();
        var service = new AdbService(gateway);

        await service.ClearLogAsync("S1", CancellationToken.None);

        Assert.Contains(("S1", LogcoreCaptureRequest.ClearCommand), gateway.Executed);
    }
}
