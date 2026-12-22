using System.Runtime.InteropServices;
using System.Text.Json;

namespace Next.Interop;

/// <summary>
/// 目录扫描作业句柄（dir-timeline tasks 2.1）：发起即返、事件轮询、异步取消；
/// 释放同步等待扫描线程结束。同一作业上的轮询 / 取消 / 释放按宿主串行调用，
/// 门只防误入并发。扫描不装载文件、不建源句柄、不写盘。
/// </summary>
public sealed class LogcoreDirScan : IDirScanSession
{
    readonly Exports _native;
    readonly SemaphoreSlim _gate = new(1, 1);
    IntPtr _handle;

    LogcoreDirScan(Exports native, IntPtr handle)
    {
        _native = native;
        _handle = handle;
    }

    /// <summary>
    /// 发起目录扫描：入参为目录路径。根目录不可读等失败经终态 error 事件上报，不在此抛出；
    /// 引擎四件目录扫描导出不齐时抛 <see cref="NotSupportedException"/>（能力守卫前置判定）。
    /// </summary>
    public static LogcoreDirScan Begin(string rootPath)
    {
        var native = LogcoreLibrary.Load();
        if (!native.SupportsDirScan)
        {
            throw new NotSupportedException("目录扫描导出缺失：logcore_begin_dir_scan / logcore_poll_dir_scan_events / logcore_cancel_dir_scan / logcore_free_dir_scan");
        }
        var text = Marshal.StringToCoTaskMemUTF8(rootPath);
        try
        {
            var code = native.BeginDirScan!(text, out var job);
            LogcoreSource.ThrowIfError(native, code);
            return new LogcoreDirScan(native, job);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>一次取走全部待处理事件；空数组表示暂无事件。</summary>
    public IReadOnlyList<LogcoreDirEvent> PollEvents()
    {
        _gate.Wait();
        try
        {
            var code = _native.PollDirScanEvents!(Handle, out var ptr);
            var json = LogcoreJson.Take(_native, ptr);
            LogcoreSource.ThrowIfError(_native, code);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(LogcoreDirEvent.Parse).ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>从一批已取事件中取终态；未出现终态返回 null。</summary>
    public static LogcoreDirEvent? TerminalOf(IReadOnlyList<LogcoreDirEvent> events)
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

    /// <summary>取消为异步：置位即返回，扫描线程在下一个检查点停止并上报终态。</summary>
    public void Cancel()
    {
        _gate.Wait();
        try
        {
            LogcoreSource.ThrowIfError(_native, _native.CancelDirScan!(Handle));
        }
        finally { _gate.Release(); }
    }

    /// <summary>释放作业句柄：幂等；阻塞至扫描线程结束，之后不再上报。</summary>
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
            LogcoreSource.ThrowIfError(_native, _native.FreeDirScan!(job));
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
                throw new ObjectDisposedException(nameof(LogcoreDirScan));
            }
            return job;
        }
    }
}
