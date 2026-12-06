using Next.Interop;

namespace Next.App.Services;

/// <summary>结果集导出终态：完成 / 取消 / 失败。</summary>
internal enum ResultSetExportOutcome
{
    Completed,
    Cancelled,
    Failed,
}

/// <summary>作业警示汇总条目（kind + 出现次数）。</summary>
internal sealed record ResultSetExportWarning(string Kind, int Count);

/// <summary>
/// 结果集导出终态：完成含行数与字节数；取消含已写行数；失败含原因键或错误文本。
/// </summary>
internal sealed record ResultSetExportResult(
    ResultSetExportOutcome Outcome,
    ulong WrittenRows,
    ulong Rows,
    string TargetPath,
    IReadOnlyList<ResultSetExportWarning> Warnings,
    string? ReasonKey = null,
    string? Error = null);

/// <summary>
/// 一次结果集导出调用面：临时查询（受理后由 runner 释放）、目标路径、覆盖标记与导出选项。
/// 查询以 <see cref="IQueryPageSource"/> 承载（VM 测试可注入假源）；真实 runner 仅接受
/// <see cref="LogcoreQuery"/>（带选项导出为查询句柄原生能力）。
/// </summary>
internal sealed record ResultSetExportInvocation(
    IQueryPageSource Query,
    string TargetPath,
    bool Overwrite,
    LogcoreExportOptions Options);

/// <summary>
/// 结果集导出 runner 接口：VM 经此接线（design D3），测试可注入假 runner。
/// </summary>
internal interface IResultSetExportRunner
{
    Task<ResultSetExportResult> RunAsync(
        ResultSetExportInvocation invocation,
        Action<long, long> onProgress,
        CancellationToken ct);
}

/// <summary>导出失败原因键（呈现面用）：InvalidArg 字段映射为对应本地化提示（design D8）。</summary>
internal static class ResultSetExportReasonKeys
{
    public const string Prefix = "Export.InvalidArg.";

    /// <summary>引擎 InvalidArg 字段 → 本地化原因键；无字段或未登记字段返回 null（走通用错误文本）。</summary>
    public static string? FromField(string? field) =>
        field is "path" or "format" or "columns" or "gzip" ? Prefix + field : null;
}

/// <summary>
/// 结果集导出（design D1/D3）：受理即释放临时查询（core 作业持结果快照），随后在后台
/// 循环轮询作业事件：progress 节流上报，warning 汇总，done / cancelled / error 进入终态。
/// 取消为协作式：观察到取消令牌后置位引擎取消并继续轮询至终态（保证终态事件被取走）。
/// 终态后释放作业（阻塞至工作线程结束）。
/// </summary>
internal sealed class ResultSetExportRunner : IResultSetExportRunner
{
    /// <summary>事件轮询间隔（毫秒）：进度粒度取 100ms，与状态栏刷新节奏同量级。</summary>
    internal const int PollIntervalMilliseconds = 100;

    public async Task<ResultSetExportResult> RunAsync(
        ResultSetExportInvocation invocation,
        Action<long, long> onProgress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var query = invocation.Query as LogcoreQuery
            ?? throw new InvalidOperationException("结果集导出要求真实查询句柄（LogcoreQuery）");
        LogcoreExportJob job;
        try
        {
            job = query.ExportWithOptions(
                invocation.TargetPath, invocation.Overwrite, invocation.Options);
        }
        finally
        {
            // 受理成败都释放临时查询：受理成功 core 持快照，源与查询关闭不影响导出（design D1）
            query.Dispose();
        }
        var warnings = new Dictionary<string, int>(StringComparer.Ordinal);
        var cancelRequested = false;
        try
        {
            while (true)
            {
                if (!cancelRequested && ct.IsCancellationRequested)
                {
                    cancelRequested = true;
                    job.Cancel();
                }
                var terminal = Collect(job, invocation, warnings, onProgress);
                if (terminal is { } result)
                {
                    return result;
                }
                await Task.Delay(PollIntervalMilliseconds, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            // 终态后释放：阻塞至工作线程结束，之后不再写盘
            job.Dispose();
        }
    }

    /// <summary>取走并处理一批事件；出现终态时返回终态结果，否则返回 null。</summary>
    ResultSetExportResult? Collect(
        LogcoreExportJob job,
        ResultSetExportInvocation invocation,
        Dictionary<string, int> warnings,
        Action<long, long> onProgress)
    {
        foreach (var evt in job.PollEvents())
        {
            switch (evt.Type)
            {
                case "progress":
                    onProgress((long)evt.WrittenRows!.Value, (long)evt.TotalRows!.Value);
                    break;
                case "warning":
                    var kind = evt.Kind ?? "unknown";
                    warnings[kind] = warnings.TryGetValue(kind, out var count) ? count + 1 : 1;
                    break;
                case "done":
                    return new ResultSetExportResult(
                        ResultSetExportOutcome.Completed,
                        evt.Rows!.Value,
                        evt.Rows.Value,
                        invocation.TargetPath,
                        [.. warnings.Select(w => new ResultSetExportWarning(w.Key, w.Value))]);
                case "cancelled":
                    return new ResultSetExportResult(
                        ResultSetExportOutcome.Cancelled,
                        evt.WrittenRows!.Value,
                        evt.WrittenRows.Value,
                        invocation.TargetPath,
                        [.. warnings.Select(w => new ResultSetExportWarning(w.Key, w.Value))]);
                case "error":
                    return new ResultSetExportResult(
                        ResultSetExportOutcome.Failed,
                        0,
                        0,
                        invocation.TargetPath,
                        [.. warnings.Select(w => new ResultSetExportWarning(w.Key, w.Value))],
                        ReasonKey(evt),
                        ErrorText(evt));
            }
        }
        return null;
    }

    static string? ReasonKey(LogcoreExportEvent evt) =>
        evt.Code == LogcoreErrorCodes.InvalidArg
        && evt.Params is { } parameters
        && parameters.TryGetValue("field", out var field)
        && field.ValueKind == System.Text.Json.JsonValueKind.String
            ? ResultSetExportReasonKeys.FromField(field.GetString())
            : null;

    static string? ErrorText(LogcoreExportEvent evt)
    {
        if (evt.Code is not { } code)
        {
            return null;
        }
        var name = LogcoreErrorCodes.Name(code);
        if (evt.Params is { } parameters
            && parameters.TryGetValue("reason", out var reason)
            && reason.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            return $"{name}（{reason.GetString()}）";
        }
        return name;
    }
}
