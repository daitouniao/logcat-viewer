using System.Text.Json;

namespace Next.Interop;

/// <summary>D15 错误码数值表（与 core 共用，不得漂移）。</summary>
public static class LogcoreErrorCodes
{
    public const int Ok = 0;
    public const int Busy = 1;
    public const int Stopped = 2;
    public const int Failed = 3;
    public const int Closed = 4;
    public const int InvalidState = 5;
    public const int InvalidArg = 6;
    public const int Internal = 7;
    public const int ProxyLaunchTimeout = 10;
    public const int ProxyDisconnect = 11;
    public const int DirectOpenFailed = 12;
    public const int NotFound = 13;
    public const int UnsupportedFormat = 14;
    public const int IoError = 15;
    public const int ProxyLaunchFailed = 16;
    public const int RegexInvalid = 17;
    public const int SubstrInvalid = 18;
    public const int Panic = 19;
    public const int HandleInvalid = 20;

    /// <summary>DLT 首条记录解析失败且无法重同步；params 携带失败记录偏移（offset）。</summary>
    public const int DltDecodeFailed = 21;

    /// <summary>多 entry 容器未携带 entry 选择（压缩打开）。</summary>
    public const int EntryNotSelected = 22;

    /// <summary>entry 选择在容器中不存在（压缩打开）。</summary>
    public const int EntryNotFound = 23;

    /// <summary>entry 加密或压缩方法不支持（压缩打开）。</summary>
    public const int EntryUnsupported = 24;

    /// <summary>未连接代理：无自动拉起配置且管道无监听；params 携带 pipeName。</summary>
    public const int ProxyNotConnected = 25;

    /// <summary>协议不符：监听方握手不是预期代理；params 携带 pipeName 与 reason。</summary>
    public const int ProxyProtocolMismatch = 26;

    /// <summary>分卷压缩不受支持（目录扫描拒收）；params 携带 path 与 family（"7z" / "zip"）。</summary>
    public const int SplitArchive = 27;

    /// <summary>单页行数上限（与 core 的 MAX_PAGE_ROWS 一致）。</summary>
    public const int MaxPageRows = 4096;

    public static string Name(int code) => code switch
    {
        Ok => "OK",
        Busy => "BUSY",
        Stopped => "STOPPED",
        Failed => "FAILED",
        Closed => "CLOSED",
        InvalidState => "INVALID_STATE",
        InvalidArg => "INVALID_ARG",
        Internal => "INTERNAL",
        ProxyLaunchTimeout => "PROXY_LAUNCH_TIMEOUT",
        ProxyDisconnect => "PROXY_DISCONNECT",
        DirectOpenFailed => "DIRECT_OPEN_FAILED",
        NotFound => "NOT_FOUND",
        UnsupportedFormat => "UNSUPPORTED_FORMAT",
        IoError => "IO_ERROR",
        ProxyLaunchFailed => "PROXY_LAUNCH_FAILED",
        RegexInvalid => "REGEX_INVALID",
        SubstrInvalid => "SUBSTR_INVALID",
        Panic => "PANIC",
        HandleInvalid => "HANDLE_INVALID",
        DltDecodeFailed => "DLT_DECODE_FAILED",
        EntryNotSelected => "ENTRY_NOT_SELECTED",
        EntryNotFound => "ENTRY_NOT_FOUND",
        EntryUnsupported => "ENTRY_UNSUPPORTED",
        ProxyNotConnected => "PROXY_NOT_CONNECTED",
        ProxyProtocolMismatch => "PROXY_PROTOCOL_MISMATCH",
        SplitArchive => "SPLIT_ARCHIVE",
        _ => $"UNKNOWN_{code}",
    };
}

/// <summary>同步失败：码 + 结构化 params；本地化按 <see cref="LogcoreErrorCodes.Name"/> 映射（design D4）。</summary>
public sealed class LogcoreException : Exception
{
    public int Code { get; }
    public string CodeName => LogcoreErrorCodes.Name(Code);
    public string? Field { get; }
    public IReadOnlyDictionary<string, JsonElement> Params { get; }

    public LogcoreException(int code, IReadOnlyDictionary<string, JsonElement> parameters)
        : base(BuildMessage(code, parameters))
    {
        Code = code;
        Params = parameters;
        if (parameters.TryGetValue("field", out var field) && field.ValueKind == JsonValueKind.String)
        {
            Field = field.GetString();
        }
    }

    static string BuildMessage(int code, IReadOnlyDictionary<string, JsonElement> parameters)
    {
        var text = $"logcore {LogcoreErrorCodes.Name(code)}（{code}）";
        if (parameters.TryGetValue("field", out var field) && field.ValueKind == JsonValueKind.String)
        {
            text += $"；field={field.GetString()}";
        }
        if (parameters.TryGetValue("reason", out var reason) && reason.ValueKind == JsonValueKind.String)
        {
            text += $"；reason={reason.GetString()}";
        }
        return text;
    }

    internal static LogcoreException FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var code = root.TryGetProperty("code", out var c) ? c.GetInt32() : LogcoreErrorCodes.Internal;
        var parameters = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in p.EnumerateObject())
            {
                parameters[item.Name] = item.Value.Clone();
            }
        }
        return new LogcoreException(code, parameters);
    }
}
