using System.Diagnostics;
using Next.App.Localization;
using Next.Interop;

namespace Next.App.Services;

/// <summary>过滤申请结果：套用 / 清除 / 无需变化 / 进行中。</summary>
public enum FilterAction
{
    Applied,
    Cleared,
    Unchanged,
    Busy,
}

/// <summary>
/// 过滤状态机（design D6/D8/D9/D11）：关键词归一化、后台开启查询、命中视图替换、
/// 计数与耗时、失败保持原视图、代次守卫。视图滚动由调用方按 <see cref="ConsumeScrollRow"/> 执行。
/// 所有公开成员在 UI 线程调用；查询开启与释放不阻塞 UI 线程。
/// </summary>
public sealed class FilterController
{
    readonly LocalizationService _loc;
    readonly Func<string, IQueryPageSource> _openQuery;
    long _version;
    long _appliedAnchorDocRow;
    long? _pendingScroll;
    bool _appliedMarkedOnly;

    public FilterController(LocalizationService localization, Func<string, IQueryPageSource> openQuery)
    {
        _loc = localization;
        _openQuery = openQuery;
    }

    /// <summary>状态变化（输入、进行中、视图、计数、错误）；回调在 UI 线程。</summary>
    public event Action? Changed;

    /// <summary>输入框原文：生效后不回写，只有清除 / 重置会清空。</summary>
    public string Input { get; set; } = "";

    public bool IsActive { get; private set; }

    /// <summary>「仅看标记」开关状态：与正文关键词按 AND 组合（design D6）。</summary>
    public bool MarkedOnly { get; set; }

    public bool IsFiltering { get; private set; }

    public ulong HitCount { get; private set; }

    public TimeSpan? Elapsed { get; private set; }

    public IReadOnlyList<string> ActiveKeywords { get; private set; } = [];

    public IViewRowSource? View { get; private set; }

    /// <summary>失败原因键（未识别错误码为 null，表示走通用文案）。</summary>
    public string? ErrorReasonKey { get; private set; }

    public bool HasError { get; private set; }

    /// <summary>套用本次过滤时的锚点文档行号（空命中时清除回到这里）。</summary>
    public long AppliedAnchorDocRow => _appliedAnchorDocRow;

    /// <summary>取走待执行的滚动目标（视图行号），取后清空。</summary>
    public long? ConsumeScrollRow()
    {
        var row = _pendingScroll;
        _pendingScroll = null;
        return row;
    }

    /// <summary>回车生效：归一化 → 校验 → 后台开启查询 → 替换命中视图。</summary>
    public async Task<FilterAction> ApplyAsync(long anchorDocRow, ulong docRows)
    {
        if (IsFiltering)
        {
            return FilterAction.Busy;
        }
        var normalized = FilterKeywords.Normalize(Input);
        if (normalized.ErrorKey is not null)
        {
            SetError(normalized.ErrorKey);
            return FilterAction.Unchanged;
        }
        if (normalized.Values.Count == 0 && !MarkedOnly)
        {
            return Clear(visibleFirstDocRow: null);
        }
        if (IsActive && MarkedOnly == _appliedMarkedOnly
            && FilterKeywords.SameValues(normalized.Values, ActiveKeywords))
        {
            ClearError();
            return FilterAction.Unchanged;
        }

        var payload = FilterKeywords.BuildPayload(normalized.Values, MarkedOnly);
        var version = _version;
        IsFiltering = true;
        ClearError(raise: false);
        RaiseChanged();

        try
        {
            var opened = await Task.Run(() => OpenQuery(payload, anchorDocRow)).ConfigureAwait(true);
            if (version != _version)
            {
                // 装载新文件等已顶替本次请求：丢弃晚到结果（design D6）
                (opened.Query as IDisposable)?.Dispose();
                return FilterAction.Busy;
            }

            var retired = View;
            View = new FilterPageProvider(opened.Query, opened.Hits, (long)docRows);
            if (retired is IDisposable disposable)
            {
                _ = Task.Run(disposable.Dispose);
            }
            IsActive = true;
            HitCount = opened.Hits;
            Elapsed = opened.Elapsed;
            ActiveKeywords = normalized.Values;
            _appliedMarkedOnly = MarkedOnly;
            _appliedAnchorDocRow = anchorDocRow;
            _pendingScroll = opened.AnchorPage?.FirstOrd ?? 0;
            IsFiltering = false;
            RaiseChanged();
            return FilterAction.Applied;
        }
        catch (Exception error)
        {
            if (version == _version)
            {
                IsFiltering = false;
                SetError(MapErrorKey(error));
            }
            return version == _version ? FilterAction.Unchanged : FilterAction.Busy;
        }
    }

