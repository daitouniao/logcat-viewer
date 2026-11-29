using System.Runtime.InteropServices;
using System.Text.Json;

namespace Next.Interop;

/// <summary>
/// 导出作业句柄（design D8）：轮询事件、取消、终态便捷读取；释放同步等待工作线程结束。
/// 同一作业上的轮询 / 取消 / 释放按宿主串行调用，门只防误入并发。
/// </summary>
public sealed class LogcoreExportJob : IDisposable
{
    readonly Exports _native;
    readonly SemaphoreSlim _gate = new(1, 1);
    IntPtr _handle;

    internal LogcoreExportJob(Exports native, IntPtr handle)
    {
        _native = native;
        _handle = handle;
    }

    /// <summary>一次取走全部待处理事件；空数组表示暂无事件。</summary>
    public IReadOnlyList<LogcoreExportEvent> PollEvents()
    {
        _gate.Wait();
        try
        {
            var code = _native.ExportPollEvents(Handle, out var ptr);
            var json = LogcoreJson.Take(_native, ptr);
            LogcoreSource.ThrowIfError(_native, code);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(LogcoreExportEvent.Parse).ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>从一批已取事件中取终态；未出现终态返回 null。</summary>
    public static LogcoreExportEvent? TerminalOf(IReadOnlyList<LogcoreExportEvent> events)
    {
        for (var i = events.Count - 1; i >= 0; i--)
        {
            if (events[i].IsTerminal)
            {
                return events[i];
            }
        }
        return null;
    }

    /// <summary>取消为异步：置位即返回，工作线程在检查点停止并上报终态。</summary>
    public void Cancel()
    {
        _gate.Wait();
        try
        {
            LogcoreSource.ThrowIfError(_native, _native.ExportCancel(Handle));
        }
        finally { _gate.Release(); }
    }

    /// <summary>释放作业句柄：幂等；阻塞至工作线程结束，之后不再写盘。</summary>
    public void Free()
    {
        var job = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (job == IntPtr.Zero)
        {
            return;
        }
        _gate.Wait();
        try
        {
            LogcoreSource.ThrowIfError(_native, _native.ExportFree(job));
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => Free();

    IntPtr Handle
    {
        get
        {
            var job = _handle;
            if (job == IntPtr.Zero)
            {
                throw new ObjectDisposedException(nameof(LogcoreExportJob));
            }
            return job;
        }
    }
}
