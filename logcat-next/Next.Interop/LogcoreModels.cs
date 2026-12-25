using System.Text.Json;

namespace Next.Interop;

/// <summary>plan 结果：路由与预估大小；采集源大小未知为 null。</summary>
public sealed record LogcorePlan(string Route, long? EstimatedSize, LogcoreCompressedPlan? Compressed = null);

/// <summary>
/// 压缩源 plan 信息（压缩 change D3/D4）：kind 为 Gzip 时无 entry 语义；
/// listing = Directory 时 entries 即完整清单（zip/7z），Stream 时清单随扫描任务上报（tar.gz）。
/// </summary>
public sealed record LogcoreCompressedPlan(string Kind, string Listing, IReadOnlyList<LogcoreEntryInfo> Entries);

/// <summary>容器 entry 清单项（目录列举型容器 plan 即返回）。</summary>
public sealed record LogcoreEntryInfo(string Name, ulong Size, bool Encrypted, bool Supported);

/// <summary>源格式声明的数据列（引擎契约：id 跨版本稳定，宿主按 id 取值）。</summary>
public sealed record LogcoreColumnDef(string Id, string LabelKey, uint Width, bool DefaultVisible = true);

/// <summary>解码警告计数（引擎契约：`{ code, count }`，非解码型源恒空）。</summary>
public sealed record LogcoreWarning(string Code, ulong Count);

/// <summary>未成记录的物理行区间（0 基闭区间，含两端；升序且互不相邻）。</summary>
public readonly record struct LogcoreLineRange(uint Start, uint End);

/// <summary>
/// 对外行号口径（descriptor.lineNumbering）：`physical` = 0 基物理行号（空行与横幅行占号，
/// 与源文件行序恒差 1）；`document` = 0 基文档行号（无物理行源回退）。旧引擎缺该键时按
/// `document` 处理，数值与改动前一致。
/// </summary>
public sealed class LogcoreLineNumbering
{
    public const string PhysicalMode = "physical";
    public const string DocumentMode = "document";

    /// <summary>回退文档行号（换算恒等）。</summary>
    public static readonly LogcoreLineNumbering Document = new(DocumentMode, []);

    public LogcoreLineNumbering(string mode, IReadOnlyList<LogcoreLineRange> skippedRanges)
    {
        Mode = mode;
        SkippedRanges = skippedRanges;
    }

    public string Mode { get; }

    /// <summary>未成记录的物理行区间：文本源由引擎下发，其余源为空。</summary>
    public IReadOnlyList<LogcoreLineRange> SkippedRanges { get; }

    public bool IsPhysical => Mode == PhysicalMode;

    /// <summary>文档行号 → 对外行号：逐个跳过区间顺推（区间升序，单遍）。</summary>
    public uint ToDisplay(uint docRow)
    {
        if (!IsPhysical)
        {
            return docRow;
        }
        var line = docRow;
        foreach (var range in SkippedRanges)
        {
            if (line < range.Start)
            {
                break;
            }
            line += range.End - range.Start + 1;
        }
        return line;
    }

