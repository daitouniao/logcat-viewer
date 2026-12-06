using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Next.Interop;

namespace Next.App.Services;

/// <summary>采集状态机（design D9）：空闲 / 启动中 / 采集中 / 停止中 / 已提升 / 失败。</summary>
public enum CaptureState
{
    Idle,
    Starting,
    Capturing,
    Stopping,
    Promoted,
    Failed,
}

/// <summary>停止收尾结果：已提升 / 零行回到空闲 / 失败（有采集文件，需复制兜底）/ 失败且无内容可恢复。</summary>
public enum CaptureStopResult
{
    Promoted,
    Empty,
    /// <summary>落盘失败但采集文件存在：宿主复制兜底，保留句柄供重试与另存为。</summary>
    Failed,
    /// <summary>已失败且不存在可恢复的采集文件（典型为启动受理失败）：宿主提示原因并回到未打开。</summary>
    Aborted,
}

/// <summary>停止收尾的产出：结果、行数、采集文件路径与失败原因。</summary>
public sealed record CaptureStopOutcome(
    CaptureStopResult Result,
    ulong Rows,
    string? CapturePath,
    Exception? Error);

/// <summary>
/// 采集核心会话（可注入替身，design D17）：推入、停止、提升、关闭与行数读取。
/// 生产实现包住一个 core 采集句柄；测试用假实现验证控制器状态机与串行化。
/// </summary>
public interface ICaptureSession : IPageFetcher, IDisposable
{
    /// <summary>源描述里的实时行数（采集态可读）。</summary>
    ulong Rows { get; }

    /// <summary>采集临时文件路径（失败兜底复制用）。</summary>
    string? CapturePath { get; }

    /// <summary>真实 core 句柄；替身为 null。</summary>
    LogcoreSource? Source { get; }

    void Feed(IReadOnlyList<byte[]> lines);

    /// <summary>取走当前句柄的事件（未识别类型由解析层忽略）；替身返回空。</summary>
    IReadOnlyList<LogcoreEvent> PollEvents() => [];

    void Stop();

    void Promote();

    void Close();
}

/// <summary>生产会话：plan(Device) → commit，之后按采集状态机推进。</summary>
public sealed class LogcoreCaptureSession : ICaptureSession
{
    readonly LogcoreSource _source;

    LogcoreCaptureSession(LogcoreSource source) => _source = source;

