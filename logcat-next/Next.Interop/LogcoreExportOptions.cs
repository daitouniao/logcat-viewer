using System.Text.Json.Nodes;

namespace Next.Interop;

/// <summary>导出线格式（core <c>ExportFormat</c> 线上取值，大小写敏感）。</summary>
public enum LogcoreExportFormat
{
    Text,
    Csv,
    Json,
}

/// <summary>
/// 带选项导出（core <c>logcore_query_export_with_options</c> 请求面）。
/// <see cref="Text"/> 不接受列选择（core 缺省列 = 全部声明列）；
/// 结构化格式的 <see cref="Columns"/> 为声明列标识的有序子集。
/// </summary>
public sealed record LogcoreExportOptions(
    LogcoreExportFormat Format = LogcoreExportFormat.Text,
    IReadOnlyList<string>? Columns = null,
    bool Gzip = false)
{
    /// <summary>格式线上取值；未知枚举值在构造请求前即拒绝（不透传引擎）。</summary>
    internal string FormatName => Format switch
    {
        LogcoreExportFormat.Text => "Text",
        LogcoreExportFormat.Csv => "Csv",
        LogcoreExportFormat.Json => "Json",
        _ => throw new ArgumentOutOfRangeException(nameof(Format), Format, null),
    };
}

/// <summary>带选项导出请求 JSON 构造（design D2）：字段与 core 契约一致。</summary>
public static class LogcoreExportRequest
{
    /// <summary>
    /// 构造请求：<c>path</c> / <c>overwrite</c> / <c>format</c> 恒写；
    /// <c>columns</c> 仅结构化格式提交（Text 不提交，core 缺省 = 全部声明列）；
    /// <c>gzip</c> 仅 true 提交（与过滤载荷同口径：假值省略）。
    /// </summary>
    public static string Build(string path, bool overwrite, LogcoreExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var root = new JsonObject
        {
            ["path"] = path,
            ["overwrite"] = overwrite,
            ["format"] = options.FormatName,
        };
        if (options.Format is not LogcoreExportFormat.Text && options.Columns is { } columns)
        {
            var array = new JsonArray();
            foreach (var column in columns)
            {
                array.Add(column);
            }
            root["columns"] = array;
        }
        if (options.Gzip)
        {
            root["gzip"] = true;
        }
        return root.ToJsonString();
    }
}
