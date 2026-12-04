using System.Text.Json;

namespace Next.Interop;

/// <summary>plan 结果：路由与预估大小；采集源大小未知为 null。</summary>
public sealed record LogcorePlan(string Route, long? EstimatedSize);

/// <summary>源描述（线格式字段名与 core 一致）。新壳只消费其中展示所需字段。</summary>
public sealed class LogcoreDescriptor
{
    public string Channel { get; init; } = "";
    public string Format { get; init; } = "";
    public string Encoding { get; init; } = "";
    public ulong RowCount { get; init; }
    public ulong DocSize { get; init; }
    public string LoadMode { get; init; } = "";
    public string? DisplayPath { get; init; }
    public string SourcePath { get; init; } = "";

    public static LogcoreDescriptor Parse(JsonElement root) => new()
    {
        Channel = root.GetProperty("channel").GetString()!,
        Format = root.GetProperty("format").GetString()!,
        Encoding = root.GetProperty("encoding").GetString()!,
        RowCount = root.GetProperty("rowCount").GetUInt64(),
        DocSize = root.GetProperty("docSize").GetUInt64(),
        LoadMode = root.GetProperty("loadMode").GetString()!,
        DisplayPath = root.GetProperty("displayPath").ValueKind == JsonValueKind.Null
            ? null
            : root.GetProperty("displayPath").GetString(),
        SourcePath = root.GetProperty("sourcePath").GetString()!,
    };
}

/// <summary>进度快照：stage 五值、total 未知为 null。</summary>
public sealed record LogcoreProgress(string Stage, ulong Value, ulong? Total)
{
    public static LogcoreProgress Parse(JsonElement root) => new(
        root.GetProperty("stage").GetString()!,
        root.GetProperty("value").GetUInt64(),
        root.GetProperty("total").ValueKind == JsonValueKind.Null
            ? null
            : root.GetProperty("total").GetUInt64());
}

/// <summary>事件：stage / appended / filter_appended / warning / stopped / done / error。</summary>
public sealed class LogcoreEvent
{
    public string Type { get; init; } = "";
    public string? Kind { get; init; }
    public string? Stage { get; init; }
    public ulong? Value { get; init; }
    public ulong? Total { get; init; }
    public ulong? Rows { get; init; }
    public ulong? TotalRows { get; init; }
    /// <summary>filter_appended：本批新增命中行数。</summary>
    public ulong? MatchedRows { get; init; }
    /// <summary>filter_appended：命中总行数。</summary>
    public ulong? MatchedTotalRows { get; init; }
    /// <summary>filter_appended：文档总行数。</summary>
    public ulong? DocTotalRows { get; init; }
    public int? Code { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Params { get; init; }

    public static LogcoreEvent Parse(JsonElement root)
    {
        var type = root.GetProperty("type").GetString()!;
        return type switch
        {
            "stage" => new LogcoreEvent
            {
                Type = type,
                Stage = root.GetProperty("stage").GetString(),
                Value = root.GetProperty("value").GetUInt64(),
                Total = root.GetProperty("total").ValueKind == JsonValueKind.Null
                    ? null
                    : root.GetProperty("total").GetUInt64(),
            },
            "appended" => new LogcoreEvent
            {
                Type = type,
                Rows = root.GetProperty("rows").GetUInt64(),
                TotalRows = root.GetProperty("totalRows").GetUInt64(),
            },
            "filter_appended" => new LogcoreEvent
            {
                Type = type,
                MatchedRows = root.GetProperty("matchedRows").GetUInt64(),
                MatchedTotalRows = root.GetProperty("matchedTotalRows").GetUInt64(),
                DocTotalRows = root.GetProperty("docTotalRows").GetUInt64(),
            },
            "warning" => new LogcoreEvent
            {
                Type = type,
                Kind = root.GetProperty("kind").GetString(),
                Params = ParseParams(root.TryGetProperty("params", out var p) ? p : default),
            },
            "error" => new LogcoreEvent
            {
                Type = type,
                Code = root.GetProperty("code").GetInt32(),
                Params = ParseParams(root.TryGetProperty("params", out var p) ? p : default),
            },
            _ => new LogcoreEvent { Type = type },
        };
    }

    static IReadOnlyDictionary<string, JsonElement> ParseParams(JsonElement p)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (p.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in p.EnumerateObject())
            {
                result[item.Name] = item.Value.Clone();
            }
        }
        return result;
    }
}

