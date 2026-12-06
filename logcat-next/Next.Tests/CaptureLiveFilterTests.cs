using System.Text.Json;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>采集期实时过滤：事件解析（tasks 1.1）与每批轮询排空（tasks 1.3）。</summary>
public class LogcoreEventTests
{
    [Fact]
    public void FilterAppendedFields()
    {
        using var doc = JsonDocument.Parse(
            "{\"type\":\"filter_appended\",\"matchedRows\":3,\"matchedTotalRows\":13,\"docTotalRows\":100}");
        var item = LogcoreEvent.Parse(doc.RootElement);

        Assert.Equal("filter_appended", item.Type);
        Assert.Equal(3ul, item.MatchedRows);
        Assert.Equal(13ul, item.MatchedTotalRows);
        Assert.Equal(100ul, item.DocTotalRows);
    }

    [Fact]
    public void UnknownTypeIgnored()
    {
        using var doc = JsonDocument.Parse("{\"type\":\"future_event\"}");
        var item = LogcoreEvent.Parse(doc.RootElement);

        Assert.Equal("future_event", item.Type);
        Assert.Null(item.MatchedRows);
        Assert.Null(item.Rows);
    }
}

/// <summary>采集控制器按批取走事件，队列不积累（tasks 1.3/5.5）。</summary>
public class CaptureEventPollingTests
{
    sealed class Session : ICaptureSession
    {
        public ulong Rows { get; private set; }
        public string? CapturePath => null;
        public LogcoreSource? Source => null;
        public int PollCalls { get; private set; }
        public readonly List<LogcoreEvent> Queued = [];
        public IReadOnlyList<LogcoreEvent> RecentlyPolled = [];

        public LogcorePageRow[] GetPage(long start, int count) => [];
        public void Feed(IReadOnlyList<byte[]> lines) => Rows += (ulong)lines.Count;
        public IReadOnlyList<LogcoreEvent> PollEvents()
        {
            PollCalls++;
            RecentlyPolled = [.. Queued];
            Queued.Clear();
            return RecentlyPolled;
        }
        public void Stop() { }
        public void Promote() { }
        public void Close() { }
        public void Dispose() { }
    }

    static LogcoreEvent FilterEvent(ulong newHits, ulong totalHits, ulong docRows) =>
        LogcoreEvent.Parse(JsonDocument.Parse(
            $"{{\"type\":\"filter_appended\",\"matchedRows\":{newHits},\"matchedTotalRows\":{totalHits},\"docTotalRows\":{docRows}}}").RootElement);

    [Fact]
    public async Task PollsEachBatch()
    {
        var session = new Session();
        var adb = new StubAdb();
        var controller = new CaptureController(adb, "tmp", _ => session);
        await controller.StartAsync("S");
        await Task.Delay(20);
        var baseline = session.PollCalls;   // 启动受理后已排一次事件（受理期错误检查）

        adb.Emit!("line");
        await controller.FlushAsync();
        adb.Emit!("line");
        await controller.FlushAsync();

        Assert.Equal(baseline + 2, session.PollCalls);
    }

    [Fact]
    public async Task FilterAppendedUpdatesHits()
    {
        var session = new Session();
        session.Queued.Add(FilterEvent(3, 13, 100));
        var adb = new StubAdb();
        var controller = new CaptureController(adb, "tmp", _ => session);
        await controller.StartAsync("S");
        await Task.Delay(20);
        adb.Emit!("line");

        await controller.FlushAsync();

        Assert.Equal((3ul, 13ul, 100ul), controller.FilterCounts);
        Assert.Empty(session.Queued);
    }

    [Fact]
    public async Task NoBacklogAfterManyBatches()
    {
        var session = new Session();
        var adb = new StubAdb();
        var controller = new CaptureController(adb, "tmp", _ => session);
        await controller.StartAsync("S");
        await Task.Delay(20);
        var baseline = session.PollCalls;   // 启动受理后已排一次事件（受理期错误检查）
        for (var i = 1; i <= 20; i++)
        {
            session.Queued.Add(FilterEvent(1, (ulong)i, (ulong)(i * 10)));
            adb.Emit!("line");
            await controller.FlushAsync();
            Assert.Empty(session.Queued);
        }

        Assert.Equal(baseline + 20, session.PollCalls);
        Assert.Equal((1ul, 20ul, 200ul), controller.FilterCounts);
    }

    sealed class StubAdb : IAdbService
    {
        public Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>([]);
        public Action<string>? Emit { get; private set; }
        public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token)
        {
            Emit = onLine;
            return Task.Delay(Timeout.Infinite, token);
        }
        public Task ClearLogAsync(string serial, CancellationToken token) => Task.CompletedTask;
    }
}

/// <summary>命中页供给在结果集末尾增长后继续取页（tasks 3.1）。</summary>
public class FilterPageProviderLiveTests
{
    sealed class Query(IEnumerable<long> hits) : IQueryPageSource
    {
        readonly List<long> _hits = [.. hits];
        public void Add(long hit) => _hits.Add(hit);
        public ulong RowCount => (ulong)_hits.Count;
        public long? Resolve(long docRow) => _hits.Count == 0 ? null : _hits[Math.Clamp((int)docRow, 0, _hits.Count - 1)];
        public LogcorePage GetPage(long start, int count)
        {
            var from = _hits.FindIndex(h => h >= start);
            if (from < 0 || count <= 0) return LogcorePage.Empty;
            var n = Math.Min(count, _hits.Count - from);
            return new LogcorePage(
                Enumerable.Range(from, n).Select(i => new LogcorePageRow { Ord = (uint)_hits[i] }).ToArray(),
                (uint)from);
        }
        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

    static async Task WaitForRow(FilterPageProvider provider, long index)
    {
        for (var i = 0; i < 50 && provider.TryGetCachedRow(index) is null; i++)
        {
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task TailFetchableAfterGrowth()
    {
        var query = new Query([10, 20]);
        var provider = new FilterPageProvider(query, 2, 100);
        provider.TryGetRow(0);   // 首次取页异步调度，稍后就绪
        await WaitForRow(provider, 0);
        // 旧末尾取页后，命中增长应清除前向终止并允许继续取页
        query.Add(30);
        provider.UpdateCounts(3, 200);
        provider.Prefetch(2, 1);
        await WaitForRow(provider, 2);

        Assert.Equal(3ul, provider.TotalRows);
        Assert.NotNull(provider.TryGetCachedRow(2));
    }

    [Fact]
    public async Task CachedPagesStayValid()
    {
        var provider = new FilterPageProvider(new Query([10, 20]), 2, 100);
        provider.TryGetRow(0);
        await WaitForRow(provider, 0);
        var first = provider.TryGetCachedRow(0)!;
        provider.UpdateCounts(4, 300);

        Assert.Same(first, provider.TryGetCachedRow(0));
    }

    [Fact]
    public void DocRowsUpdatedForJump()
    {
        var provider = new FilterPageProvider(new Query([10, 20]), 2, 100);
        provider.UpdateCounts(2, 400);

        Assert.Equal(400, provider.DocRows);
    }
}
