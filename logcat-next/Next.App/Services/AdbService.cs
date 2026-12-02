using System.Diagnostics;
using System.Text;
using AdvancedSharpAdbClient;
using AdvancedSharpAdbClient.Models;
using AdvancedSharpAdbClient.Receivers;
using Next.Interop;

namespace Next.App.Services;

/// <summary>一台设备：序列号、型号（为空时回退序列号）与在线状态。</summary>
public sealed record AdbDevice(string Serial, string Model, bool IsOnline)
{
    /// <summary>下拉展示文本：「型号 · 序列号」。</summary>
    public string Display => string.IsNullOrWhiteSpace(Model) ? Serial : $"{Model} · {Serial}";
}

/// <summary>
/// ADB 低层通道（design D7/D17）：生产实现走 AdvancedSharpAdbClient；
/// 测试以假实现替换，不派生 adb 进程、不连接 5037。
/// </summary>
public interface IAdbGateway
{
    bool IsServerRunning();

    Task StartServerAsync(CancellationToken token);

    Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken token);

    /// <summary>执行 shell 命令，按行回调（命令可长跑，直到取消）。</summary>
    Task StreamShellAsync(string serial, string command, Action<string> onOutput, CancellationToken token);

    Task ExecuteShellAsync(string serial, string command, CancellationToken token);
}

/// <summary>宿主用到的 ADB 能力：在线设备枚举（含 server 自愈）、逐行取流、清空缓冲区。</summary>
public interface IAdbService
{
    Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token);

    Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token);

    Task ClearLogAsync(string serial, CancellationToken token);
}

/// <summary>
/// 精简 ADB 服务（design D7）：只做三件事——确保 server 可用、只返回在线设备、
/// 按 <c>logcat -v threadtime</c> 逐行取流。设备/系统原始原因保持原文，不在这里翻译。
/// </summary>
public sealed class AdbService(IAdbGateway gateway) : IAdbService
{
    public async Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token)
    {
        if (!gateway.IsServerRunning())
        {
            await gateway.StartServerAsync(token);
        }
        var devices = await gateway.GetDevicesAsync(token);
        return devices.Where(d => d.IsOnline).ToArray();
    }

    public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token) =>
        gateway.StreamShellAsync(serial, LogcoreCaptureRequest.LogcatCommand, onLine, token);

    public Task ClearLogAsync(string serial, CancellationToken token) =>
        gateway.ExecuteShellAsync(serial, LogcoreCaptureRequest.ClearCommand, token);
}

/// <summary>生产通道：AdvancedSharpAdbClient；adb 路径按 PATH 解析（与旧壳一致）。</summary>
public sealed class AdvancedAdbGateway : IAdbGateway
{
    readonly AdbClient _client = new();

    public bool IsServerRunning() => AdbServer.Instance.GetStatus().IsRunning;

    /// <summary>用 adb 子进程拉起 server（可判断退出码，异常自带 PATH 指引）。</summary>
    public async Task StartServerAsync(CancellationToken token)
    {
        var info = new ProcessStartInfo("adb", "start-server")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("无法启动 adb（请确认 adb 在 PATH 中）");
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0)
        {
            var error = await process.StandardError.ReadToEndAsync(token);
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error) ? $"adb start-server 退出码 {process.ExitCode}" : error.Trim());
        }
    }

    public Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken token) => Task.Run<IReadOnlyList<AdbDevice>>(
        () =>
        {
            token.ThrowIfCancellationRequested();
            return _client.GetDevices()
                .Select(d => new AdbDevice(
                    d.Serial ?? "",
                    string.IsNullOrEmpty(d.Model) ? d.Serial ?? "" : d.Model.Replace('_', ' '),
                    d.State == DeviceState.Online))
                .ToArray();
        },
        token);

    public async Task StreamShellAsync(string serial, string command, Action<string> onOutput, CancellationToken token)
    {
        var device = FindDevice(serial);
        // 注意：必须用行枚举接口；ExecuteRemoteCommandAsync 的 IShellOutputReceiver 一次性回吐
        // 整段输出且丢失换行，长跑 logcat 下表现为「采集不到数据」。
        await foreach (var line in _client
            .ExecuteRemoteEnumerableAsync(command, device, Encoding.UTF8, token)
            .ConfigureAwait(false))
        {
            if (token.IsCancellationRequested)
            {
                break;
            }
            onOutput(line);
        }
    }

    public async Task ExecuteShellAsync(string serial, string command, CancellationToken token)
    {
        var device = FindDevice(serial);
        await _client.ExecuteRemoteCommandAsync(
            command, device, new DiscardingReceiver(), Encoding.UTF8, token);
    }

    DeviceData FindDevice(string serial) =>
        _client.GetDevices().FirstOrDefault(d => d.Serial == serial)
        ?? throw new InvalidOperationException($"设备未连接：{serial}");

    sealed class DiscardingReceiver : IShellOutputReceiver
    {
        public bool AddOutput(string line) => true;

        public Task<bool> AddOutputAsync(string line, CancellationToken token) =>
            Task.FromResult(true);

        public void Flush() { }

        public Task FlushAsync(CancellationToken token) => Task.CompletedTask;
    }
}
