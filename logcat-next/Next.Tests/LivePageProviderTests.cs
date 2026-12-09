using System.Text;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>采集视图页供给（tasks 4.1）：总行数增长、尾页补齐与 512 页缓存淘汰。</summary>
public class LivePageProviderTests
{
    sealed class Fetcher(int totalRows) : IPageFetcher
    {
        public int TotalRows { get; set; } = totalRows;

        public LogcorePageRow[] GetPage(long start, int count)
        {
            var n = Math.Min(count, (int)Math.Max(0L, TotalRows - start));
            var rows = new LogcorePageRow[n];
            for (var i = 0; i < n; i++)
            {
                var ord = start + i;
                rows[i] = new LogcorePageRow
                {
                    Ord = (uint)ord,
                    Raw = Encoding.UTF8.GetBytes($"row-{ord}"),
                };
            }
            return rows;
        }
    }

    /// <summary>首次取页返回短页（少于应有行数），之后按请求行数返回完整页。</summary>
    sealed class FirstShortFetcher(int totalRows) : IPageFetcher
    {
        public int TotalRows { get; set; } = totalRows;
        int _calls;

        public LogcorePageRow[] GetPage(long start, int count)
        {
            var first = Interlocked.Increment(ref _calls) == 1;
            var n = first ? 1 : Math.Min(count, (int)Math.Max(0L, TotalRows - start));
            var rows = new LogcorePageRow[n];
            for (var i = 0; i < n; i++)
            {
                var ord = start + i;
                rows[i] = new LogcorePageRow
                {
                    Ord = (uint)ord,
                    Raw = Encoding.UTF8.GetBytes($"row-{ord}"),
                };
            }
            return rows;
        }
    }

    static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(message);
            }
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task LivePageProvider_GrowsTotal()
    {
        var fetcher = new Fetcher(totalRows: 10);
        using var provider = new LivePageProvider(fetcher, 10);

        _ = provider.TryGetRow(0);
        await WaitUntilAsync(() => provider.TryGetCachedRow(0) is not null, "首页未就绪");
        Assert.Equal(10ul, provider.TotalRows);

        // 先让数据源增长再通知供给：补后缀是异步取页，源未增长时会拿到空页且不再重试
        fetcher.TotalRows = 20;
        provider.UpdateTotalRows(20);
        Assert.Equal(20ul, provider.TotalRows);

        await WaitUntilAsync(() => provider.TryGetCachedRow(15) is not null, "增长后的行未补齐");
        Assert.Equal(15u, provider.TryGetCachedRow(15)!.Ord);
        Assert.Equal(11u, provider.TryGetCachedRow(11)!.Ord);   // 旧行保持不动，只补后缀
    }

    [Fact]
    public async Task LivePageProvider_ShortFetchDoesNotThrow()
    {
        // 增长期竞态回归：短页若被缓存，越界索引会在渲染线程抛 IndexOutOfRange 导致闪退
        var provider = new LivePageProvider(new FirstShortFetcher(totalRows: 10), 10, pageRows: 4);
        using var scope = provider;

        Assert.Null(provider.TryGetRow(0));
        await WaitUntilAsync(
            () =>
            {
                _ = provider.TryGetRow(1);
                return provider.TryGetCachedRow(1) is not null;
            },
            "短页未被作废并补齐");

        Assert.Equal(1u, provider.TryGetCachedRow(1)!.Ord);
    }

    [Fact]
    public async Task LivePageProvider_TailGrowthKeepsRowsVisible()
    {
        var fetcher = new Fetcher(totalRows: 6);
        using var provider = new LivePageProvider(fetcher, 6, pageRows: 4);
        await provider.FetchRangeAsync(0, 6);   // 缓存页 0（4 行）与尾页 4（2 行）
        Assert.Equal(4u, provider.TryGetCachedRow(4)!.Ord);

        fetcher.TotalRows = 8;
        provider.UpdateTotalRows(8);

        // 追加瞬间旧行仍在缓存中：旧实现整页作废，可见行会变占位行而闪屏
        Assert.NotNull(provider.TryGetCachedRow(5));
        await WaitUntilAsync(() => provider.TryGetCachedRow(7) is not null, "尾页后缀未补齐");
        Assert.Equal(7u, provider.TryGetCachedRow(7)!.Ord);
        Assert.Equal(4u, provider.TryGetCachedRow(4)!.Ord);
    }

    [Fact]
    public async Task LivePageProvider_EvictsDistantPages()
    {
        var fetcher = new Fetcher(totalRows: 800);
        using var provider = new LivePageProvider(fetcher, 800, pageRows: 1);
        provider.SetViewport(599);

        for (var i = 0; i < 600; i++)
        {
            _ = provider.TryGetRow(i);
        }
        await provider.FetchRangeAsync(0, 600);   // 顺序补齐，确保全部页都进入过一次缓存
        await WaitUntilAsync(
            () => provider.TryGetCachedRow(599) is not null && provider.CachedPageCount <= LivePageProvider.MaxCachedPages,
            "缓存未收敛到上限");

        Assert.True(provider.CachedPageCount <= LivePageProvider.MaxCachedPages);
        Assert.Null(provider.TryGetCachedRow(0));   // 距视口最远的页被淘汰
        Assert.NotNull(provider.TryGetCachedRow(599));
    }
}
