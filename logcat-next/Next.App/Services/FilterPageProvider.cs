using Avalonia.Threading;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 命中视图供给（design D3/D4）：视图行号 = 结果集序号 <c>ord</c>；页按页头首行 ord 缓存，
/// 页内序号由页头推导。向下按上一页末行的文档行号续取、向上按本页首行的文档行号回取；
/// 没有可用的枢轴页时用「文档行号二分 + 单行取页」定位，跳转合并为单在途、后来的目标覆盖先前目标。
/// 取页失败记入失败集且不重复请求；空结果集总行数为零。
/// </summary>
public sealed class FilterPageProvider : IViewRowSource, IDisposable
{
    readonly IQueryPageSource _query;
    ulong _hitCount;
    long _docRows;
    readonly object _lock = new();
    readonly List<CachedPage> _pages = [];                 // 按 FirstOrd 升序
    readonly HashSet<long> _forwardInflight = [];
    readonly HashSet<long> _backwardInflight = [];
    readonly HashSet<long> _forwardTerminal = [];          // 失败或已无更多命中
    readonly HashSet<long> _backwardTerminal = [];
    readonly HashSet<long> _jumpInflight = [];
    readonly HashSet<long> _jumpFailed = [];
    long? _pendingJump;

    public FilterPageProvider(IQueryPageSource query, ulong hitCount, long docRows)
    {
        _query = query;
        _hitCount = hitCount;
        _docRows = docRows;
    }

    public event Action? Changed;

    public ulong TotalRows
    {
        get { lock (_lock) { return _hitCount; } }
    }

    /// <summary>当前文档总行数（采集期随发布增长，用于任意位置跳转的二分上界）。</summary>
    public long DocRows
    {
        get { lock (_lock) { return _docRows; } }
    }

    /// <summary>
    /// 命中数 / 文档行数增长通知（design D4）：结果集只追加，已有缓存页保持有效；
    /// 命中增长时清除前向终止，允许继续在旧尾部之后取页。
    /// </summary>
    public void UpdateCounts(ulong hitCount, ulong docTotalRows)
    {
        lock (_lock)
        {
            if (hitCount > _hitCount)
            {
                _forwardTerminal.Clear();
                // 结果集只追加：命中数只增不减，晚到的旧条件计数不得回退视图行数（design D6）
                _hitCount = hitCount;
            }
            // 文档行数同样只增不减：采集态晚到的旧条件计数可能带 0 或更小值，
            // 回退会让跳转二分上界失效（LocatePageAsync 直接返回 null 并永久记失败），表现为列表长期空白。
            if (docTotalRows > 0)
            {
                var rows = docTotalRows > long.MaxValue ? long.MaxValue : (long)docTotalRows;
                if (rows > _docRows)
                {
                    _docRows = rows;
                }
            }
        }
        NotifyChanged();
    }

    public bool HasFailedPages
    {
        get
        {
            lock (_lock)
            {
                return _forwardTerminal.Count > 0 || _backwardTerminal.Count > 0 || _jumpFailed.Count > 0;
            }
        }
    }

    /// <summary>文档行号 → 结果集视图行号（崩溃条目定位用）；委托底层查询的最近命中解析。</summary>
    public long? ResolveDocRow(long docRow) => _query.Resolve(docRow);

    /// <summary>该文档行是否属于命中集（采集期「仅看标记」交集判定用，本 change D5）。</summary>
    public bool IsHitRow(long docRow) =>
        docRow >= 0 && _query.Resolve(docRow) == docRow;

    /// <summary>按文档行号取该命中行的行记录；该行不在命中集时返回 null（本 change D5）。</summary>
    public LogcorePageRow? TryGetHitRow(long docRow)
    {
        if (!IsHitRow(docRow))
        {
            return null;
        }
        var page = _query.GetPage(docRow, 1);
        return page.Rows.Length > 0 && page.Rows[0].Ord == docRow ? page.Rows[0] : null;
    }

    public LogcorePageRow? TryGetRow(long index)
    {
        if (index < 0 || (ulong)index >= _hitCount)
        {
            return null;
        }
        lock (_lock)
        {
            if (TryFindPageLocked(index, out var page))
            {
                return page.Rows[(int)(index - page.FirstOrd)];
            }
        }
        Schedule(index);
        return null;
    }

    public LogcorePageRow? TryGetCachedRow(long index)
    {
        if (index < 0 || (ulong)index >= _hitCount)
        {
            return null;
        }
        lock (_lock)
        {
            return TryFindPageLocked(index, out var page) ? page.Rows[(int)(index - page.FirstOrd)] : null;
        }
    }

    public void Prefetch(long start, int count)
    {
        if (count <= 0 || start < 0 || (ulong)start >= _hitCount)
        {
            return;
        }
        var last = Math.Min(start + count - 1, (long)_hitCount - 1);
        // 同一未知区间的多次调用共享一个在途请求，逐个探测不会放大取页次数
        for (var ord = start; ord <= last; ord++)
        {
            _ = TryGetRow(ord);
        }
    }

