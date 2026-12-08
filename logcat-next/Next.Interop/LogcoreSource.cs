using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Next.Interop;

/// <summary>取页抽象：真实源与测试假实现共用（视口请求范围的测试 seam）。</summary>
public interface IPageFetcher
{
    LogcorePageRow[] GetPage(long start, int count);
}

/// <summary>上下文窗口抽象：真实源与测试假实现共用（design D3 的读取 seam）。</summary>
public interface IContextFetcher
{
    /// <summary>按锚点读取前后若干行；越界按引擎收缩，失败抛 <see cref="LogcoreException"/>。</summary>
    LogcorePageRow[] GetContext(long anchor, int before, int after);
}

/// <summary>feed 的行数组元素（与 core 的 <c>LogcoreLine</c> 布局一致）。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct LogcoreLine
{
    public IntPtr Data;
    public UIntPtr Len;
}

/// <summary>
/// 一个日志源句柄：plan 建句柄、commit 受理即返、结果经事件与描述读取；
/// close 释放源资源、free 才释放句柄。页调用按调用方语义串行化（core 状态机
/// 要求调用顺序合法，本壳一次只有一个装载中的源）。
/// </summary>
public sealed class LogcoreSource : IDisposable, IPageFetcher, IContextFetcher, IMarkStore
{
    readonly Exports _native;
    readonly SemaphoreSlim _gate = new(1, 1);
    IntPtr _handle;

    public LogcorePlan PlanInfo { get; }

    LogcoreSource(Exports native, IntPtr handle, LogcorePlan plan)
    {
        _native = native;
        _handle = handle;
        PlanInfo = plan;
    }

