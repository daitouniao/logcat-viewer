using Avalonia.Threading;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 采集视图页供给（design D5）：总行数随采集增长；行号稳定使已缓存页无需失效。
/// 尾页是不满页时只补后缀（不整页作废），避免跟随贴底时可见行瞬间变成占位行而闪屏。
/// 缓存上限 512 页，按距当前视口距离淘汰远期页。停止并提升后同一份缓存可直接复用。
/// </summary>
public sealed class LivePageProvider : IViewRowSource, IDisposable
{
    /// <summary>页缓存总上限（design D5/D14）。</summary>
    public const int MaxCachedPages = 512;

    readonly IPageFetcher _fetcher;
    readonly object _lock = new();
    readonly Dictionary<long, LogcorePageRow[]> _pages = new();
    readonly HashSet<long> _failed = new();
    readonly HashSet<long> _extending = new();
    readonly Dictionary<long, Task<LogcorePageRow[]?>> _inflight = new();
    readonly int _pageRows;
    ulong _totalRows;
    long _viewportRow;

    public LivePageProvider(IPageFetcher fetcher, ulong totalRows)
        : this(fetcher, totalRows, LogcoreErrorCodes.MaxPageRows)
    {
    }

    /// <summary>测试 seam：可用较小的页行数验证缓存上限与淘汰，而不必真的取数百万行。</summary>
    internal LivePageProvider(IPageFetcher fetcher, ulong totalRows, int pageRows)
    {
        _fetcher = fetcher;
        _totalRows = totalRows;
        _pageRows = Math.Max(1, pageRows);
    }

    /// <summary>页数据变化（新页就绪）；回调已在 UI 线程。</summary>
    public event Action? Changed;

    public ulong TotalRows
    {
        get { lock (_lock) return _totalRows; }
    }

    public bool HasFailedPages
    {
        get { lock (_lock) return _failed.Count > 0; }
    }

    /// <summary>测试 seam：当前缓存页数。</summary>
    internal int CachedPageCount
    {
        get { lock (_lock) return _pages.Count; }
    }

    /// <summary>视口首行：淘汰远期页的距离基准。</summary>
    public void SetViewport(long firstVisibleRow)
    {
        lock (_lock)
        {
            _viewportRow = Math.Max(0, firstVisibleRow);
        }
    }

    /// <summary>总行数增长（采集追加）：只接受单调增长；尾页只补后缀，保护已显示的旧行。</summary>
    public void UpdateTotalRows(ulong totalRows)
    {
        long extendStart = -1;
        var extendLength = 0;
        lock (_lock)
        {
            if (totalRows <= _totalRows)
            {
                return;
            }
            var old = _totalRows;
            _totalRows = totalRows;
            if (old == 0)
            {
                return;
            }
            var tail = PageStart((long)old - 1);
            if (_pages.TryGetValue(tail, out var page) && page.Length < ExpectedCountLocked(tail))
            {
                extendStart = tail;
                extendLength = page.Length;
            }
        }
        if (extendStart >= 0)
        {
            _ = ExtendPageAsync(extendStart, extendLength);
        }
    }

    public LogcorePageRow? TryGetRow(long index)
    {
        long pageStart;
        var extendFrom = -1;
        lock (_lock)
        {
            if (index < 0 || (ulong)index >= _totalRows)
            {
                return null;
            }
            pageStart = PageStart(index);
            if (_pages.TryGetValue(pageStart, out var page))
            {
                var offset = (int)(index - pageStart);
                if (offset < page.Length)
                {
                    return page[offset];
                }
                // 尾页只缓存了旧范围：保留已有行，异步补后缀，避免整页作废造成闪屏
                extendFrom = page.Length;
            }
            else if (_failed.Contains(pageStart) || _inflight.ContainsKey(pageStart))
            {
                return null;
            }
        }
        if (extendFrom >= 0)
        {
            _ = ExtendPageAsync(pageStart, extendFrom);
            return null;
        }
        _ = GetPageAsync(pageStart);
        return null;
    }

    public LogcorePageRow? TryGetCachedRow(long index)
    {
        lock (_lock)
        {
            if (index < 0 || (ulong)index >= _totalRows)
            {
                return null;
            }
            var pageStart = PageStart(index);
            if (!_pages.TryGetValue(pageStart, out var page))
            {
                return null;
            }
            var offset = (int)(index - pageStart);
            return offset < page.Length ? page[offset] : null;
        }
    }

    public void Prefetch(long start, int count)
    {
        if (count <= 0)
        {
            return;
        }
        ulong total;
        lock (_lock)
        {
            total = _totalRows;
        }
        if (start < 0 || (ulong)start >= total)
        {
            return;
        }
        var last = Math.Min(start + count - 1, (long)total - 1);
        for (var page = PageStart(start); page <= last; page += _pageRows)
        {
            _ = TryGetRow(page);
        }
    }