    /// <summary>
    /// 区间取行（复制用）：从起始 ord 起逐页取满，任一页失败返回 null（不产出缺行结果）。
    /// 不依赖滚动缓存的就绪程度，直接按 ord 定位取页。
    /// </summary>
    public async Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
    {
        if (count <= 0)
        {
            return [];
        }
        var begin = Math.Max(0, start);
        var end = Math.Min(start + count, (long)_hitCount);
        if (end <= begin)
        {
            return [];
        }
        var rows = new List<LogcorePageRow>((int)Math.Min(end - begin, 1 << 20));
        var target = begin;
        while (target < end)
        {
            var page = await GetPageAtOrdAsync(target).ConfigureAwait(true);
            if (page is null || page.Rows.Length == 0)
            {
                return null;
            }
            var from = (int)(target - page.FirstOrd);
            if (from < 0)
            {
                return null;
            }
            for (var i = from; i < page.Rows.Length && rows.Count < end - begin; i++)
            {
                rows.Add(page.Rows[i]);
            }
            target = page.LastOrd + 1;
        }
        return rows.ToArray();
    }

    // ── 调度 ──

    /// <summary>顺序取页与任意跳转的分界：目标距已缓存页不超过一页时按顺序续取。</summary>
    const long SequentialWindow = LogcoreErrorCodes.MaxPageRows;

    void Schedule(long ord)
    {
        Task? job = null;
        lock (_lock)
        {
            if (_jumpInflight.Count > 0 || _pendingJump is not null)
            {
                // 已有跳转在排队：同一视口区域内保留更早的目标（通常是视口首行），
                // 避免链跳到视口末行、在视口顶部留下只能靠反向取页慢补的空洞；
                // 目标跨区域（滚动/跳转离开当前区域）则改用新目标，保证滚动跟手。
                if (_pendingJump is not { } pending || Math.Abs(ord - pending) > SequentialWindow)
                {
                    _pendingJump = ord;
                }
                return;
            }

            var below = UpperBoundIndexLocked(ord);
            var above = below + 1;
            if (below >= 0 && ord - _pages[below].LastOrd <= SequentialWindow)
            {
                var anchor = _pages[below].FirstOrd;
                if (!_forwardTerminal.Contains(anchor) && !_forwardInflight.Contains(anchor))
                {
                    _forwardInflight.Add(anchor);
                    job = Task.Run(() => FetchForwardAsync(anchor));
                }
            }
            else if (above < _pages.Count && _pages[above].FirstOrd - ord <= SequentialWindow)
            {
                var anchor = _pages[above].FirstOrd;
                if (!_backwardTerminal.Contains(anchor) && !_backwardInflight.Contains(anchor))
                {
                    _backwardInflight.Add(anchor);
                    job = Task.Run(() => FetchBackwardAsync(anchor));
                }
            }
            else if (_forwardInflight.Count == 0 && _backwardInflight.Count == 0
                && !_jumpFailed.Contains(ord) && !_jumpInflight.Contains(ord))
            {
                // 没有可用枢轴（或目标与缓存页相距过远）：按文档行号二分定位
                _jumpInflight.Add(ord);
                job = Task.Run(() => FetchJumpAsync(ord));
            }
        }
        if (job is not null)
        {
            _ = job;
        }
    }

    async Task FetchForwardAsync(long anchor)
    {
        try
        {
            long startDoc;
            int count;
            lock (_lock)
            {
                var index = ExactIndexLocked((uint)anchor);
                if (index < 0)
                {
                    return;
                }
                var page = _pages[index];
                startDoc = page.LastDocRow + 1;
                var limit = index + 1 < _pages.Count
                    ? (long)_pages[index + 1].FirstOrd - page.LastOrd - 1
                    : int.MaxValue;
                if (limit <= 0)
                {
                    return;
                }
                count = (int)Math.Min(LogcoreErrorCodes.MaxPageRows, limit);
            }
            var fetched = await Task.Run(() => _query.GetPage(startDoc, count)).ConfigureAwait(false);
            if (fetched.Rows.Length == 0)
            {
                lock (_lock) { _forwardTerminal.Add(anchor); }
                return;
            }
            Store(fetched);
        }
        catch (Exception)
        {
            lock (_lock) { _forwardTerminal.Add(anchor); }
        }
        finally
        {
            lock (_lock) { _forwardInflight.Remove(anchor); }
            NotifyChanged();
        }
    }

    async Task FetchBackwardAsync(long anchor)
    {
        try
        {
            long endDoc;
            int count;
            lock (_lock)
            {
                var index = ExactIndexLocked((uint)anchor);
                if (index < 0)
                {
                    return;
                }
                var page = _pages[index];
                endDoc = page.FirstDocRow;
                var limit = index > 0
                    ? (long)page.FirstOrd - _pages[index - 1].LastOrd - 1
                    : int.MaxValue;
                if (limit <= 0)
                {
                    return;
                }
                count = (int)Math.Min(LogcoreErrorCodes.MaxPageRows, limit);
            }
            var fetched = await Task.Run(() => _query.GetPageBackward(endDoc, count)).ConfigureAwait(false);
            if (fetched.Rows.Length == 0)
            {
                lock (_lock) { _backwardTerminal.Add(anchor); }
                return;
            }
            Store(fetched);
        }
        catch (Exception)
        {
            lock (_lock) { _backwardTerminal.Add(anchor); }
        }
        finally
        {
            lock (_lock) { _backwardInflight.Remove(anchor); }
            NotifyChanged();
        }
    }

