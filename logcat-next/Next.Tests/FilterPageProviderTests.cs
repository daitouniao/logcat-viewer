using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 命中视图供给（tasks 2.1–2.3）：按 ord 缓存与顺序翻页、任意位置定位、失败与空结果。
/// 假查询源按「命中文档行号表」实现既有查询契约（页首为不小于起点的第一条命中）。
/// </summary>
public class FilterPageProviderTests
{
    /// <summary>假查询源：命中文档行号升序；页大小、失败注入与请求记录可控。</summary>
    sealed class FakeQuery : IQueryPageSource
    {
        readonly long[] _hits;
        readonly object _lock = new();
        readonly List<long> _fullPageStarts = [];
        int _probeCount;

        public FakeQuery(long[] hits) => _hits = hits;

        public bool FailAll { get; set; }

        /// <summary>非空时所有命中行带上该崩溃类别与包名，用于验证命中视图不丢崩溃字段。</summary>
        public byte? RowCrashKind { get; set; }

        public string? RowPackage { get; set; }

        /// <summary>非空时阻塞整页请求，用于构造「跳转在途」窗口。</summary>
        public ManualResetEventSlim? Gate { get; set; }

        public int RequestCount
        {
            get { lock (_lock) return _probeCount + _fullPageStarts.Count; }
        }

        public long[] FullPageStarts
        {
            get { lock (_lock) return [.. _fullPageStarts]; }
        }

        public ulong RowCount => (ulong)_hits.Length;

        public long? Resolve(long docRow)
        {
            if (_hits.Length == 0)
            {
                return null;
            }
            if (docRow < 0)
            {
                return _hits[0];
            }
            var at = IndexAtOrAfter(docRow);
            return at >= _hits.Length ? _hits[^1] : _hits[at];
        }

        public LogcorePage GetPage(long start, int count)
        {
            if (count > 1)
            {
                lock (_lock) { _fullPageStarts.Add(start); }
                Gate?.Wait(TimeSpan.FromSeconds(5));
            }
            else
            {
                lock (_lock) { _probeCount++; }
            }
            if (FailAll)
            {
                throw new InvalidOperationException("取页失败");
            }
            var ord = IndexAtOrAfter(start);
            if (ord >= _hits.Length || count <= 0)
            {
                return LogcorePage.Empty;
            }
            var n = Math.Min(count, _hits.Length - ord);
            return Page(ord, n);
        }

        public LogcorePage GetPageBackward(long end, int count)
        {
            lock (_lock) { _fullPageStarts.Add(-end); }
            Gate?.Wait(TimeSpan.FromSeconds(5));
            if (FailAll)
            {
                throw new InvalidOperationException("取页失败");
            }
            var before = 0;
            while (before < _hits.Length && _hits[before] < end)
            {
                before++;
            }
            if (before == 0 || count <= 0)
            {
                return LogcorePage.Empty;
            }
            var start = (int)Math.Max(0, before - count);
            return Page(start, before - start);
        }

        LogcorePage Page(int ord, int n)
        {
            var rows = new LogcorePageRow[n];
            for (var i = 0; i < n; i++)
            {
                var docRow = _hits[ord + i];
                rows[i] = new LogcorePageRow
                {
                    Ord = (uint)docRow,
                    Raw = System.Text.Encoding.UTF8.GetBytes($"row-{docRow}"),
                    CrashKind = RowCrashKind,
                    Package = RowCrashKind is null ? null : RowPackage,
                };
            }
            return new LogcorePage(rows, (uint)ord);
        }

        int IndexAtOrAfter(long docRow)
        {
            int lo = 0, hi = _hits.Length;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (_hits[mid] < docRow)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            return lo;
        }
    }

    static long[] Dense(int count) => Enumerable.Range(0, count).Select(i => (long)i).ToArray();

