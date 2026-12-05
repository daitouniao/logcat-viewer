using System.Text.Json;

namespace Next.Interop;

/// <summary>分布聚合项：missing=true 为「元数据缺失」项（无取值，置于有效项之后）。</summary>
public sealed record AggregateItem(bool Missing, string? Value, ulong Count);

/// <summary>崩溃事件清单项：kind 为引擎原始编码（集合外编码按未知类别呈现）。</summary>
public sealed record CrashItem(long Row, int Kind, string? ExceptionType, string? PackageName, ulong? Pid, ulong? Tid);

/// <summary>分布聚合响应：items 按引擎返回序（计数降序，缺失项在末尾）。</summary>
public sealed record StatsDistribution(IReadOnlyList<AggregateItem> Items, ulong TotalDistinct, bool Truncated);

/// <summary>崩溃清单响应：items 按文档行号升序；total 为筛选后、截断前的总数。</summary>
public sealed record StatsCrashList(IReadOnlyList<CrashItem> Items, ulong Total, bool Truncated);

/// <summary>
/// 聚合与崩溃清单的请求构造与响应解析（契约见 logcore/aggregation）：
/// 请求 `{"dimension":..,"topN":N}` 与 `{"crashKinds":[..],"limit":N}`；
/// 响应 `{"items":[..],"totalDistinct":N,"truncated":bool}` 与 `{"items":[..],"total":N,"truncated":bool}`。
/// 解析对缺失 / 空值容错：缺字段按零值处理，不抛异常。
/// </summary>
public static class LogcoreStats
{
    public const int DefaultTopN = 50;
    public const int DefaultCrashLimit = 200;

    public static string AggregateRequest(string dimension, int topN)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dimension"] = dimension,
            ["topN"] = topN,
        };
        return JsonSerializer.Serialize(map);
    }

    public static string CrashesRequest(IReadOnlyCollection<int> crashKinds, int limit)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["crashKinds"] = crashKinds,
            ["limit"] = limit,
        };
        return JsonSerializer.Serialize(map);
    }

    public static StatsDistribution ParseDistribution(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = new List<AggregateItem>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in arr.EnumerateArray())
            {
                var missing = it.TryGetProperty("missing", out var m) && m.ValueKind == JsonValueKind.True;
                var count = GetUlong(it, "count");
                if (missing)
                {
                    items.Add(new AggregateItem(true, null, count));
                }
                else
                {
                    items.Add(new AggregateItem(false, GetValueText(it), count));
                }
            }
        }
        return new StatsDistribution(items, GetUlong(root, "totalDistinct"), GetBool(root, "truncated"));
    }

    public static StatsCrashList ParseCrashList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = new List<CrashItem>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in arr.EnumerateArray())
            {
                items.Add(new CrashItem(
                    (long)GetUlong(it, "row"),
                    it.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetInt32() : -1,
                    GetNullableString(it, "exceptionType"),
                    GetNullableString(it, "packageName"),
                    GetNullableUlong(it, "pid"),
                    GetNullableUlong(it, "tid")));
            }
        }
        return new StatsCrashList(items, GetUlong(root, "total"), GetBool(root, "truncated"));
    }

    static string? GetValueText(JsonElement item) =>
        item.TryGetProperty("value", out var v) switch
        {
            true when v.ValueKind == JsonValueKind.String => v.GetString(),
            true when v.ValueKind == JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };

    static ulong GetUlong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt64(out var n)
            ? n
            : 0;

    static bool GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static string? GetNullableString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static ulong? GetNullableUlong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt64(out var n)
            ? n
            : null;
}
