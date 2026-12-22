using System.Runtime.InteropServices;

namespace Next.Interop;

/// <summary>
/// logcore.dll 的装载与导出表。dll 探测顺序：环境变量 → 应用目录 → 开发树回退
/// （向上 8 层找 logcore/target/&lt;配置&gt;/logcore.dll）；导出按名解析，缺失即明确报错。
/// </summary>
public static class LogcoreLibrary
{
    const string LibraryName = "logcore.dll";

    // C ABI 签名（谁分配谁释放：core 分配的字符串经 FreeString 释放，页缓冲经 FreePage 释放）
    public delegate int PlanFn(IntPtr request, out IntPtr handle, out IntPtr planJson);
    public delegate int CommitEntryFn(IntPtr handle, IntPtr entry);
    public delegate int HandleFn(IntPtr handle);
    public delegate int FeedFn(IntPtr handle, IntPtr lines, UIntPtr count);
    public delegate int JsonOutFn(IntPtr handle, out IntPtr json);
    public delegate int RowCountFn(IntPtr handle, out ulong rows);
    public delegate int PageFn(IntPtr handle, long start, long count, out IntPtr buffer, out UIntPtr length);
    public delegate int MarkFn(IntPtr handle, uint row);
    public delegate int MarkCountFn(IntPtr handle, out ulong count);
    public delegate int MarkStepFn(IntPtr handle, long anchor, out long row);
    public delegate int MarkBitsFn(
        IntPtr handle,
        long start,
        long count,
        IntPtr output,
        UIntPtr cap,
        out UIntPtr written);
    public delegate int OpenQueryFn(IntPtr handle, IntPtr filterJson, out IntPtr query);
    public delegate int QueryRowCountFn(IntPtr query, out ulong rows);
    public delegate int QueryResolveFn(IntPtr query, long docRow, out long resolvedDocRow);
    public delegate int QueryPageFn(IntPtr query, long start, long count, out IntPtr buffer, out UIntPtr length);
    public delegate int QueryJsonFn(IntPtr query, IntPtr request, out IntPtr json);
    public delegate int FreeQueryFn(IntPtr query);
    public delegate int QueryExportFn(IntPtr query, IntPtr path, int overwrite, out IntPtr job);
    public delegate int QueryExportOptionsFn(IntPtr query, IntPtr request, out IntPtr job);
    public delegate int ExportPollEventsFn(IntPtr job, out IntPtr json);
    public delegate int ExportCancelFn(IntPtr job);
    public delegate int ExportFreeFn(IntPtr job);
    public delegate int DirScanBeginFn(IntPtr path, out IntPtr job);
    public delegate int AbiInfoFn(out IntPtr json);
    public delegate int ContextFn(
        IntPtr handle,
        long anchor,
        long before,
        long after,
        out IntPtr buffer,
        out UIntPtr length);
    public delegate void FreePageFn(IntPtr buffer, UIntPtr length);
    public delegate void FreeStringFn(IntPtr text);
    public delegate int TakeErrorFn(out IntPtr json);
    public delegate int MaintainFn(IntPtr request, out IntPtr json);
    public delegate int ShutdownFn();

    static readonly object Gate = new();
    static Exports? _cache;
    static string? _explicitPath;

    public static string? LoadedPath
    {
        get { lock (Gate) return _cache?.Path; }
    }

