using Next.Interop;

namespace Next.App.Services;

/// <summary>导出行区间：起始行 + 行数。调用方保证升序、互不重叠。</summary>
internal readonly record struct ExportRowRange(long Start, long Count);

/// <summary>
/// 导出取行源：按行区间取行。任一行取不到返回 null，由导出整体失败（宁缺勿假，
/// 与复制链路同一口径）。取行源持有触发时刻的快照引用（视图取行源或导出查询）。
/// </summary>
internal interface IExportRowSource
{
    Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count);
}

/// <summary>文件系统探针：真实实现走 File API，测试可注入假实现。</summary>
internal interface IExportFileGateway
{
    bool Exists(string path);
    Stream CreateNew(string path);
    void Delete(string path);
    /// <summary>原子提交：目标已存在则替换，否则改名落定。</summary>
    void Commit(string tempPath, string targetPath);
}

/// <summary>File API 实现：临时文件与目标同目录（恒同卷，替换可用）。</summary>
internal sealed class FileExportGateway : IExportFileGateway
{
    public bool Exists(string path) => File.Exists(path);

    public Stream CreateNew(string path) =>
        new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    public void Delete(string path) => File.Delete(path);

    public void Commit(string tempPath, string targetPath)
    {
        if (File.Exists(targetPath))
        {
            File.Replace(tempPath, targetPath, null);
        }
        else
        {
            File.Move(tempPath, targetPath);
        }
    }
}

/// <summary>
/// 标记行导出取数源（design D2）：持有 markedOnly 查询的顺序翻页游标。导出器按结果集
/// 序号升序调用；取页锚点 = 上一页末行 Ord + 1（页行 Ord 即真实文档行号）。查询开启即
/// 固化快照，导出期间标记增删不影响本源取数内容。乱序调用或取页异常按取数失败处理。
/// </summary>
internal sealed class MarkedRowExportSource(IQueryPageSource query) : IExportRowSource
{
    long _nextOrdinal;
    long _nextAnchor;

    public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
    {
        if (start != _nextOrdinal || count is < 1 or > LogcoreErrorCodes.MaxPageRows)
        {
            return Task.FromResult<LogcorePageRow[]?>(null);
        }
        LogcorePageRow[] page;
        try
        {
            page = query.GetPage(_nextAnchor, (int)count).Rows;
        }
        catch (LogcoreException)
        {
            return Task.FromResult<LogcorePageRow[]?>(null);
        }
        if (page.Length == 0)
        {
            // 快照内按序翻页不应出现空页；出现即取数异常（宁缺勿假）
            return Task.FromResult<LogcorePageRow[]?>(null);
        }
        _nextOrdinal += page.Length;
        _nextAnchor = page[^1].Ord + 1;
        return Task.FromResult<LogcorePageRow[]?>(page);
    }
}

/// <summary>
/// 选择行导出取数源（design D3）：持有触发时刻的视图取行源引用。区间快照由调用方在
/// 触发时刻固定后传入导出服务；本源只负责按区间取行，任一行取不到即整体失败。
/// </summary>
internal sealed class ViewRowExportSource(IViewRowSource provider) : IExportRowSource
{
    public async Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) =>
        await provider.FetchRangeAsync(start, count).ConfigureAwait(false);
}

/// <summary>导出终态：完成 / 取消 / 失败。完成与取消含已写行数；失败含原因。</summary>
internal enum RowExportOutcome
{
    Completed,
    Cancelled,
    Failed,
}

internal sealed record RowExportResult(
    RowExportOutcome Outcome,
    long WrittenRows,
    string TargetPath,
    string? Error = null,
    string? ReasonKey = null);

/// <summary>宿主可判定的导出失败原因键（呈现面用）：状态栏按键取本地化文案。</summary>
internal static class ExportReasonKeys
{
    /// <summary>行区间取行不完整（源行数不足或取数中断）。</summary>
    public const string IncompleteFetch = "Export.Reason.IncompleteFetch";
}

