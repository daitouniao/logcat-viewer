using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Next.Interop;

/// <summary>
/// 启动维护结果（core maintain 返回的线格式）：状态 + 七项统计。
/// <see cref="Status"/> 为 <c>Ok</c> 或 <c>Partial</c>（部分目录不可写）。
/// </summary>
public sealed record MaintainResult(
    string Status,
    ulong RemovedCorrupt,
    ulong RemovedTempWrites,
    ulong RemovedOrphans,
    ulong SkippedInUse,
    ulong Evicted,
    ulong Kept,
    ulong FreedBytes)
{
    public bool IsPartial => Status == "Partial";

    public static MaintainResult Parse(JsonElement root) => new(
        root.GetProperty("status").GetString()!,
        root.GetProperty("removedCorrupt").GetUInt64(),
        root.GetProperty("removedTempWrites").GetUInt64(),
        root.GetProperty("removedOrphans").GetUInt64(),
        root.GetProperty("skippedInUse").GetUInt64(),
        root.GetProperty("evicted").GetUInt64(),
        root.GetProperty("kept").GetUInt64(),
        root.GetProperty("freedBytes").GetUInt64());
}

/// <summary>
/// 启动维护与进程收尾的互操作门面（design D2）：请求组装与结果解析为纯函数，
/// 调用入口失败统一走 <see cref="LogcoreSource.ThrowIfError"/>（含错误码与 params）。
/// </summary>
public static class LogcoreMaintenance
{
    /// <summary>
    /// 组装维护请求：缓存目录与临时产物目录按调用方传入的本次运行解析结果写入；
    /// 容量上限缺省不写，沿用 core 默认值。
    /// </summary>
    public static string BuildRequest(string cacheDir, string tempDir)
    {
        ArgumentException.ThrowIfNullOrEmpty(cacheDir);
        ArgumentException.ThrowIfNullOrEmpty(tempDir);
        var root = new JsonObject
        {
            ["cacheDir"] = cacheDir,
            ["tempDir"] = tempDir,
        };
        return root.ToJsonString();
    }

    /// <summary>执行启动维护并返回强类型统计；core 报错时抛 <see cref="LogcoreException"/>。</summary>
    public static MaintainResult Maintain(string requestJson)
    {
        ArgumentNullException.ThrowIfNull(requestJson);
        var native = LogcoreLibrary.Load();
        var text = Marshal.StringToCoTaskMemUTF8(requestJson);
        try
        {
            var code = native.StartupMaintain(text, out var ptr);
            var json = LogcoreJson.Take(native, ptr);
            LogcoreSource.ThrowIfError(native, code);
            using var doc = JsonDocument.Parse(json);
            return MaintainResult.Parse(doc.RootElement);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>结束本进程拉起的全部代理（幂等，不关闭源）；失败抛 <see cref="LogcoreException"/>。</summary>
    public static void Shutdown()
    {
        var native = LogcoreLibrary.Load();
        LogcoreSource.ThrowIfError(native, native.Shutdown());
    }
}