    /// <summary>第一段：构造请求并判定路由；失败抛 <see cref="LogcoreException"/> 且不产生句柄。</summary>
    public static LogcoreSource Plan(string requestJson)
    {
        var native = LogcoreLibrary.Load();
        var text = Marshal.StringToCoTaskMemUTF8(requestJson);
        try
        {
            var code = native.Plan(text, out var handle, out var planPtr);
            var planJson = LogcoreJson.Take(native, planPtr);
            ThrowIfError(native, code);
            using var doc = JsonDocument.Parse(planJson);
            var root = doc.RootElement;
            var plan = new LogcorePlan(
                root.GetProperty("route").GetString()!,
                root.GetProperty("estimatedSize").ValueKind == JsonValueKind.Null
                    ? null
                    : root.GetProperty("estimatedSize").GetInt64(),
                ReadCompressed(root));
            return new LogcoreSource(native, handle, plan);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>第二段：受理即返，装载在 core 内继续，结果经事件上报。</summary>
    public void Commit()
    {
        _gate.Wait();
        try { ThrowIfError(_native, _native.Commit(Handle)); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 第二段（entry 选择，压缩 change D3）：容器源携带选中 entry 受理。
    /// 引擎缺导出时抛 <see cref="NotSupportedException"/>（能力守卫前置判定）。
    /// </summary>
    public void CommitEntry(string entry)
    {
        _gate.Wait();
        var commitEntry = _native.CommitEntry
            ?? throw new NotSupportedException("logcore_commit_entry 导出缺失");
        var text = Marshal.StringToCoTaskMemUTF8(entry);
        try { ThrowIfError(_native, commitEntry(Handle, text)); }
        finally
        {
            Marshal.FreeCoTaskMem(text);
            _gate.Release();
        }
    }

    /// <summary>
    /// 发起容器列举扫描任务（压缩 change D4）：容器源专用；重复发起取消旧任务。
    /// 引擎缺导出时抛 <see cref="NotSupportedException"/>。
    /// </summary>
    public void BeginEntryScan()
    {
        _gate.Wait();
        var begin = _native.BeginEntryScan
            ?? throw new NotSupportedException("logcore_begin_entry_scan 导出缺失");
        try { ThrowIfError(_native, begin(Handle)); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 取走扫描事件（压缩 change D4）：JSON 数组元素形状
    /// <c>{ type, name?, size?, first?, last? }</c>；type ∈ entry / range / done / cancelled / error。
    /// 引擎缺导出时抛 <see cref="NotSupportedException"/>。
    /// </summary>
    public JsonElement[] PollScanEvents()
    {
        _gate.Wait();
        var poll = _native.PollScanEvents
            ?? throw new NotSupportedException("logcore_poll_scan_events 导出缺失");
        try
        {
            ThrowIfError(_native, poll(Handle, out var ptr));
            var json = LogcoreJson.Take(_native, ptr);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>解析 plan 回执的压缩块（压缩 change D3）：缺块返回 null。</summary>
    internal static LogcoreCompressedPlan? ReadCompressed(JsonElement root)
    {
        if (!root.TryGetProperty("compressed", out var cz) || cz.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var kind = cz.GetProperty("kind").GetString() ?? "";
        var listing = cz.GetProperty("listing").GetString() ?? "";
        var entries = new List<LogcoreEntryInfo>();
        if (cz.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                entries.Add(new LogcoreEntryInfo(
                    item.GetProperty("name").GetString() ?? "",
                    item.GetProperty("size").GetUInt64(),
                    item.GetProperty("encrypted").GetBoolean(),
                    item.GetProperty("supported").GetBoolean()));
            }
        }
        return new LogcoreCompressedPlan(kind, listing, entries);
    }

    /// <summary>
    /// 采集推入（design D4）：行数组深拷贝入队即返；超单批上限整批拒绝。
    /// 与取页 / 事件轮询共用串行门，保证 core 调用顺序。
    /// </summary>
    public void Feed(IReadOnlyList<byte[]> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            return;
        }
        if (lines.Count > LogcoreCaptureRequest.MaxFeedLines)
        {
            throw new ArgumentException(
                $"单批推入不得超过 {LogcoreCaptureRequest.MaxFeedLines} 行", nameof(lines));
        }

        var pinned = new GCHandle[lines.Count];
        var structs = new LogcoreLine[lines.Count];
        GCHandle arrayHandle = default;
        _gate.Wait();
        try
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i] ?? throw new ArgumentException("行不得为 null", nameof(lines));
                pinned[i] = line.Length == 0
                    ? default
                    : GCHandle.Alloc(line, GCHandleType.Pinned);
                structs[i] = new LogcoreLine
                {
                    Data = line.Length == 0 ? IntPtr.Zero : pinned[i].AddrOfPinnedObject(),
                    Len = (UIntPtr)(ulong)line.Length,
                };
            }
            arrayHandle = GCHandle.Alloc(structs, GCHandleType.Pinned);
            var code = _native.Feed(
                Handle,
                arrayHandle.AddrOfPinnedObject(),
                (UIntPtr)(ulong)structs.Length);
            ThrowIfError(_native, code);
        }
        finally
        {
            if (arrayHandle.IsAllocated)
            {
                arrayHandle.Free();
            }
            foreach (var handle in pinned)
            {
                if (handle.IsAllocated)
                {
                    handle.Free();
                }
            }
            _gate.Release();
        }
    }

    /// <summary>停止：排空队列、刷盘、发 stopped；采集文件与锁标记保留。</summary>
    public void Stop()
    {
        _gate.Wait();
        try { ThrowIfError(_native, _native.Stop(Handle)); }
        finally { _gate.Release(); }
    }

    /// <summary>提升：停止排空完成后把同一句柄转为文件源；仅「已停止」合法。</summary>
    public void Promote()
    {
        _gate.Wait();
        try { ThrowIfError(_native, _native.Promote(Handle)); }
        finally { _gate.Release(); }
    }

    /// <summary>一次取走全部待处理事件；空数组合法。</summary>
    public IReadOnlyList<LogcoreEvent> PollEvents()
    {
        _gate.Wait();
        try
        {
            var code = _native.PollEvents(Handle, out var ptr);
            var json = LogcoreJson.Take(_native, ptr);
            ThrowIfError(_native, code);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(LogcoreEvent.Parse).ToArray();
        }
        finally { _gate.Release(); }
    }

    public LogcoreProgress GetProgress()
    {
        _gate.Wait();
        try
        {
            var code = _native.GetProgress(Handle, out var ptr);
            var json = LogcoreJson.Take(_native, ptr);
            ThrowIfError(_native, code);
            using var doc = JsonDocument.Parse(json);
            return LogcoreProgress.Parse(doc.RootElement);
        }
        finally { _gate.Release(); }
    }

    /// <summary>描述：受理后即可读；装载未完成时 rowCount/docSize 为当前值。</summary>
    public LogcoreDescriptor GetDescriptor()
    {
        _gate.Wait();
        try
        {
            var code = _native.GetDescriptor(Handle, out var ptr);
            var json = LogcoreJson.Take(_native, ptr);
            ThrowIfError(_native, code);
            using var doc = JsonDocument.Parse(json);
            return LogcoreDescriptor.Parse(doc.RootElement);
        }
        finally { _gate.Release(); }
    }

    /// <summary>结果集行数：仅装载完成可用。</summary>
    public ulong RowCount()
    {
        _gate.Wait();
        try
        {
            var code = _native.RowCount(Handle, out var rows);
            ThrowIfError(_native, code);
            return rows;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 取页：布局 v1 缓冲由 core 分配，解码为托管行模型后立即释放
    /// （design D6——不跨帧持有原生缓冲）。
    /// </summary>
    public LogcorePageRow[] GetPage(long start, int count)
    {
        _gate.Wait();
        try
        {
            var code = _native.Page(Handle, start, count, out var buffer, out var length);
            ThrowIfError(_native, code);
            if (buffer == IntPtr.Zero)
            {
                return [];
            }
            return LogcorePageDecoder.DecodeAndRelease(buffer, length, _native.FreePage);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 上下文窗口：锚点 0 基，边界由引擎收缩；布局 v2 缓冲解码后立即释放（design D6）。
    /// 引擎缺 <c>logcore_context</c> 导出时抛 <see cref="NotSupportedException"/>，
    /// 调用方按能力门控先行，不应在未知态进入本方法。
    /// </summary>
    public LogcorePageRow[] GetContext(long anchor, int before, int after)
    {
        var context = _native.Context
            ?? throw new NotSupportedException("logcore_context 导出缺失");
        _gate.Wait();
        try
        {
            var code = context(Handle, anchor, before, after, out var buffer, out var length);
            ThrowIfError(_native, code);
            if (buffer == IntPtr.Zero)
            {
                return [];
            }
            return LogcorePageDecoder.DecodeAndRelease(buffer, length, _native.FreePage);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 在已装载源上开启查询：扫描同步完成，结果集固化在查询句柄内（design D2）。
    /// 开启属于源上的调用，与源取页共用一把串行门；返回的查询句柄自带独立门。
    /// </summary>
    public LogcoreQuery OpenQuery(string filterJson)
    {
        ArgumentNullException.ThrowIfNull(filterJson);
        var text = Marshal.StringToCoTaskMemUTF8(filterJson);
        try
        {
            _gate.Wait();
            try
            {
                var code = _native.OpenQuery(Handle, text, out var query);
                ThrowIfError(_native, code);
                return new LogcoreQuery(_native, query);
            }
            finally { _gate.Release(); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    // 标记方法直接调 native、不进 _gate：页读取/解码慢路径不阻塞打标与重绘。
    // 线程契约（design D7）：标记方法与 Dispose / Free 由宿主同一线程串行调用，
    // 本类不提供标记方法与释放并发的保护。

    /// <summary>标记一行：幂等；越界抛参数错误。</summary>
    public void Mark(uint row) => ThrowIfError(_native, _native.Mark(Handle, row));

    /// <summary>取消一行标记：幂等；越界抛参数错误。</summary>
    public void Unmark(uint row) => ThrowIfError(_native, _native.Unmark(Handle, row));

    /// <summary>清空全部标记：空集同样成功（含持久化存储）。</summary>
    public void Clear() => ThrowIfError(_native, _native.ClearMarks(Handle));

    /// <summary>当前标记总数。</summary>
    public ulong MarkCount()
    {
        var code = _native.MarkCount(Handle, out var count);
        ThrowIfError(_native, code);
        return count;
    }

    /// <summary>下一个标记（严格排他）；无结果返回 false 并置 row = -1。</summary>
    public bool TryNextMark(long anchor, out long row)
    {
        var code = _native.NextMark(Handle, anchor, out row);
        ThrowIfError(_native, code);
        return row >= 0;
    }

    /// <summary>上一个标记（严格排他）；无结果返回 false 并置 row = -1。</summary>
    public bool TryPrevMark(long anchor, out long row)
    {
        var code = _native.PrevMark(Handle, anchor, out row);
        ThrowIfError(_native, code);
        return row >= 0;
    }

    // 空 Span 没有可固定的数组；用非空哨兵走 native 的 count == 0 校验。
    static readonly IntPtr EmptySpanSentinel = (IntPtr)1;

    /// <summary>
    /// 批量读取逐行标记状态：一字节一行（0/1），<c>destination.Length</c> 同时作为
    /// 请求条数与容量，返回实际写入行数（不超过自起点起的剩余行数）。
    /// 内部经池租借缓冲交 native 写入后按返回行数拷回，任意 Span（含 <c>stackalloc</c>）均可。
    /// </summary>
    public int GetMarkBits(long start, Span<byte> destination)
    {
        var handle = Handle;
        if (destination.IsEmpty)
        {
            var empty = _native.MarkBits(handle, start, 0, EmptySpanSentinel, UIntPtr.Zero, out var zero);
            ThrowIfError(_native, empty);
            return checked((int)(ulong)zero);
        }

        var count = destination.Length;
        var scratch = ArrayPool<byte>.Shared.Rent(count);
        var pinned = GCHandle.Alloc(scratch, GCHandleType.Pinned);
        try
        {
            var code = _native.MarkBits(
                handle,
                start,
                count,
                pinned.AddrOfPinnedObject(),
                (UIntPtr)(uint)count,
                out var written);
            ThrowIfError(_native, code);
            var rows = checked((int)(ulong)written);
            scratch.AsSpan(0, rows).CopyTo(destination);
            return rows;
        }
        finally
        {
            pinned.Free();
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>关闭：释放源资源；句柄保留至 <see cref="Free"/>。</summary>
    public void Close()    {
        _gate.Wait();
        try { ThrowIfError(_native, _native.Close(Handle)); }
        finally { _gate.Release(); }
    }

    /// <summary>释放句柄：仅在已关闭时合法；未关闭抛 INVALID_STATE 且不释放。</summary>
    public void Free()
    {
        var handle = Handle;
        var code = _native.FreeHandle(handle);
        ThrowIfError(_native, code);
        Interlocked.CompareExchange(ref _handle, IntPtr.Zero, handle);
    }

    public void Dispose()
    {
        var handle = _handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }
        try
        {
            Close();
        }
        catch (LogcoreException)
        {
            // 收尾尽力而为；句柄仍按 free 归还，避免泄漏。
        }
        var code = _native.FreeHandle(Interlocked.Exchange(ref _handle, IntPtr.Zero));
        if (code != LogcoreErrorCodes.Ok)
        {
            _handle = handle;
        }
    }

    IntPtr Handle
    {
        get
        {
            var handle = _handle;
            if (handle == IntPtr.Zero)
            {
                throw new ObjectDisposedException(nameof(LogcoreSource));
            }
            return handle;
        }
    }

    internal static void ThrowIfError(Exports native, int code)
    {
        if (code == LogcoreErrorCodes.Ok)
        {
            return;
        }
        var take = native.TakeLastError(out var ptr);
        var json = LogcoreJson.Take(native, ptr);
        if (take != LogcoreErrorCodes.Ok || json == "null")
        {
            throw new LogcoreException(code, new Dictionary<string, JsonElement>(StringComparer.Ordinal));
        }
        throw LogcoreException.FromJson(json);
    }
}
