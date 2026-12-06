using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 选项对话框产出（design D4）：格式、压缩与有序列选择。
/// <see cref="Columns"/> 仅结构化格式有值（用户勾选顺序）；Text 恒为 null。
/// </summary>
internal sealed record ExportOptionsResult(
    LogcoreExportFormat Format,
    bool Gzip,
    IReadOnlyList<string>? Columns)
{
    /// <summary>转为绑定层选项：Text 不携带列选择（core 契约）。</summary>
    public LogcoreExportOptions ToInteropOptions() => new(
        Format,
        Format is LogcoreExportFormat.Text ? null : Columns,
        Gzip);
}

/// <summary>
/// 选项对话框入参（design D4/D8）：引擎能力与当前文档描述符列集。
/// 旧引擎或能力未知时 <see cref="SupportsFormats"/> 为 false，对话框只呈现 Text
/// 且不提供 gzip 与列选择（不静默降级）。
/// </summary>
internal sealed record ExportOptionsRequest(
    bool SupportsFormats,
    IReadOnlyList<LogcoreColumnDef> Columns);

/// <summary>结果集导出默认文件名（design D4）：源文件名 + 范围后缀 + 格式扩展名（gzip 追加 .gz）。</summary>
internal static class ResultSetExportName
{
    /// <summary>「仅看标记」开启亦视为有过滤（与结果集来源口径一致）。</summary>
    public static string Suggest(string? sourcePath, bool filtered, ExportOptionsResult options)
    {
        var name = string.IsNullOrWhiteSpace(sourcePath) ? "logcat" : Path.GetFileNameWithoutExtension(sourcePath);
        var extension = options.Format switch
        {
            LogcoreExportFormat.Csv => ".csv",
            LogcoreExportFormat.Json => ".json",
            _ => ".txt",
        };
        if (options.Gzip)
        {
            extension += ".gz";
        }
        return $"{name}_{(filtered ? "filtered" : "result")}{extension}";
    }
}