/// <summary>导出事件：progress / warning / done / cancelled / error；终态恰一条且最后。</summary>
public sealed class LogcoreExportEvent
{
    public string Type { get; init; } = "";
    public ulong? WrittenRows { get; init; }
    public ulong? TotalRows { get; init; }
    public ulong? Rows { get; init; }
    public ulong? Bytes { get; init; }
    public string? Kind { get; init; }
    public int? Code { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Params { get; init; }

    public bool IsTerminal => Type is "done" or "cancelled" or "error";

    public static LogcoreExportEvent Parse(JsonElement root)
    {
        var type = root.GetProperty("type").GetString()!;
        return type switch
        {
            "progress" => new LogcoreExportEvent
            {
                Type = type,
                WrittenRows = root.GetProperty("writtenRows").GetUInt64(),
                TotalRows = root.GetProperty("totalRows").GetUInt64(),
            },
            "warning" => new LogcoreExportEvent
            {
                Type = type,
                Kind = root.GetProperty("kind").GetString(),
                Params = ParseParams(root.TryGetProperty("params", out var p) ? p : default),
            },
            "done" => new LogcoreExportEvent
            {
                Type = type,
                Rows = root.GetProperty("rows").GetUInt64(),
                Bytes = root.GetProperty("bytes").GetUInt64(),
            },
            "cancelled" => new LogcoreExportEvent
            {
                Type = type,
                WrittenRows = root.GetProperty("writtenRows").GetUInt64(),
            },
            "error" => new LogcoreExportEvent
            {
                Type = type,
                Code = root.GetProperty("code").GetInt32(),
                Params = ParseParams(root.TryGetProperty("params", out var p) ? p : default),
            },
            _ => new LogcoreExportEvent { Type = type },
        };
    }

    static IReadOnlyDictionary<string, JsonElement> ParseParams(JsonElement p)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (p.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in p.EnumerateObject())
            {
                result[item.Name] = item.Value.Clone();
            }
        }
        return result;
    }
}

/// <summary>
/// 一页解码结果：行模型与页头记录的首行结果集序号 <see cref="FirstOrd"/>。
/// 空页的序号按 core 约定为 0（页头第 4 字段）。
/// </summary>
public readonly record struct LogcorePage(LogcorePageRow[] Rows, uint FirstOrd)
{
    public static readonly LogcorePage Empty = new([], 0);
}

/// <summary>页行（布局 v1）：原文与按字节区间切片后的时间 / 消息。</summary>
public sealed class LogcorePageRow
{
    public uint Ord { get; init; }
    public byte Level { get; init; }
    public int Pid { get; init; }
    public int Tid { get; init; }
    public string? Tag { get; init; }
    public byte[] Raw { get; init; } = Array.Empty<byte>();
    public string Time { get; init; } = "";
    public string Message { get; init; } = "";
    public bool IsMarked { get; init; }

    /// <summary>崩溃类别（core 取值 0=Java、1=原生、2=ANR、3=Tombstone）；非崩溃为 null。</summary>
    public byte? CrashKind { get; init; }

    /// <summary>崩溃异常类型；非崩溃或 core 未提供时为 null。</summary>
    public string? ExceptionType { get; init; }

    /// <summary>崩溃包名；非崩溃或 core 未提供时为 null。</summary>
    public string? Package { get; init; }
}