    /// <summary>显式指定 dll 路径（部署与测试接线）；路径不存在立即抛明确错误。</summary>
    public static void UseLibrary(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new LogcoreUnavailableException(MissingMessage(full), full, LogcoreMissingReason.NotFound);
        }
        lock (Gate)
        {
            if (!string.Equals(_cache?.Path, full, StringComparison.OrdinalIgnoreCase))
            {
                _cache?.Dispose();
                _cache = null;
            }
            _explicitPath = full;
        }
    }

    public static Exports Load()
    {
        lock (Gate)
        {
            if (_cache != null)
            {
                return _cache;
            }
            var path = _explicitPath ?? ResolveDefault();
            if (!File.Exists(path))
            {
                throw new LogcoreUnavailableException(MissingMessage(path), path, LogcoreMissingReason.NotFound);
            }
            try
            {
                _cache = new Exports(path);
            }
            catch (BadImageFormatException e)
            {
                throw new LogcoreUnavailableException($"logcore 原生库不是有效的 x64 DLL：{path}（{e.Message}）", path, LogcoreMissingReason.InvalidFormat);
            }
            catch (DllNotFoundException e)
            {
                throw new LogcoreUnavailableException($"logcore 原生库依赖缺失，无法装载：{path}（{e.Message}）", path, LogcoreMissingReason.DependencyMissing);
            }
            return _cache;
        }
    }

    static string ResolveDefault()
    {
        var env = Environment.GetEnvironmentVariable("LOGCORE_DLL");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Path.GetFullPath(env);
        }

        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, LibraryName);
        if (File.Exists(direct))
        {
            return direct;
        }

        var nested = Path.Combine(baseDir, "logcore", LibraryName);
        if (File.Exists(nested))
        {
            return nested;
        }

        // 开发树：输出在仓库内，向上找 cargo 产物，免去手工拷贝 dll。
        var dir = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && dir != null; depth++, dir = dir.Parent)
        {
            foreach (var cfg in new[] { "debug", "release" })
            {
                var candidate = Path.Combine(dir.FullName, "logcore", "target", cfg, LibraryName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return direct;
    }

    static string MissingMessage(string path) =>
        $"找不到 logcore 原生库：{path}。请先执行 cargo build" +
        $"（产物位于 logcore/target/<配置>/logcore.dll），或设置环境变量 LOGCORE_DLL 指向该文件。";
}

/// <summary>原生库缺失原因类别（呈现面用）：宿主按键取本地化文案，详情进诊断日志。</summary>
public enum LogcoreMissingReason
{
    /// <summary>探测路径下没有原生库。</summary>
    NotFound,

    /// <summary>文件存在但不是有效的 x64 DLL。</summary>
    InvalidFormat,

    /// <summary>原生库依赖缺失，无法装载。</summary>
    DependencyMissing,

    /// <summary>必需导出缺失，原生库与绑定层版本不匹配。</summary>
    ExportMismatch,
}

/// <summary>
/// 原生库缺失或导出不完整时抛出；消息含探测路径与缺失导出名（供诊断日志），
/// 呈现面使用 <see cref="ProbePath"/> 与 <see cref="Reason"/>，不直接呈现消息原文。
/// </summary>
public sealed class LogcoreUnavailableException : Exception
{
    public LogcoreUnavailableException(string message, string probePath, LogcoreMissingReason reason)
        : base(message)
    {
        ProbePath = probePath;
        Reason = reason;
    }

    /// <summary>探测的原生库路径（用户数据，可作呈现参数）。</summary>
    public string ProbePath { get; }

    /// <summary>缺失原因类别。</summary>
    public LogcoreMissingReason Reason { get; }
}

/// <summary>进程级导出表。任一必需导出缺失即抛 <see cref="LogcoreUnavailableException"/>。</summary>
public sealed class Exports : IDisposable
{
    readonly IntPtr _library;

    public string Path { get; }

    public LogcoreLibrary.PlanFn Plan { get; }
    public LogcoreLibrary.HandleFn Commit { get; }
    public LogcoreLibrary.FeedFn Feed { get; }
    public LogcoreLibrary.HandleFn Stop { get; }
    public LogcoreLibrary.HandleFn Promote { get; }
    public LogcoreLibrary.HandleFn Close { get; }
    public LogcoreLibrary.JsonOutFn PollEvents { get; }
    public LogcoreLibrary.JsonOutFn GetProgress { get; }
    public LogcoreLibrary.JsonOutFn GetDescriptor { get; }
    public LogcoreLibrary.RowCountFn RowCount { get; }
    public LogcoreLibrary.PageFn Page { get; }
    public LogcoreLibrary.MarkFn Mark { get; }
    public LogcoreLibrary.MarkFn Unmark { get; }
    public LogcoreLibrary.HandleFn ClearMarks { get; }
    public LogcoreLibrary.MarkCountFn MarkCount { get; }
    public LogcoreLibrary.MarkStepFn NextMark { get; }
    public LogcoreLibrary.MarkStepFn PrevMark { get; }
    public LogcoreLibrary.MarkBitsFn MarkBits { get; }
    public LogcoreLibrary.OpenQueryFn OpenQuery { get; }
    public LogcoreLibrary.QueryRowCountFn QueryRowCount { get; }
    public LogcoreLibrary.QueryResolveFn QueryResolve { get; }
    public LogcoreLibrary.QueryPageFn QueryPage { get; }
    public LogcoreLibrary.QueryPageFn QueryPageBackward { get; }
    public LogcoreLibrary.QueryJsonFn QueryAggregate { get; }
    public LogcoreLibrary.QueryJsonFn QueryCrashes { get; }
    public LogcoreLibrary.FreeQueryFn FreeQuery { get; }
    public LogcoreLibrary.QueryExportFn QueryExport { get; }
    public LogcoreLibrary.ExportPollEventsFn ExportPollEvents { get; }
    public LogcoreLibrary.ExportCancelFn ExportCancel { get; }
    public LogcoreLibrary.ExportFreeFn ExportFree { get; }

    /// <summary>
    /// 带选项导出导出（design D2）：按可选方式解析，旧引擎缺失时为 null，
    /// 不影响旧导出路径。<see cref="SupportsExportFormats"/> 为能力判定入口。
    /// </summary>
    public LogcoreLibrary.QueryExportOptionsFn? QueryExportWithOptions { get; }

    /// <summary>引擎是否声明 exportFormats 能力（新导出符号存在即视为支持）。</summary>
    public bool SupportsExportFormats => QueryExportWithOptions is not null;
    public LogcoreLibrary.FreePageFn FreePage { get; }

    /// <summary>ABI 自省（可选导出）：旧引擎缺符号时为 null，能力按未知处理（design D1）。</summary>
    public LogcoreLibrary.AbiInfoFn? AbiInfo { get; }

    /// <summary>entry 选择提交（可选导出，压缩 change）：旧引擎缺符号时为 null。</summary>
    public LogcoreLibrary.CommitEntryFn? CommitEntry { get; }

    /// <summary>容器列举扫描发起（可选导出，压缩 change）：旧引擎缺符号时为 null。</summary>
    public LogcoreLibrary.HandleFn? BeginEntryScan { get; }

    /// <summary>扫描事件轮询（可选导出，压缩 change）：旧引擎缺符号时为 null。</summary>
    public LogcoreLibrary.JsonOutFn? PollScanEvents { get; }

    /// <summary>目录扫描发起（可选导出，dir-timeline）：旧引擎缺符号时为 null。</summary>
    public LogcoreLibrary.DirScanBeginFn? BeginDirScan { get; }

    /// <summary>目录扫描事件轮询（可选导出，dir-timeline）：旧引擎缺符号时为 null。</summary>
    public LogcoreLibrary.JsonOutFn? PollDirScanEvents { get; }

    /// <summary>目录扫描取消（可选导出，dir-timeline）：置位即返，终态由工作线程上报。</summary>
    public LogcoreLibrary.HandleFn? CancelDirScan { get; }

    /// <summary>目录扫描作业释放（可选导出，dir-timeline）：释放即取消并等待扫描线程结束。</summary>
    public LogcoreLibrary.HandleFn? FreeDirScan { get; }

    /// <summary>引擎是否四件目录扫描导出齐备（能力判定入口）。</summary>
    public bool SupportsDirScan =>
        BeginDirScan is not null
        && PollDirScanEvents is not null
        && CancelDirScan is not null
        && FreeDirScan is not null;

    /// <summary>上下文窗口（可选导出）：旧引擎缺符号时为 null，上下文按不可用处理（design D1）。</summary>
    public LogcoreLibrary.ContextFn? Context { get; }

    public LogcoreLibrary.HandleFn FreeHandle { get; }
    public LogcoreLibrary.FreeStringFn FreeString { get; }
    public LogcoreLibrary.TakeErrorFn TakeLastError { get; }
    public LogcoreLibrary.MaintainFn StartupMaintain { get; }
    public LogcoreLibrary.ShutdownFn Shutdown { get; }

    public Exports(string path)
    {
        Path = path;
        _library = NativeLibrary.Load(path);
        try
        {
            Plan = Bind<LogcoreLibrary.PlanFn>("logcore_plan");
            Commit = Bind<LogcoreLibrary.HandleFn>("logcore_commit");
            Feed = Bind<LogcoreLibrary.FeedFn>("logcore_feed");
            Stop = Bind<LogcoreLibrary.HandleFn>("logcore_stop");
            Promote = Bind<LogcoreLibrary.HandleFn>("logcore_promote");
            Close = Bind<LogcoreLibrary.HandleFn>("logcore_close");
            PollEvents = Bind<LogcoreLibrary.JsonOutFn>("logcore_poll_events");
            GetProgress = Bind<LogcoreLibrary.JsonOutFn>("logcore_get_progress");
            GetDescriptor = Bind<LogcoreLibrary.JsonOutFn>("logcore_get_descriptor");
            RowCount = Bind<LogcoreLibrary.RowCountFn>("logcore_row_count");
            Page = Bind<LogcoreLibrary.PageFn>("logcore_page");
            Mark = Bind<LogcoreLibrary.MarkFn>("logcore_mark");
            Unmark = Bind<LogcoreLibrary.MarkFn>("logcore_unmark");
            ClearMarks = Bind<LogcoreLibrary.HandleFn>("logcore_clear_marks");
            MarkCount = Bind<LogcoreLibrary.MarkCountFn>("logcore_mark_count");
            NextMark = Bind<LogcoreLibrary.MarkStepFn>("logcore_next_mark");
            PrevMark = Bind<LogcoreLibrary.MarkStepFn>("logcore_prev_mark");
            MarkBits = Bind<LogcoreLibrary.MarkBitsFn>("logcore_mark_bits");
            OpenQuery = Bind<LogcoreLibrary.OpenQueryFn>("logcore_open_query");
            QueryRowCount = Bind<LogcoreLibrary.QueryRowCountFn>("logcore_query_row_count");
            QueryResolve = Bind<LogcoreLibrary.QueryResolveFn>("logcore_query_resolve");
            QueryPage = Bind<LogcoreLibrary.QueryPageFn>("logcore_query_page");
            QueryPageBackward = Bind<LogcoreLibrary.QueryPageFn>("logcore_query_page_backward");
            QueryAggregate = Bind<LogcoreLibrary.QueryJsonFn>("logcore_query_aggregate");
            QueryCrashes = Bind<LogcoreLibrary.QueryJsonFn>("logcore_query_crashes");
            FreeQuery = Bind<LogcoreLibrary.FreeQueryFn>("logcore_free_query");
            QueryExport = Bind<LogcoreLibrary.QueryExportFn>("logcore_query_export");
            QueryExportWithOptions = TryBind<LogcoreLibrary.QueryExportOptionsFn>("logcore_query_export_with_options");
            ExportPollEvents = Bind<LogcoreLibrary.ExportPollEventsFn>("logcore_export_poll_events");
            ExportCancel = Bind<LogcoreLibrary.ExportCancelFn>("logcore_export_cancel");
            ExportFree = Bind<LogcoreLibrary.ExportFreeFn>("logcore_export_free");
            FreePage = Bind<LogcoreLibrary.FreePageFn>("logcore_free_page");
            AbiInfo = TryBind<LogcoreLibrary.AbiInfoFn>("logcore_abi_info");
            CommitEntry = TryBind<LogcoreLibrary.CommitEntryFn>("logcore_commit_entry");
            BeginEntryScan = TryBind<LogcoreLibrary.HandleFn>("logcore_begin_entry_scan");
            PollScanEvents = TryBind<LogcoreLibrary.JsonOutFn>("logcore_poll_scan_events");
            BeginDirScan = TryBind<LogcoreLibrary.DirScanBeginFn>("logcore_begin_dir_scan");
            PollDirScanEvents = TryBind<LogcoreLibrary.JsonOutFn>("logcore_poll_dir_scan_events");
            CancelDirScan = TryBind<LogcoreLibrary.HandleFn>("logcore_cancel_dir_scan");
            FreeDirScan = TryBind<LogcoreLibrary.HandleFn>("logcore_free_dir_scan");
            Context = TryBind<LogcoreLibrary.ContextFn>("logcore_context");
            FreeHandle = Bind<LogcoreLibrary.HandleFn>("logcore_free_handle");
            FreeString = Bind<LogcoreLibrary.FreeStringFn>("logcore_free_string");
            TakeLastError = Bind<LogcoreLibrary.TakeErrorFn>("logcore_take_last_error");
            StartupMaintain = Bind<LogcoreLibrary.MaintainFn>("logcore_startup_maintain");
            Shutdown = Bind<LogcoreLibrary.ShutdownFn>("logcore_shutdown");
        }
        catch (EntryPointNotFoundException e)
        {
            NativeLibrary.Free(_library);
            throw new LogcoreUnavailableException($"logcore.dll 缺少必需导出，原生库与绑定层版本不匹配：{e.Message}", path, LogcoreMissingReason.ExportMismatch);
        }
        catch
        {
            NativeLibrary.Free(_library);
            throw;
        }
    }

    T Bind<T>(string name) where T : Delegate
    {
        try
        {
            return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));
        }
        catch (EntryPointNotFoundException e)
        {
            throw new EntryPointNotFoundException($"导出 {name} 缺失：{e.Message}");
        }
    }

    /// <summary>可选导出按名解析：缺符号返回 null 而不抛（design D1）。</summary>
    T? TryBind<T>(string name) where T : Delegate
    {
        try
        {
            return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));
        }
        catch (EntryPointNotFoundException)
        {
            return default;
        }
    }

    public void Dispose() => NativeLibrary.Free(_library);
}

/// <summary>取走 core 分配的 UTF-8 JSON 字符串并释放。</summary>
public static class LogcoreJson
{
    public static string Take(Exports exports, IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
        {
            return "null";
        }
        try
        {
            return Marshal.PtrToStringUTF8(ptr) ?? "null";
        }
        finally
        {
            exports.FreeString(ptr);
        }
    }
}