    public static LogcoreCaptureSession Start(string requestJson)
    {
        var source = LogcoreSource.Plan(requestJson);
        try
        {
            source.Commit();
            return new LogcoreCaptureSession(source);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    public ulong Rows
    {
        get
        {
            try { return _source.GetDescriptor().RowCount; }
            catch (LogcoreException) { return 0; }
        }
    }

    public string? CapturePath
    {
        get
        {
            try
            {
                var path = _source.GetDescriptor().SourcePath;
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch (LogcoreException)
            {
                return null;
            }
        }
    }

    public LogcoreSource? Source => _source;

    public LogcorePageRow[] GetPage(long start, int count) => _source.GetPage(start, count);

    public void Feed(IReadOnlyList<byte[]> lines) => _source.Feed(lines);

    public IReadOnlyList<LogcoreEvent> PollEvents() => _source.PollEvents();

    public void Stop() => _source.Stop();

    public void Promote() => _source.Promote();

    public void Close() => _source.Close();

    public void Dispose() => _source.Dispose();
}

/// <summary>
/// 采集控制器（design D2/D4/D9）：统一串行化 <c>feed</c> / <c>stop</c> / <c>promote</c> /
/// <c>close</c>；按约 500 行或 150 ms（先到先发）批量推入；停止时先停取流、推残余、
/// 排空，再原地提升。取流自然结束（掉线）经 <see cref="StreamEnded"/> 通知宿主收尾。
/// </summary>
public sealed class CaptureController : IDisposable
{
    /// <summary>单批推入行数阈值（design D4，与旧壳同口径）。</summary>
    public const int BatchLines = 500;

    /// <summary>批次时间阈值（design D4）。</summary>
    public static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(150);

    readonly IAdbService _adb;
    readonly string _tempDir;
    readonly Func<string, ICaptureSession> _openSession;
    readonly SemaphoreSlim _lifecycle = new(1, 1);
    readonly SemaphoreSlim _feedGate = new(1, 1);
    readonly object _pendingLock = new();
    readonly List<byte[]> _pending = [];
    CancellationTokenSource? _streamCts;
    Task? _streamTask;
    Task? _flushTask;
    ICaptureSession? _session;
    Exception? _feedError;
    int _flushing;

    public CaptureController(IAdbService adb, string tempDir, Func<string, ICaptureSession>? openSession = null)
    {
        _adb = adb;
        _tempDir = tempDir;
        _openSession = openSession ?? LogcoreCaptureSession.Start;
    }

    public CaptureState State { get; private set; } = CaptureState.Idle;

    /// <summary>状态 / 行数变化；回调线程由调用方自行切回 UI。</summary>
    public event Action? Changed;

    /// <summary>取流自然结束（设备掉线或命令退出）；用户主动停止不触发。</summary>
    public event Action? StreamEnded;

    public ulong Rows { get; private set; }

    /// <summary>最近一次事件轮询得到的命中增量 / 命中总数 / 文档总行数。</summary>
    public (ulong MatchedRows, ulong MatchedTotalRows, ulong DocTotalRows) FilterCounts
    {
        get { lock (_pendingLock) { return (_matchedRows, _matchedTotalRows, _docTotalRows); } }
    }

    ulong _matchedRows;
    ulong _matchedTotalRows;
    ulong _docTotalRows;

    /// <summary>
    /// 丢弃当前事件队列并复位计数残留（切换查询前排空旧条件残留事件，design D6）。
    /// 只丢事件不清计数会让旧条件的命中总数在新视图建立后被回写，故两者一并复位。
    /// </summary>
    public void DrainEvents()
    {
        lock (_pendingLock)
        {
            _matchedRows = 0;
            _matchedTotalRows = 0;
            _docTotalRows = 0;
        }
        try { _session?.PollEvents(); } catch (LogcoreException) { /* 排空失败不阻断切换 */ }
    }

    /// <summary>
    /// 应用事件批次：累计实时过滤计数；遇到引擎终止错误时返回可直接呈现的失败原因。
    /// 事件里的原始原因（错误码 + path/osError）保持原文，呈现面只加本地化引导语。
    /// </summary>
    CaptureEngineFailureException? ApplyEvents(IReadOnlyList<LogcoreEvent> events)
    {
        CaptureEngineFailureException? failure = null;
        lock (_pendingLock)
        {
            foreach (var item in events)
            {
                if (item.Type == "filter_appended")
                {
                    _matchedRows = item.MatchedRows ?? 0;
                    _matchedTotalRows = item.MatchedTotalRows ?? _matchedTotalRows;
                    _docTotalRows = item.DocTotalRows ?? _docTotalRows;
                    continue;
                }
                if (item.Type == "error" && failure is null)
                {
                    failure = DescribeEngineError(item);
                }
            }
        }
        return failure;
    }

    /// <summary>引擎错误事件 → 失败原因文本（码名 + path/osError 原文），呈现面不外译系统原因。</summary>
    static CaptureEngineFailureException DescribeEngineError(LogcoreEvent item)
    {
        var code = item.Code ?? LogcoreErrorCodes.Internal;
        var text = new StringBuilder($"logcore {LogcoreErrorCodes.Name(code)}（{code}）");
        if (item.Params is { } parameters)
        {
            if (parameters.TryGetValue("path", out var path) && path.ValueKind == JsonValueKind.String)
            {
                text.Append($"；path={path.GetString()}");
            }
            if (parameters.TryGetValue("osError", out var osError) && osError.TryGetInt32(out var os))
            {
                text.Append($"；osError={os}（{new Win32Exception(os).Message}）");
            }
            if (parameters.TryGetValue("reason", out var reason) && reason.ValueKind == JsonValueKind.String)
            {
                text.Append($"；reason={reason.GetString()}");
            }
        }
        return new CaptureEngineFailureException(text.ToString());
    }

    public string? CapturePath { get; private set; }

    /// <summary>当前会话（提升后由宿主接管时置空）。</summary>
    public ICaptureSession? Session => _session;

    /// <summary>
    /// 启动采集：建 Device 源、开启取流与批次定时刷出。
    /// 受理阶段即失败（如采集文件建不出来）时立即抛出
    /// <see cref="CaptureEngineFailureException"/> 并关闭句柄，不进入采集态——避免「假采集中」。
    /// </summary>
    public async Task StartAsync(string serial, CancellationToken token = default)
    {
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (State is CaptureState.Starting or CaptureState.Capturing or CaptureState.Stopping)
            {
                throw new InvalidOperationException("采集已在进行中");
            }
            ResetPending();
            _feedError = null;
            State = CaptureState.Starting;
            Raise();

            var request = LogcoreCaptureRequest.Build(serial, _tempDir);
            var session = _openSession(request);
            _session = session;
            Rows = session.Rows;
            CapturePath = session.CapturePath;
            if (ApplyEvents(PollEvents(session)) is { } engineFailure)
            {
                // 受理阶段错误（通常是临时目录不可写）：不进入采集态，按失败回到空闲
                throw engineFailure;
            }
            State = CaptureState.Capturing;
            Raise();

            _streamCts = new CancellationTokenSource();
            _streamTask = RunStreamAsync(serial, _streamCts.Token);
            _flushTask = RunFlushLoopAsync(_streamCts.Token);
        }
        catch (OperationCanceledException)
        {
            await CloseCoreAsync().ConfigureAwait(false);
            State = CaptureState.Idle;
            Raise();
            throw;
        }
        catch (Exception error)
        {
            await CloseCoreAsync().ConfigureAwait(false);
            State = CaptureState.Idle;
            Raise();
            // 引擎同步错误补上原始原因；其余（含受理期错误与宿主内部守卫）原样抛出
            if (error is LogcoreException logcore)
            {
                throw new CaptureEngineFailureException(logcore.Message, logcore);
            }
            throw;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    static IReadOnlyList<LogcoreEvent> PollEvents(ICaptureSession session)
    {
        try
        {
            return session.PollEvents();
        }
        catch (LogcoreException)
        {
            return [];   // 事件队列不可读不阻断启动；后续 feed / stop 仍会暴露失败
        }
    }

    /// <summary>
    /// 停止收尾（design D2）：停取流 → 推残余 → 排空 → 原地提升；零行则关闭回到空闲。
    /// 核心失败（落盘失败等）且采集文件存在时返回 <see cref="CaptureStopResult.Failed"/>，由宿主复制兜底；
    /// 采集文件不存在（未产生任何内容）时返回 <see cref="CaptureStopResult.Aborted"/> 并关闭句柄回到空闲，
    /// 宿主据此提示原始原因而不是复制不存在的文件。
    /// </summary>
    public async Task<CaptureStopOutcome> StopAsync(CancellationToken token = default)
    {
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            switch (State)
            {
                case CaptureState.Promoted:
                    return new CaptureStopOutcome(CaptureStopResult.Promoted, Rows, CapturePath, null);
                case CaptureState.Idle:
                    return new CaptureStopOutcome(CaptureStopResult.Empty, 0, null, null);
                case CaptureState.Failed:
                    // 已进入失败态（重复停止等）：按可恢复性收尾，不再尝试提升
                    return await SettleFailureAsync(_feedError).ConfigureAwait(false);
            }

            var session = _session;
            if (session is null)
            {
                State = CaptureState.Idle;
                Raise();
                return new CaptureStopOutcome(CaptureStopResult.Empty, 0, null, null);
            }

            State = CaptureState.Stopping;
            Raise();
            await StopStreamAsync().ConfigureAwait(false);
            await FlushAsync().ConfigureAwait(false);   // 推完残余批次

            try
            {
                if (_feedError is { } feedError)
                {
                    throw feedError;
                }
                session.Stop();
                Rows = session.Rows;
                CapturePath = session.CapturePath ?? CapturePath;
                if (Rows == 0)
                {
                    session.Close();
                    _session = null;
                    State = CaptureState.Idle;
                    Raise();
                    return new CaptureStopOutcome(CaptureStopResult.Empty, 0, CapturePath, null);
                }
                session.Promote();
                Rows = session.Rows;
                State = CaptureState.Promoted;
                Raise();
                return new CaptureStopOutcome(CaptureStopResult.Promoted, Rows, CapturePath, null);
            }
            catch (Exception error)
            {
                _feedError ??= error;
                return await SettleFailureAsync(error).ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// 失败收尾：只有采集文件确实存在时才交回宿主复制兜底（保留句柄供重试/另存为）；
    /// 文件不存在时关闭句柄、回到空闲并返回 <see cref="CaptureStopResult.Aborted"/>。
    /// </summary>
    async Task<CaptureStopOutcome> SettleFailureAsync(Exception? error)
    {
        await StopStreamAsync().ConfigureAwait(false);
        if (_session is { } session)
        {
            Rows = session.Rows;                  // 引擎失败后读行数安全（实现内部吞错返回 0）
            CapturePath = session.CapturePath ?? CapturePath;
        }
        var path = CapturePath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            State = CaptureState.Failed;
            Raise();
            return new CaptureStopOutcome(CaptureStopResult.Failed, Rows, path, error);
        }

        await CloseCoreAsync().ConfigureAwait(false);
        Rows = 0;
        State = CaptureState.Idle;
        Raise();
        return new CaptureStopOutcome(CaptureStopResult.Aborted, 0, path, error);
    }

    /// <summary>接管提升后的 core 句柄（提升来源）；调用后控制器不再负责关闭它。</summary>
    public LogcoreSource? TakePromotedSource()
    {
        if (_session is LogcoreCaptureSession { Source: { } source })
        {
            _session = null;
            return source;
        }
        return null;
    }

    /// <summary>
    /// 丢弃当前采集源并回到空闲（采集中清空日志的第②步）：停取流、关闭句柄、删除采集文件。
    /// 不排空、不提升；取流阶段已有错误时抛错，由宿主按既有掉线收尾保留内容。
    /// </summary>
    public async Task DiscardAsync(CancellationToken token = default)
    {
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_feedError is { } error)
            {
                throw error;
            }
            await CloseCoreAsync().ConfigureAwait(false);
            Rows = 0;
            CapturePath = null;
            State = CaptureState.Idle;
            Raise();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>关闭采集源并回到空闲（失败兜底完成、退出或开始新的文档时调用）。</summary>
    public async Task CloseAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseCoreAsync().ConfigureAwait(false);
            State = CaptureState.Idle;
            Rows = 0;
            Raise();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    async Task CloseCoreAsync()
    {
        await StopStreamAsync().ConfigureAwait(false);
        var session = _session;
        _session = null;
        if (session is null)
        {
            return;
        }
        try { session.Close(); }
        catch (LogcoreException) { }
        session.Dispose();
    }

    async Task StopStreamAsync()
    {
        if (_streamCts is { } cts)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        if (_streamTask is { } stream)
        {
            try { await stream.ConfigureAwait(false); }
            catch (Exception) { }
            _streamTask = null;
        }
        if (_flushTask is { } flush)
        {
            try { await flush.ConfigureAwait(false); }
            catch (Exception) { }
            _flushTask = null;
        }
        if (_streamCts is { } disposed)
        {
            try { disposed.Dispose(); } catch (ObjectDisposedException) { }
            _streamCts = null;
        }
    }

    async Task RunStreamAsync(string serial, CancellationToken token)
    {
        try
        {
            await _adb.StreamLogAsync(serial, line => Enqueue(line), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                _feedError = error;
                StreamEnded?.Invoke();
            }
            return;
        }
        if (!token.IsCancellationRequested)
        {
            StreamEnded?.Invoke();
        }
    }

    async Task RunFlushLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(BatchInterval, token).ConfigureAwait(false);
                await FlushAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    void Enqueue(string line)
    {
        if (_feedError is not null)
        {
            return;   // 已失败：不再积压待推行（失败会在停止收尾统一呈现）
        }
        var text = line.TrimEnd('\r');
        if (text.Length == 0)
        {
            return;   // 空行不推入（design D8）
        }
        var bytes = Encoding.UTF8.GetBytes(text);
        var flush = false;
        lock (_pendingLock)
        {
            _pending.Add(bytes);
            flush = _pending.Count >= BatchLines;
        }
        if (flush)
        {
            _ = FlushAsync();
        }
    }

    /// <summary>把待推批次送入 core；与停止 / 提升通过 feed 门串行。</summary>
    internal async Task FlushAsync()
    {
        if (Interlocked.Exchange(ref _flushing, 1) == 1)
        {
            return;
        }
        try
        {
            while (true)
            {
                if (_feedError is not null)
                {
                    DropPending();   // 已失败：丢弃待推行，停止收尾不再反复撞同一个错
                    return;
                }
                byte[][] batch;
                lock (_pendingLock)
                {
                    if (_pending.Count == 0)
                    {
                        return;
                    }
                    var take = Math.Min(BatchLines, _pending.Count);
                    batch = _pending.GetRange(0, take).ToArray();
                    _pending.RemoveRange(0, take);
                }

                await _feedGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var session = _session;
                    if (session is null)
                    {
                        return;
                    }
                    session.Feed(batch);
                    Rows = session.Rows;
                    // 每批排空事件队列，避免采集期无界积累；终止错误记入失败态，停止时按可恢复性收尾
                    if (ApplyEvents(PollEvents(session)) is { } engineFailure)
                    {
                        _feedError ??= engineFailure;
                    }
                }
                finally
                {
                    _feedGate.Release();
                }
                Raise();
            }
        }
        catch (Exception error)
        {
            _feedError ??= error is LogcoreException logcore
                ? new CaptureEngineFailureException(logcore.Message, logcore)
                : error;
            DropPending();
        }
        finally
        {
            Interlocked.Exchange(ref _flushing, 0);
        }
    }

    /// <summary>丢弃待推行（失败后不再积压，避免停止收尾推残余时重复失败）。</summary>
    void DropPending()
    {
        lock (_pendingLock)
        {
            _pending.Clear();
        }
    }

    void ResetPending()
    {
        lock (_pendingLock)
        {
            _pending.Clear();
            _matchedRows = 0;
            _matchedTotalRows = 0;
            _docTotalRows = 0;
        }
    }

    void Raise() => Changed?.Invoke();

    public void Dispose()
    {
        try
        {
            CloseAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // 收尾尽力而为
        }
        _lifecycle.Dispose();
        _feedGate.Dispose();
    }
}

/// <summary>
/// 失败兜底（design D3）：把已落盘的采集文件复制到系统临时目录的会话副本；
/// 副本归属宿主，关闭或退出时删除。
/// </summary>
public static class CaptureFallback
{
    /// <summary>复制采集文件到 <paramref name="tempRoot"/> 下的唯一副本，返回副本完整路径。</summary>
    public static string CopyToTemp(string capturePath, string tempRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capturePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempRoot);
        Directory.CreateDirectory(tempRoot);
        var name = $"capture-recover-{DateTime.Now:yyyyMMdd_HHmmss}-{Guid.NewGuid():N}.log";
        var target = Path.Combine(tempRoot, name);
        File.Copy(capturePath, target, overwrite: false);
        return target;
    }

    /// <summary>删除本宿主创建的副本；失败静默（退出清理尽力而为）。</summary>
    public static void DeleteCopy(string? copyPath)
    {
        if (string.IsNullOrWhiteSpace(copyPath))
        {
            return;
        }
        try { File.Delete(copyPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
