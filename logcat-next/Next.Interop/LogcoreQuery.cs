using System.Runtime.InteropServices;

namespace Next.Interop;

/// <summary>
/// 命中视图可用的查询读面（design D2/D4）：结果行数、定位、向后 / 向前取页。
/// 对外坐标一律为真实文档行号；页记录携带页头首行结果集序号。
/// </summary>
public interface IQueryPageSource
{
    ulong RowCount { get; }

    /// <summary>最近结果行的文档行号；空结果集返回 null，负锚点取首条。</summary>
    long? Resolve(long docRow);

    /// <summary>向后取页：起点为真实文档行号，页首是文档行号不小于起点的第一条结果。</summary>
    LogcorePage GetPage(long start, int count);

    /// <summary>向上取页：终点为排他文档行号，页内升序。</summary>
    LogcorePage GetPageBackward(long end, int count);
}

/// <summary>统计弹窗可用的查询读面：分布聚合与崩溃事件清单（JSON 文本协议）。</summary>
public interface IQueryStatsSource
{
    /// <summary>分布聚合；失败抛异常，仅文件源查询可用。</summary>
    string Aggregate(string requestJson);

    /// <summary>崩溃事件清单；失败抛异常，仅文件源查询可用。</summary>
    string Crashes(string requestJson);
}

/// <summary>
/// 查询句柄（design D2）：开启时已固化结果集，之后只读；与源句柄解耦，
/// 源关闭后仍读开启时的装载内容。实例内独立串行门，不与源句柄的取页门互相嵌套。
/// </summary>
public sealed class LogcoreQuery : IQueryPageSource, IQueryStatsSource, IDisposable
{
    readonly Exports _native;
    readonly SemaphoreSlim _gate = new(1, 1);
    IntPtr _handle;

    internal LogcoreQuery(Exports native, IntPtr handle)
    {
        _native = native;
        _handle = handle;
    }

    public ulong RowCount
    {
        get
        {
            _gate.Wait();
            try
            {
                var code = _native.QueryRowCount(Handle, out var rows);
                LogcoreSource.ThrowIfError(_native, code);
                return rows;
            }
            finally { _gate.Release(); }
        }
    }

    public long? Resolve(long docRow)
    {
        _gate.Wait();
        try
        {
            var code = _native.QueryResolve(Handle, docRow, out var resolved);
            LogcoreSource.ThrowIfError(_native, code);
            return resolved < 0 ? null : resolved;
        }
        finally { _gate.Release(); }
    }

    public LogcorePage GetPage(long start, int count)
    {
        _gate.Wait();
        try
        {
            var code = _native.QueryPage(Handle, start, count, out var buffer, out var length);
            return ReadPage(code, buffer, length);
        }
        finally { _gate.Release(); }
    }

    public LogcorePage GetPageBackward(long end, int count)
    {
        _gate.Wait();
        try
        {
            var code = _native.QueryPageBackward(Handle, end, count, out var buffer, out var length);
            return ReadPage(code, buffer, length);
        }
        finally { _gate.Release(); }
    }

    LogcorePage ReadPage(int code, IntPtr buffer, UIntPtr length)
    {
        try
        {
            LogcoreSource.ThrowIfError(_native, code);
            return buffer == IntPtr.Zero
                ? LogcorePage.Empty
                : LogcorePageDecoder.DecodePage(buffer, length);
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                _native.FreePage(buffer, length);
            }
        }
    }

    /// <summary>
    /// 分布聚合：请求与响应均为 JSON 文本（契约见 logcore/aggregation）。
    /// 失败抛 <see cref="LogcoreException"/>；仅文件源查询可用。
    /// </summary>
    public string Aggregate(string requestJson)
    {
        var text = Marshal.StringToCoTaskMemUTF8(requestJson);
        try
        {
            _gate.Wait();
            try
            {
                var code = _native.QueryAggregate(Handle, text, out var json);
                LogcoreSource.ThrowIfError(_native, code);
                return LogcoreJson.Take(_native, json);
            }
            finally { _gate.Release(); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>
    /// 崩溃事件清单：请求与响应均为 JSON 文本（契约见 logcore/aggregation）。
    /// 失败抛 <see cref="LogcoreException"/>；仅文件源查询可用。
    /// </summary>
    public string Crashes(string requestJson)
    {
        var text = Marshal.StringToCoTaskMemUTF8(requestJson);
        try
        {
            _gate.Wait();
            try
            {
                var code = _native.QueryCrashes(Handle, text, out var json);
                LogcoreSource.ThrowIfError(_native, code);
                return LogcoreJson.Take(_native, json);
            }
            finally { _gate.Release(); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>
    /// 发起导出：目标路径为绝对路径，写盘在后台线程进行；受理即返。
    /// 失败抛 <see cref="LogcoreException"/> 且不产生作业。
    /// </summary>
    public LogcoreExportJob Export(string path, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var text = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            _gate.Wait();
            try
            {
                var code = _native.QueryExport(Handle, text, overwrite ? 1 : 0, out var job);
                LogcoreSource.ThrowIfError(_native, code);
                return new LogcoreExportJob(_native, job);
            }
            finally { _gate.Release(); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>
    /// 发起带选项导出（format / columns / gzip，design D2）：仅 <c>SupportsExportFormats</c>
    /// 能力成立的引擎可用，旧引擎调用抛 <see cref="NotSupportedException"/>。
    /// 受理即返，写盘在 core 作业后台线程进行；受理失败抛 <see cref="LogcoreException"/> 且不产生作业。
    /// </summary>
    public LogcoreExportJob ExportWithOptions(string path, bool overwrite, LogcoreExportOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var exportWithOptions = _native.QueryExportWithOptions
            ?? throw new NotSupportedException("logcore_query_export_with_options");
        var text = Marshal.StringToCoTaskMemUTF8(LogcoreExportRequest.Build(path, overwrite, options));
        try
        {
            _gate.Wait();
            try
            {
                var code = exportWithOptions(Handle, text, out var job);
                LogcoreSource.ThrowIfError(_native, code);
                return new LogcoreExportJob(_native, job);
            }
            finally { _gate.Release(); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>释放查询句柄：幂等；不持有源句柄，无需先关源。</summary>
    public void Free()
    {
        var query = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (query == IntPtr.Zero)
        {
            return;
        }
        // 等待在途取页结束（design D6）：串行门内的调用完成后才释放句柄
        _gate.Wait();
        try
        {
            LogcoreSource.ThrowIfError(_native, _native.FreeQuery(query));
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => Free();

    IntPtr Handle
    {
        get
        {
            var query = _handle;
            if (query == IntPtr.Zero)
            {
                throw new ObjectDisposedException(nameof(LogcoreQuery));
            }
            return query;
        }
    }
}
