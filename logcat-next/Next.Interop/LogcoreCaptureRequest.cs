using System.Text.Json.Nodes;

namespace Next.Interop;

/// <summary>
/// 采集请求组装（design D8）：设备源 + 序列号 + 临时目录；命令固定
/// <c>logcat -v threadtime</c>，不清空设备缓冲区。
/// </summary>
public static class LogcoreCaptureRequest
{
    /// <summary>单批推入上限（与 core 的 MAX_FEED_LINES 一致）。</summary>
    public const int MaxFeedLines = 65536;

    /// <summary>固定采集命令（design D8）。</summary>
    public const string LogcatCommand = "logcat -v threadtime";

    /// <summary>清空设备日志缓冲区命令。</summary>
    public const string ClearCommand = "logcat -c";

    /// <summary>组装 Device 源 plan 请求；序列号与临时目录必填。</summary>
    public static string Build(string serial, string tempDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDir);
        var root = new JsonObject
        {
            ["kind"] = "Device",
            ["mode"] = "Auto",
            ["device"] = new JsonObject { ["serial"] = serial },
            ["options"] = new JsonObject { ["tempDir"] = tempDir },
        };
        return root.ToJsonString();
    }
}