    /// <summary>清除过滤并恢复全量视图；进行中不生效。</summary>
    public FilterAction Clear(long? visibleFirstDocRow)
    {
        if (IsFiltering)
        {
            return FilterAction.Busy;
        }
        if (!IsActive && Input.Length == 0 && !MarkedOnly)
        {
            return FilterAction.Unchanged;
        }

        Input = "";
        MarkedOnly = false;
        _appliedMarkedOnly = false;
        var retired = View;
        View = null;
        if (retired is IDisposable disposable)
        {
            _ = Task.Run(disposable.Dispose);
        }
        IsActive = false;
        HitCount = 0;
        Elapsed = null;
        ActiveKeywords = [];
        ClearError(raise: false);
        _pendingScroll = visibleFirstDocRow ?? _appliedAnchorDocRow;
        _version++;
        RaiseChanged();
        return FilterAction.Cleared;
    }

    /// <summary>装载新文件：丢弃查询与视图、清空输入与计数，晚到的旧结果按代次丢弃。</summary>
    public void Reset()
    {
        _version++;
        IsFiltering = false;
        IsActive = false;
        MarkedOnly = false;
        _appliedMarkedOnly = false;
        Input = "";
        HitCount = 0;
        Elapsed = null;
        ActiveKeywords = [];
        _appliedAnchorDocRow = 0;
        _pendingScroll = null;
        ClearError(raise: false);
        var retired = View;
        View = null;
        if (retired is IDisposable disposable)
        {
            _ = Task.Run(disposable.Dispose);
        }
        RaiseChanged();
    }

    /// <summary>开启查询：仅计时 open_query，随后取结果数与锚点命中页（design D11）。</summary>
    (IQueryPageSource Query, TimeSpan Elapsed, ulong Hits, LogcorePage? AnchorPage) OpenQuery(
        string payload,
        long anchorDocRow)
    {
        IQueryPageSource? query = null;
        try
        {
            var stopwatch = Stopwatch.StartNew();
            query = _openQuery(payload);
            stopwatch.Stop();
            var elapsed = stopwatch.Elapsed;
            var hits = query.RowCount;
            LogcorePage? anchorPage = null;
            if (hits > 0 && query.Resolve(anchorDocRow) is { } resolved)
            {
                anchorPage = query.GetPage(resolved, 1);
            }
            return (query, elapsed, hits, anchorPage);
        }
        catch
        {
            (query as IDisposable)?.Dispose();
            throw;
        }
    }

    void SetError(string? reasonKey)
    {
        HasError = true;
        ErrorReasonKey = reasonKey;
        RaiseChanged();
    }

    void ClearError(bool raise = true)
    {
        if (!HasError && ErrorReasonKey is null)
        {
            return;
        }
        HasError = false;
        ErrorReasonKey = null;
        if (raise)
        {
            RaiseChanged();
        }
    }

    /// <summary>错误码映射为本地化原因键；未识别回退通用文案（design D8）。</summary>
    string? MapErrorKey(Exception error)
    {
        if (error is LogcoreException core)
        {
            var key = "Error.Filter." + core.CodeName;
            return _loc.Find(key) is null ? null : key;
        }
        return null;
    }

    void RaiseChanged() => Changed?.Invoke();
}