    /// <summary>任意位置跳转：文档行号二分求目标 ord 的页起点，再取整页（design D4）。</summary>
    async Task FetchJumpAsync(long targetOrd)
    {
        try
        {
            var page = await LocatePageAsync(targetOrd).ConfigureAwait(false);
            if (page is null)
            {
                lock (_lock) { _jumpFailed.Add(targetOrd); }
                return;
            }
            StorePage(page);
        }
        catch (Exception)
        {
            lock (_lock) { _jumpFailed.Add(targetOrd); }
        }
        finally
        {
            lock (_lock)
            {
                _jumpInflight.Remove(targetOrd);
                if (_pendingJump is { } pending && _jumpInflight.Count == 0)
                {
                    _pendingJump = null;
                    if (!TryFindPageLocked(pending, out _) && !_jumpFailed.Contains(pending))
                    {
                        _jumpInflight.Add(pending);
                        _ = Task.Run(() => FetchJumpAsync(pending));
                    }
                }
            }
            NotifyChanged();
        }
    }

    /// <summary>定位目标 ord 所在页：二分读单行页头求文档行号，再取整页。</summary>
    async Task<CachedPage?> LocatePageAsync(long targetOrd)
    {
        if (_docRows <= 0 || targetOrd < 0 || (ulong)targetOrd >= _hitCount)
        {
            return null;
        }
        long lo = 0;
        long hi = _docRows - 1;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            var probe = await Task.Run(() => _query.GetPage(mid, 1)).ConfigureAwait(false);
            var first = probe.Rows.Length == 0 ? long.MaxValue : probe.FirstOrd;
            if (first < targetOrd)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int count;
        lock (_lock)
        {
            var above = UpperBoundIndexLocked(targetOrd) + 1;
            var limit = above < _pages.Count
                ? (long)_pages[above].FirstOrd - targetOrd
                : int.MaxValue;
            if (limit <= 0)
            {
                return null;
            }
            count = (int)Math.Min(LogcoreErrorCodes.MaxPageRows, limit);
        }
        var page = await Task.Run(() => _query.GetPage(lo, count)).ConfigureAwait(false);
        return page.Rows.Length == 0 ? null : new CachedPage(page.FirstOrd, page.Rows);
    }

    /// <summary>按 ord 取包含该 ord 的页（缓存优先，缺则定位取页并缓存）。</summary>
    async Task<CachedPage?> GetPageAtOrdAsync(long ord)
    {
        lock (_lock)
        {
            if (TryFindPageLocked(ord, out var cached))
            {
                return cached;
            }
        }
        CachedPage? page;
        try
        {
            page = await LocatePageAsync(ord).ConfigureAwait(true);
        }
        catch (Exception)
        {
            return null;
        }
        if (page is null)
        {
            return null;
        }
        StorePage(page);
        return page;
    }

    void Store(LogcorePage page) => StorePage(new CachedPage(page.FirstOrd, page.Rows));

    void StorePage(CachedPage page)
    {
        if (page.Rows.Length == 0)
        {
            return;
        }
        lock (_lock)
        {
            if (ExactIndexLocked(page.FirstOrd) >= 0)
            {
                return;
            }
            var at = UpperBoundIndexLocked(page.FirstOrd) + 1;
            _pages.Insert(at, page);
        }
    }

    void NotifyChanged() => Dispatcher.UIThread.Post(() => Changed?.Invoke());

    // ── 缓存查找（调用方持锁） ──

    /// <summary>最后一个 FirstOrd 不大于 ord 的页下标；无则 -1。</summary>
    int UpperBoundIndexLocked(long ord)
    {
        int lo = 0, hi = _pages.Count - 1, answer = -1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_pages[mid].FirstOrd <= ord)
            {
                answer = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return answer;
    }

    int ExactIndexLocked(uint firstOrd)
    {
        var index = UpperBoundIndexLocked(firstOrd);
        return index >= 0 && _pages[index].FirstOrd == firstOrd ? index : -1;
    }

    bool TryFindPageLocked(long ord, out CachedPage page)
    {
        var index = UpperBoundIndexLocked(ord);
        if (index >= 0 && _pages[index].LastOrd >= ord)
        {
            page = _pages[index];
            return true;
        }
        page = default!;
        return false;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _pages.Clear();
        }
        (_query as IDisposable)?.Dispose();
    }

    sealed record CachedPage(uint FirstOrd, LogcorePageRow[] Rows)
    {
        public long LastOrd => FirstOrd + (long)Rows.Length - 1;
        public long FirstDocRow => Rows[0].Ord;
        public long LastDocRow => Rows[^1].Ord;
    }
}