/// <summary>
/// 行集合导出脚手架（design D1/D4）：输入升序不重叠行区间 + 逐段取行源 + 目标路径，
/// 流式写出（逐条记录原文 UTF-8 字节 + 换行符），先写目标同目录临时文件，全部写出
/// 成功后原子替换目标。失败与取消口径：任一段取数失败即整体失败（宁缺勿假）；取消在
/// 段间检查点生效；终态后目标不出现部分内容，临时文件被清理。完成判据 = 目标完成替换
/// ——替换完成后到达的取消不回退产物。
/// </summary>
internal sealed class RowSetExporter(IExportFileGateway gateway)
{
    /// <summary>取数分块大小：沿用 core 页大小，取消检查点随块粒度细化。</summary>
    const int FetchChunk = LogcoreErrorCodes.MaxPageRows;

    static readonly byte[] Newline = [(byte)'\n'];

    public async Task<RowExportResult> ExportAsync(
        IReadOnlyList<ExportRowRange> ranges,
        IExportRowSource source,
        string targetPath,
        Action<long, long>? onProgress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(targetPath);
        var total = 0L;
        foreach (var range in ranges)
        {
            total += range.Count;
        }

        var tempPath = targetPath + ".exporting";
        long written = 0;
        string? failReason = null;
        try
        {
            // 残留临时文件（如上一次进程中断）先清理，保证 CreateNew 必成
            if (gateway.Exists(tempPath))
            {
                gateway.Delete(tempPath);
            }
            await using (var stream = gateway.CreateNew(tempPath))
            {
                foreach (var range in ranges)
                {
                    if (failReason is not null)
                    {
                        break;
                    }
                    for (var offset = 0L; offset < range.Count; offset += FetchChunk)
                    {
                        ct.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(FetchChunk, range.Count - offset);
                        var rows = await source.FetchRangeAsync(range.Start + offset, count)
                            .ConfigureAwait(false);
                        if (rows is null || rows.Length != count)
                        {
                            // 原因键化（design D2）：中文文案由呈现面按键取，导出器只携带键
                            failReason = ExportReasonKeys.IncompleteFetch;
                            break;
                        }
                        foreach (var row in rows)
                        {
                            var raw = row.Raw;
                            if (raw.Length > 0)
                            {
                                await stream.WriteAsync(raw, ct).ConfigureAwait(false);
                            }
                            await stream.WriteAsync(Newline, ct).ConfigureAwait(false);
                            written++;
                        }
                        onProgress?.Invoke(written, total);
                    }
                }
            }
            if (failReason is not null)
            {
                // 流已释放再清理：Windows 上打开中的文件无法删除，临时文件清理须在 using 之后
                return Fail(RowExportOutcome.Failed, written, targetPath, tempPath, null, failReason);
            }
            // 提交：此后到达的取消不检查、不回退（完成判据 = 目标完成替换）
            gateway.Commit(tempPath, targetPath);
            return new RowExportResult(RowExportOutcome.Completed, written, targetPath);
        }
        catch (OperationCanceledException)
        {
            return Fail(RowExportOutcome.Cancelled, written, targetPath, tempPath, null);
        }
        catch (Exception ex)
        {
            return Fail(RowExportOutcome.Failed, written, targetPath, tempPath, ex.Message);
        }
    }

    RowExportResult Fail(RowExportOutcome outcome, long written, string targetPath, string tempPath, string? error, string? reasonKey = null)
    {
        try
        {
            if (gateway.Exists(tempPath))
            {
                gateway.Delete(tempPath);
            }
        }
        catch
        {
            // 清理失败不改变终态与错误口径
        }
        return new RowExportResult(outcome, written, targetPath, error, reasonKey);
    }
}

/// <summary>
/// 导出进度放行（沿用 LoadProgressThrottle 模式）：行数变化才参评，首个快照必放行，
/// 之后每最小间隔至多放行一次；minIntervalMs 取极大值时确定性只放行一次（测试锚点）。
/// </summary>
internal sealed class ExportProgressThrottle(long minIntervalMs)
{
    long? _lastTick;
    long _lastWritten = -1;

    public bool TryNext(long written, long total, out (long Written, long Total) snapshot)
    {
        snapshot = (written, total);
        if (written == _lastWritten)
        {
            return false;
        }
        var now = Environment.TickCount64;
        if (_lastTick is { } last && now - last < minIntervalMs)
        {
            return false;
        }
        _lastTick = now;
        _lastWritten = written;
        return true;
    }
}
