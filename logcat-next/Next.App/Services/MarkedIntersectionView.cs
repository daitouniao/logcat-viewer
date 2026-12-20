using Avalonia.Threading;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 采集期「仅看标记」宿主叠加（本 change D5）：以标记行经实时结果集定位后的交集作为视图，
/// 视图行号 = 交集序号（<see cref="TotalRows"/> 即交集大小），行记录仍携带真实文档行号。
/// 标记数通常远小于命中数，故按标记行枚举求交，不扫描命中全集；增量只复检新增水位之后的标记行。
/// </summary>
public sealed class MarkedIntersectionView : IViewRowSource, IDisposable
{
    readonly FilterPageProvider _hits;
    readonly MarkController _marks;
    readonly object _lock = new();
    readonly List<long> _rows = [];                       // 交集文档行号（升序）
    readonly Dictionary<long, LogcorePageRow> _cache = [];
    readonly HashSet<long> _inflight = [];
    long _checkedDocRow = -1;

    public MarkedIntersectionView(FilterPageProvider hits, MarkController marks)
    {
        _hits = hits;
        _marks = marks;
        Refresh();
    }

    public event Action? Changed;

    public ulong TotalRows
    {
        get { lock (_lock) { return (ulong)_rows.Count; } }
    }

    public bool HasFailedPages => false;

    /// <summary>源是否没有任何标记行（空交集时区分「无标记」与「过滤无命中」）。</summary>
    public bool SourceHasNoMarks => MarkedRows().Count == 0;

    /// <summary>按标记行枚举重建交集（条件切换 / 标记增删后调用）。</summary>
    public void Refresh()
    {
        var marked = MarkedRows();
        var intersection = new List<long>(marked.Count);
        foreach (var row in marked)
        {
            if (IsHit(row))
            {
                intersection.Add(row);
            }
        }
        bool changed;
        lock (_lock)
        {
            changed = !_rows.SequenceEqual(intersection);
            if (changed)
            {
                _rows.Clear();
                _rows.AddRange(intersection);
            }
            if (marked.Count > 0 && marked[^1] > _checkedDocRow)
            {
                _checkedDocRow = marked[^1];
            }
        }
        if (changed)
        {
            NotifyChanged();
        }
    }

    /// <summary>增量：只复检新增水位之后的标记行（既有标记行的判定不因追加而改变）。</summary>
    public void RefreshAppended()
    {
        var marked = MarkedRows();
        var changed = false;
        lock (_lock)
        {
            foreach (var row in marked)
            {
                if (row <= _checkedDocRow)
                {
                    continue;
                }
                _checkedDocRow = row;
                if (IsHit(row))
                {
                    InsertSortedLocked(row);
                    changed = true;
                }
            }
        }
        if (changed)
        {
            NotifyChanged();
        }
    }

    /// <summary>交集序号 → 真实文档行号；越界返回 null。</summary>
    public long? DocRowAt(long index)
    {
        lock (_lock)
        {
            return index >= 0 && index < _rows.Count ? _rows[(int)index] : null;
        }
    }

    public LogcorePageRow? TryGetRow(long index)
    {
        long docRow;
        lock (_lock)
        {
            if (index < 0 || index >= _rows.Count)
            {
                return null;
            }
            docRow = _rows[(int)index];
            if (_cache.TryGetValue(docRow, out var cached))
            {
                return cached;
            }
            if (!_inflight.Add(docRow))
            {
                return null;
            }
        }
        _ = Task.Run(() => Fetch(docRow));
        return null;
    }

    public LogcorePageRow? TryGetCachedRow(long index)
    {
        lock (_lock)
        {
            if (index < 0 || index >= _rows.Count)
            {
                return null;
            }
            return _cache.TryGetValue(_rows[(int)index], out var cached) ? cached : null;
        }
    }

    public void Prefetch(long start, int count)
    {
        for (var i = 0L; i < count; i++)
        {
            _ = TryGetRow(start + i);
        }
    }

    /// <summary>区间取行（复制 / 导出用）：逐行按文档行号取，任一行取不到即整体失败。</summary>
    public async Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
    {
        long[] docRows;
        lock (_lock)
        {
            var begin = Math.Max(0, start);
            var end = Math.Min(start + count, _rows.Count);
            if (end <= begin)
            {
                return count <= 0 ? [] : null;
            }
            docRows = _rows.GetRange((int)begin, (int)(end - begin)).ToArray();
        }
        var rows = new LogcorePageRow[docRows.Length];
        for (var i = 0; i < docRows.Length; i++)
        {
            var row = await Task.Run(() => _hits.TryGetHitRow(docRows[i])).ConfigureAwait(true);
            if (row is null)
            {
                return null;
            }
            rows[i] = row;
        }
        return rows;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _cache.Clear();
            _rows.Clear();
        }
    }

    void Fetch(long docRow)
    {
        LogcorePageRow? row = null;
        try
        {
            row = _hits.TryGetHitRow(docRow);
        }
        catch (Exception)
        {
            // 取数失败按缺行处理：与命中视图「失败不重复请求」口径一致
        }
        lock (_lock)
        {
            _inflight.Remove(docRow);
            if (row is not null)
            {
                _cache[docRow] = row;
            }
        }
        NotifyChanged();
    }

    bool IsHit(long docRow)
    {
        try
        {
            return _hits.IsHitRow(docRow);
        }
        catch (Exception)
        {
            return false;
        }
    }

    List<long> MarkedRows()
    {
        var rows = new List<long>();
        try
        {
            var cursor = -1L;
            while (rows.Count < 1_000_000)
            {
                var row = _marks.TryNext(cursor);
                if (row < 0 || (row <= cursor && rows.Count > 0))
                {
                    break;
                }
                rows.Add(row);
                cursor = row;
            }
        }
        catch (Exception)
        {
            // 标记源异常按已有枚举结果处理，不阻断查看
        }
        return rows;
    }

    void InsertSortedLocked(long docRow)
    {
        var at = _rows.BinarySearch(docRow);
        if (at < 0)
        {
            _rows.Insert(~at, docRow);
        }
    }

    void NotifyChanged() => Dispatcher.UIThread.Post(() => Changed?.Invoke());
}