    static async Task<LogcorePageRow> WaitRowAsync(FilterPageProvider provider, long ord)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            if (provider.TryGetCachedRow(ord) is { } row)
            {
                return row;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"行 {ord} 未在时限内就绪");
            }
            await Task.Delay(10);
        }
    }

    /// <summary>命中视图的页行原样保留崩溃类别与包名，绘制与详情可直接消费。</summary>
    [Fact]
    public async Task CrashFieldsSurviveQueryPage()
    {
        var hits = Dense(10);
        var fake = new FakeQuery(hits) { RowCrashKind = 0, RowPackage = "com.example.app" };
        using var provider = new FilterPageProvider(fake, 10, hits.Length);

        _ = provider.TryGetRow(5);
        var row = await WaitRowAsync(provider, 5);

        Assert.Equal((byte?)0, row.CrashKind);
        Assert.Equal("com.example.app", row.Package);
    }

    /// <summary>按 ord 连续向下取页不重复：每页自上一页末行的下一文档行号续取。</summary>
    [Fact]
    public async Task ForwardPagingDoesNotRepeat()
    {
        var hits = Dense(20000);
        var fake = new FakeQuery(hits);
        using var provider = new FilterPageProvider(fake, 20000, hits.Length);

        _ = provider.TryGetRow(0);
        await WaitRowAsync(provider, 4095);

        _ = provider.TryGetRow(4096);
        await WaitRowAsync(provider, 4096);
        _ = provider.TryGetRow(8192);
        var row = await WaitRowAsync(provider, 8192);

        Assert.Equal(8192L, row.Ord);
        var starts = fake.FullPageStarts;
        Assert.Contains(0L, starts);
        Assert.Contains(4096L, starts);
        Assert.Contains(8192L, starts);
        // 页不重叠、不重复
        Assert.Equal(starts.Length, starts.Distinct().Count());
    }

    /// <summary>向上取页不重复：终点取本页首行的文档行号。</summary>
    [Fact]
    public async Task BackwardPagingDoesNotRepeat()
    {
        var hits = Dense(20000);
        using var provider = new FilterPageProvider(new FakeQuery(hits), 20000, hits.Length);

        _ = provider.TryGetRow(12000);
        await WaitRowAsync(provider, 12000);

        _ = provider.TryGetRow(11999);
        await WaitRowAsync(provider, 11999);
        _ = provider.TryGetRow(7903);
        var row = await WaitRowAsync(provider, 7903);

        Assert.Equal(7903L, row.Ord);
        // 连续向上跨页：页边界行仍可取，且不重复取页
        Assert.Equal(11999L, (await WaitRowAsync(provider, 11999)).Ord);
        Assert.Equal(7904L, (await WaitRowAsync(provider, 7904)).Ord);
    }

    /// <summary>区间取行跨页完整（复制用）。</summary>
    [Fact]
    public async Task RangeFetchAcrossPagesIsComplete()
    {
        var hits = Dense(20000);
        using var provider = new FilterPageProvider(new FakeQuery(hits), 20000, hits.Length);

        var rows = await provider.FetchRangeAsync(4000, 5000);

        Assert.NotNull(rows);
        Assert.Equal(5000, rows!.Length);
        Assert.Equal(4000u, rows[0].Ord);
        Assert.Equal(8999u, rows[^1].Ord);
        Assert.All(rows.Select((r, i) => (r, i)), p => Assert.Equal((uint)(4000 + p.i), p.r.Ord));
    }

    /// <summary>任意 ord 定位到对应命中页：命中稀疏时二分后取整页。</summary>
    [Fact]
    public async Task JumpLocatesSparseHitPage()
    {
        var hits = Enumerable.Range(0, 2000).Select(i => 5L + i * 7).ToArray();
        var fake = new FakeQuery(hits);
        using var provider = new FilterPageProvider(fake, (ulong)hits.Length, hits[^1] + 10);

        _ = provider.TryGetRow(1000);
        var row = await WaitRowAsync(provider, 1000);

        Assert.Equal((uint)hits[1000], row.Ord);
        // 二分收敛到「上一条命中之后」的文档行号，整页自目标命中开始
        Assert.Contains(fake.FullPageStarts, start => start > hits[999] && start <= hits[1000]);
    }

    /// <summary>目标为末条命中时定位到尾部页，不回退到开头。</summary>
    [Fact]
    public async Task JumpToLastHitUsesTailPage()
    {
        var hits = Enumerable.Range(0, 2000).Select(i => 5L + i * 7).ToArray();
        var fake = new FakeQuery(hits);
        using var provider = new FilterPageProvider(fake, (ulong)hits.Length, hits[^1] + 10);

        var lastOrd = hits.Length - 1;
        _ = provider.TryGetRow(lastOrd);
        var row = await WaitRowAsync(provider, lastOrd);

        Assert.Equal((uint)hits[^1], row.Ord);
        Assert.Contains(fake.FullPageStarts, start => start > hits[^2] && start <= hits[^1]);
    }

    /// <summary>采集态晚到的旧条件计数带 0 文档行数时不得回退二分上界，否则跳转永久失败导致列表空白。</summary>
    [Fact]
    public async Task StaleZeroDocRowsDoNotBreakJump()
    {
        var hits = Dense(20000);
        var fake = new FakeQuery(hits);
        using var provider = new FilterPageProvider(fake, (ulong)hits.Length, hits.Length);

        provider.UpdateCounts((ulong)hits.Length, 0);

        _ = provider.TryGetRow(10000);
        await WaitRowAsync(provider, 10000);
        Assert.NotNull(provider.TryGetRow(10000));
    }

    /// <summary>连续目标只保留最早一次：在途跳转期间的后续目标不抢占队列。</summary>
    [Fact]
    public async Task RapidJumpTargetsKeepEarliest()
    {
        var hits = Dense(20000);
        var fake = new FakeQuery(hits);
        using var provider = new FilterPageProvider(fake, 20000, hits.Length);

        _ = provider.TryGetRow(0);
        await WaitRowAsync(provider, 4095);

        // 第一个跳转在途时连续给出后续目标：保留最早的目标，避免链跳到视口尾行后留下视口顶部空洞
        using var gate = new ManualResetEventSlim(false);
        fake.Gate = gate;
        // 目标间距超过一页，确保「是否被丢弃」可从整页请求看出
        _ = provider.TryGetRow(10000);
        _ = provider.TryGetRow(15000);
        _ = provider.TryGetRow(15001);
        _ = provider.TryGetRow(15002);
        gate.Set();
        await WaitRowAsync(provider, 15002);

        var starts = fake.FullPageStarts;
        Assert.Contains(10000L, starts);
        Assert.Contains(15000L, starts);
        Assert.DoesNotContain(15001L, starts);
        Assert.DoesNotContain(15002L, starts);
    }

    /// <summary>取页失败不再重试：失败页对应的顺序区间只请求一次。</summary>
    [Fact]
    public async Task FailedPageIsNotRetried()
    {
        var hits = Dense(20000);
        var fake = new FakeQuery(hits);
        using var provider = new FilterPageProvider(fake, 20000, hits.Length);

        _ = provider.TryGetRow(0);
        await WaitRowAsync(provider, 4095);

        fake.FailAll = true;
        var before = fake.RequestCount;
        _ = provider.TryGetRow(5000);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (fake.RequestCount == before && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        await Task.Delay(50);
        var afterFailure = fake.RequestCount;
        Assert.True(provider.HasFailedPages);

        _ = provider.TryGetRow(5000);
        await Task.Delay(50);
        Assert.Equal(afterFailure, fake.RequestCount);
    }

    /// <summary>空结果集：视图总行数为零，不发起取页。</summary>
    [Fact]
    public void EmptyResultHasZeroRows()
    {
        var fake = new FakeQuery([]);
        using var provider = new FilterPageProvider(fake, 0, 100);

        Assert.Equal(0ul, provider.TotalRows);
        Assert.Null(provider.TryGetRow(0));
        Assert.Equal(0, fake.RequestCount);
    }
}