    /// <summary>
    /// 对外行号 → 文档行号：扣除严格小于该行的跳过物理行。落在空行上的行号按其后首条
    /// 记录收敛（窗口锚点允许落空行，由调用方按区间取记录）。
    /// </summary>
    public uint ToDocument(uint displayLine)
    {
        if (!IsPhysical)
        {
            return displayLine;
        }
        uint removed = 0;
        foreach (var range in SkippedRanges)
        {
            if (range.Start >= displayLine)
            {
                break;
            }
            var end = Math.Min(range.End, displayLine - 1);
            removed += end - range.Start + 1;
        }
        return displayLine - removed;
    }
}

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

    /// <summary>源格式列集（按声明顺序）；旧引擎缺该字段时为空列表。</summary>
    public IReadOnlyList<LogcoreColumnDef> Columns { get; init; } = [];

    /// <summary>解码警告计数；无警告或旧引擎缺该字段时为空列表。</summary>
    public IReadOnlyList<LogcoreWarning> Warnings { get; init; } = [];

    /// <summary>对外行号口径；缺该键或形状不符时回退文档行号（旧引擎兼容）。</summary>
    public LogcoreLineNumbering LineNumbering { get; init; } = LogcoreLineNumbering.Document;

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
        Columns = ParseColumns(root.TryGetProperty("columns", out var c) ? c : default),
        Warnings = ParseWarnings(root.TryGetProperty("warnings", out var w) ? w : default),
        LineNumbering = ParseLineNumbering(root.TryGetProperty("lineNumbering", out var n) ? n : default),
    };

    /// <summary>
    /// 行号口径按原始 JSON 读：只在 `mode` 为 physical 时启用物理换算；区间条目形状不符
    /// （非二元数组、负数、末项小于首项）整组作废并回退文档行号，不拖垮装载。
    /// </summary>
    static LogcoreLineNumbering ParseLineNumbering(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("mode", out var mode)
            || mode.ValueKind != JsonValueKind.String
            || mode.GetString() != LogcoreLineNumbering.PhysicalMode)
        {
            return LogcoreLineNumbering.Document;
        }
        var ranges = new List<LogcoreLineRange>();
        if (element.TryGetProperty("skippedRanges", out var skipped))
        {
            if (skipped.ValueKind != JsonValueKind.Array)
            {
                return LogcoreLineNumbering.Document;
            }
            foreach (var item in skipped.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array
                    || item.GetArrayLength() != 2
                    || !item[0].TryGetUInt32(out var start)
                    || !item[1].TryGetUInt32(out var end)
                    || end < start)
                {
                    return LogcoreLineNumbering.Document;
                }
                ranges.Add(new LogcoreLineRange(start, end));
            }
        }
        return new LogcoreLineNumbering(LogcoreLineNumbering.PhysicalMode, ranges);
    }

    /// <summary>列集按原始 JSON 读：缺字段、形状不符或含非对象元素时整组为空（不拖垮装载）。</summary>
    static IReadOnlyList<LogcoreColumnDef> ParseColumns(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var columns = new List<LogcoreColumnDef>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("id", out var id)
                || id.ValueKind != JsonValueKind.String)
            {
                return [];
            }
            columns.Add(new LogcoreColumnDef(
                id.GetString()!,
                item.TryGetProperty("labelKey", out var label) && label.ValueKind == JsonValueKind.String
                    ? label.GetString()!
                    : "",
                item.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.Number
                    ? width.GetUInt32()
                    : 0u,
                // 旧引擎缺该字段：按缺省可见处理，避免把列全藏起来
                !item.TryGetProperty("defaultVisible", out var visible)
                || visible.ValueKind != JsonValueKind.False));
        }
        return columns;
    }

    /// <summary>警告计数按原始 JSON 读：缺字段或形状不符时整组为空；负数计数视为非法丢弃该条。</summary>
    static IReadOnlyList<LogcoreWarning> ParseWarnings(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var warnings = new List<LogcoreWarning>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("code", out var code)
                || code.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("count", out var count)
                || count.ValueKind != JsonValueKind.Number
                || !count.TryGetUInt64(out var value))
            {
                return [];
            }
            warnings.Add(new LogcoreWarning(code.GetString()!, value));
        }
        return warnings;
    }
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
/// 目录扫描事件（dir-timeline）：file / range / itemError / done / cancelled / error；
/// 终态恰一条且最后。file 为清单项（分类完成即报），range 随后按文件 / entry / 聚合补齐。
/// </summary>
public sealed class LogcoreDirEvent
{
    public string Type { get; init; } = "";

    /// <summary>相对扫描根的展示路径（`/` 分隔）；error 终态为空。</summary>
    public string Path { get; init; } = "";

    /// <summary>file：文件字节数。</summary>
    public ulong? Size { get; init; }

    /// <summary>file：分类 text / dlt / gzip / tarGz / zip / sevenZ / unsupported。</summary>
    public string? Category { get; init; }

    /// <summary>file：容器列举形态 directory / stream；非容器为 null。</summary>
    public string? Listing { get; init; }

    /// <summary>file：容器清单项（listing 为 directory 时随文件项一并上报）。</summary>
    public IReadOnlyList<LogcoreEntryInfo> Entries { get; init; } = [];

    /// <summary>range / itemError：容器 entry 名；散装文件与目录级错误为 null。</summary>
    public string? Entry { get; init; }

    /// <summary>range：首条时间；时间不可用时为 null。</summary>
    public string? First { get; init; }

    /// <summary>range：末条时间；时间不可用时为 null。</summary>
    public string? Last { get; init; }

