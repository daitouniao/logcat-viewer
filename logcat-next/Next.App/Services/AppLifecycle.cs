using System.Diagnostics;
using Next.App.Storage;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 宿主进程生命周期维护（design D3/D5/D8/D9）：启动维护进程内至多一次、可被打开流程等待；
/// 退出收尾进程内至多一次且幂等。所有异常在服务内捕获并写诊断日志，绝不向调用方抛出。
/// 一次性状态放在实例上（生产入口持有单例），避免并行测试互相污染。
/// </summary>
public sealed class AppLifecycle
{
    readonly Func<string, MaintainResult> _maintain;
    readonly Action _shutdown;
    readonly Action<string, string, Exception?> _log;

    readonly object _gate = new();
    Task? _maintenance;
    bool _coreLoaded;
    bool _shutdownAttempted;

    /// <summary>生产接线单例（<see cref="Program"/> 装配）；测试各自建实例，不共享状态。</summary>
    public static AppLifecycle? Current { get; set; }

    public AppLifecycle(
        Func<string, MaintainResult>? maintain = null,
        Action? shutdown = null,
        Action<string, string, Exception?>? log = null)
    {
        _maintain = maintain ?? LogcoreMaintenance.Maintain;
        _shutdown = shutdown ?? LogcoreMaintenance.Shutdown;
        _log = log ?? StartupLog.Write;
    }

    /// <summary>本次启动维护的完成任务；从未启动时为已完成任务。</summary>
    public Task Maintenance
    {
        get { lock (_gate) return _maintenance ?? Task.CompletedTask; }
    }

    /// <summary>调度启动维护（进程内至多一次）；后台执行，不阻塞调用方。</summary>
    public void Start(string requestJson)
    {
        ArgumentNullException.ThrowIfNull(requestJson);
        lock (_gate)
        {
            if (_maintenance is not null)
            {
                return;
            }
            _maintenance = Task.Run(() => RunMaintenance(requestJson));
        }
    }

    /// <summary>等待启动维护结束；从未启动时立即完成（design D8：不设上限）。</summary>
    public Task WaitForMaintenanceAsync()
    {
        lock (_gate)
        {
            return _maintenance ?? Task.CompletedTask;
        }
    }

    /// <summary>
    /// 退出收尾（进程内至多一次）：本次运行从未成功装载原生库时跳过且不触发装载。
    /// 失败只写日志，不改变退出结果（design D5/D9）。
    /// </summary>
    public void Shutdown()
    {
        lock (_gate)
        {
            if (_shutdownAttempted)
            {
                return;
            }
            _shutdownAttempted = true;
            if (!_coreLoaded)
            {
                return;
            }
        }
        try
        {
            _shutdown();
        }
        catch (Exception e)
        {
            _log("ERROR", "进程收尾失败", e);
        }
    }

    void RunMaintenance(string requestJson)
    {
        var stopwatch = Stopwatch.StartNew();
        MaintainResult result;
        try
        {
            result = _maintain(requestJson);
        }
        catch (LogcoreUnavailableException e)
        {
            _log("INFO", "启动维护跳过：原生库不可用", e);
            return;
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                _coreLoaded = true;
            }
            _log("ERROR", $"启动维护失败（耗时 {stopwatch.ElapsedMilliseconds} ms）", e);
            return;
        }

        lock (_gate)
        {
            _coreLoaded = true;
        }
        _log("INFO", FormatSummary(result, stopwatch.ElapsedMilliseconds), null);
    }

    static string FormatSummary(MaintainResult result, long elapsedMilliseconds) =>
        $"启动维护 status={result.Status} removedCorrupt={result.RemovedCorrupt}" +
        $" removedTempWrites={result.RemovedTempWrites} removedOrphans={result.RemovedOrphans}" +
        $" skippedInUse={result.SkippedInUse} evicted={result.Evicted} kept={result.Kept}" +
        $" freedBytes={result.FreedBytes} elapsedMs={elapsedMilliseconds}";
}