    public async Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
    {
        if (count <= 0)
        {
            return [];
        }
        ulong total;
        lock (_lock)
        {
            total = _totalRows;
        }
        var begin = Math.Max(0, start);
        var end = Math.Min(start + count, (long)total);
        if (end <= begin)
        {
            return [];
        }
        var rows = new List<LogcorePageRow>((int)Math.Min(end - begin, 1 << 20));
        for (var pageStart = PageStart(begin); pageStart < end; pageStart += _pageRows)
        {
            var page = await GetPageAsync(pageStart).ConfigureAwait(true);
            if (page is null)
            {
                return null;
            }
            var from = (int)(Math.Max(begin, pageStart) - pageStart);
            var to = (int)Math.Min(end - pageStart, page.Length);
            for (var i = from; i < to; i++)
            {
                rows.Add(page[i]);
            }
        }
        return rows.ToArray();
    }

    Task<LogcorePageRow[]?> GetPageAsync(long pageStart)
    {
        lock (_lock)
        {
            if (_failed.Contains(pageStart))
            {
                return Task.FromResult<LogcorePageRow[]?>(null);
            }
            if (_pages.TryGetValue(pageStart, out var page))
            {
                return Task.FromResult<LogcorePageRow[]?>(page);
            }
            if (_inflight.TryGetValue(pageStart, out var running))
            {
                return running;
            }
            var created = FetchPageAsync(pageStart);
            _inflight[pageStart] = created;
            return created;
        }
    }

    async Task<LogcorePageRow[]?> FetchPageAsync(long pageStart)
    {
        try
        {
            var count = 0;
            lock (_lock)
            {
                count = ExpectedCountLocked(pageStart);
            }
            var page = await Task.Run(() => _fetcher.GetPage(pageStart, count)).ConfigureAwait(true);
            var shortPage = false;
            lock (_lock)
            {
                // 早先的失败不再重试；取回期间总行数若又增长，短页仍缓存（保住已显示行），
                // 由后缀补充把新范围补齐（不整页作废，避免闪屏）
                if (!_failed.Contains(pageStart))
                {
                    _pages[pageStart] = page;
                    EvictDistantPagesLocked();
                    shortPage = page.Length < ExpectedCountLocked(pageStart);
                }
            }
            if (shortPage)
            {
                _ = ExtendPageAsync(pageStart, page.Length);
            }
            return page;
        }
        catch (Exception)
        {
            lock (_lock)
            {
                _failed.Add(pageStart);
            }
            return null;
        }
        finally
        {
            lock (_lock)
            {
                _inflight.Remove(pageStart);
            }
            Dispatcher.UIThread.Post(() => Changed?.Invoke());
        }
    }

    /// <summary>
    /// 给已缓存的尾页补后缀：只取 <paramref name="knownLength"/> 之后的新行并拼接到原数组，
    /// 已显示的行在整个过程中保持不动。
    /// </summary>
    async Task ExtendPageAsync(long pageStart, int knownLength)
    {
        int extra;
        lock (_lock)
        {
            if (_failed.Contains(pageStart) || _extending.Contains(pageStart))
            {
                return;
            }
            if (!_pages.TryGetValue(pageStart, out var current) || current.Length != knownLength)
            {
                return;
            }
            extra = ExpectedCountLocked(pageStart) - knownLength;
            if (extra <= 0)
            {
                return;
            }
            _extending.Add(pageStart);
        }
        try
        {
            var suffix = await Task.Run(
                () => _fetcher.GetPage(pageStart + knownLength, extra)).ConfigureAwait(true);
            if (suffix.Length == 0)
            {
                return;
            }
            lock (_lock)
            {
                if (!_failed.Contains(pageStart) &&
                    _pages.TryGetValue(pageStart, out var current) &&
                    current.Length == knownLength)
                {
                    var merged = new LogcorePageRow[knownLength + suffix.Length];
                    Array.Copy(current, 0, merged, 0, knownLength);
                    Array.Copy(suffix, 0, merged, knownLength, suffix.Length);
                    _pages[pageStart] = merged;
                    EvictDistantPagesLocked();
                }
            }
        }
        catch (Exception)
        {
            // 后缀补充失败不标记整页失败：旧内容仍可显示，下次读取再试
        }
        finally
        {
            lock (_lock)
            {
                _extending.Remove(pageStart);
            }
            Dispatcher.UIThread.Post(() => Changed?.Invoke());
        }
    }

    int ExpectedCountLocked(long pageStart) =>
        (int)Math.Min((long)_pageRows, Math.Max(0, (long)_totalRows - pageStart));

    void EvictDistantPagesLocked()
    {
        while (_pages.Count > MaxCachedPages)
        {
            long farthest = 0;
            long best = -1;
            foreach (var start in _pages.Keys)
            {
                var distance = Math.Abs(start - _viewportRow);
                if (distance > best)
                {
                    best = distance;
                    farthest = start;
                }
            }
            _pages.Remove(farthest);
        }
    }

    long PageStart(long index) =>
        index / _pageRows * _pageRows;

    public void Dispose()
    {
        lock (_lock)
        {
            _pages.Clear();
            _failed.Clear();
            _extending.Clear();
            _inflight.Clear();
        }
    }
}