    /// <summary>range：容器全 entry 的并集范围（散装文件与单 entry 为 false）。</summary>
    public bool Aggregate { get; init; }

    public int? Code { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Params { get; init; }

    public bool IsTerminal => Type is "done" or "cancelled" or "error";

    /// <summary>时间范围是否可用（range 且首末均在）。</summary>
    public bool HasRange => First is not null && Last is not null;

    public static LogcoreDirEvent Parse(JsonElement root)
    {
        var type = root.GetProperty("type").GetString()!;
        return type switch
        {
            "file" => new LogcoreDirEvent
            {
                Type = type,
                Path = root.GetProperty("path").GetString()!,
                Size = root.GetProperty("size").GetUInt64(),
                Category = root.GetProperty("category").GetString(),
                Listing = Text(root, "listing"),
                Entries = ParseEntries(root.TryGetProperty("entries", out var entries) ? entries : default),
            },
            "range" => new LogcoreDirEvent
            {
                Type = type,
                Path = root.GetProperty("path").GetString()!,
                Entry = Text(root, "entry"),
                First = Text(root, "first"),
                Last = Text(root, "last"),
                Aggregate = root.GetProperty("aggregate").GetBoolean(),
            },
            "itemError" => new LogcoreDirEvent
            {
                Type = type,
                Path = root.GetProperty("path").GetString()!,
                Entry = Text(root, "entry"),
                Code = root.GetProperty("code").GetInt32(),
                Params = ParseParams(root.TryGetProperty("params", out var p) ? p : default),
            },
            "error" => new LogcoreDirEvent
            {
                Type = type,
                Code = root.GetProperty("code").GetInt32(),
                Params = ParseParams(root.TryGetProperty("params", out var p) ? p : default),
            },
            _ => new LogcoreDirEvent { Type = type },
        };
    }

    static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    static IReadOnlyList<LogcoreEntryInfo> ParseEntries(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var entries = new List<LogcoreEntryInfo>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            entries.Add(new LogcoreEntryInfo(
                Text(item, "name") ?? "",
                item.TryGetProperty("size", out var size) && size.TryGetUInt64(out var bytes) ? bytes : 0ul,
                item.TryGetProperty("encrypted", out var encrypted) && encrypted.ValueKind == JsonValueKind.True,
                // 缺 supported 按支持处理：未知不等于不支持
                !(item.TryGetProperty("supported", out var supported) && supported.ValueKind == JsonValueKind.False)));
        }
        return entries;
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

/// <summary>页行（布局 v3）：原文与按字节区间切片后的时间 / 消息，以及 DLT 头部字段。</summary>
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

    /// <summary>DLT ECU 列现值（扩展头 WEID 优先，其次存储头）；非 DLT 行或缺失为 null。</summary>
    public string? Ecu { get; init; }

    /// <summary>DLT 应用标识；非 DLT 行或缺失为 null。</summary>
    public string? Apid { get; init; }

    /// <summary>DLT 上下文标识；非 DLT 行或缺失为 null。</summary>
    public string? Ctid { get; init; }

    /// <summary>DLT 消息类型名；非 DLT 行或缺失为 null。</summary>
    public string? TypeName { get; init; }

    /// <summary>DLT 消息子类型名；非 DLT 行或缺失为 null。</summary>
    public string? SubtypeName { get; init; }

    /// <summary>DLT 会话号；无扩展头或无会话时为 null（0 是有效会话号）。</summary>
    public uint? Session { get; init; }

    /// <summary>DLT 消息计数；非 DLT 行为 0。</summary>
    public byte MessageCounter { get; init; }

    /// <summary>DLT 无 AR 标志；非 DLT 行为 0。</summary>
    public byte Noar { get; init; }

    /// <summary>DLT 时间戳 `秒.微秒`（微秒六位零填充）；非 DLT 行或缺失为 null。</summary>
    public string? Timestamp { get; init; }

    /// <summary>崩溃类别（core 取值 0=Java、1=原生、2=ANR、3=Tombstone）；非崩溃为 null。</summary>
    public byte? CrashKind { get; init; }

    /// <summary>崩溃异常类型；非崩溃或 core 未提供时为 null。</summary>
    public string? ExceptionType { get; init; }

    /// <summary>崩溃包名；非崩溃或 core 未提供时为 null。</summary>
    public string? Package { get; init; }
}
