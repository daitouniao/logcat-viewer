using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 采集期「仅看标记」宿主叠加（本 change 任务 6.1–6.5/D5）：开关不随查询下推、
/// 视图取「标记行 ∩ 命中集」、标记增删与增量即时反映、开关切换与空交集口径。
/// </summary>
[Collection("app-storage")]
public class CaptureMarkedOnlyTests
{
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-marked-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>命中集固定的假查询：Resolve 取不大于该文档行号的最近命中。</summary>
    sealed class HitQuery(long[] hits) : IQueryPageSource, IDisposable
    {
        public ulong RowCount => (ulong)hits.Length;

        public long? Resolve(long docRow)
        {
            long? found = null;
            foreach (var hit in hits)
            {
                if (hit <= docRow)
                {
                    found = hit;
                }
            }
            return found;
        }

        public LogcorePage GetPage(long start, int count)
        {
            var index = Array.FindIndex(hits, hit => hit >= start);
            if (index < 0 || count <= 0)
            {
                return LogcorePage.Empty;
            }
            var rows = new[] { new LogcorePageRow { Ord = (uint)hits[index], Message = $"row{hits[index]}" } };
            return new LogcorePage(rows, (uint)index);
        }

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;

        public void Dispose()
        {
        }
    }

    sealed class Opener
    {
        public long[] Hits { get; set; } = [1, 3, 5, 7];

        public List<string> Payloads { get; } = [];

        public IQueryPageSource Open(string payload)
        {
            lock (Payloads)
            {
                Payloads.Add(payload);
            }
            return new HitQuery(Hits);
        }
    }

    /// <summary>可按序枚举的假标记源（TryNextMark 严格大于锚点）。</summary>
    sealed class Store : IMarkStore
    {
        public SortedSet<uint> Marked { get; } = [];

        public ulong MarkCount() => (ulong)Marked.Count;

        public bool TryNextMark(long anchor, out long row)
        {
            foreach (var mark in Marked)
            {
                if (mark > anchor)
                {
                    row = mark;
                    return true;
                }
            }
            row = -1;
            return false;
        }

        public bool TryPrevMark(long anchor, out long row)
        {
            long? found = null;
            foreach (var mark in Marked)
            {
                if (mark < anchor)
                {
                    found = mark;
                }
            }
            row = found ?? -1;
            return found is not null;
        }

        public void Clear() => Marked.Clear();

        public void Mark(uint row) => Marked.Add(row);

        public void Unmark(uint row) => Marked.Remove(row);

        public int GetMarkBits(long start, Span<byte> destination)
        {
            if (destination.IsEmpty || start < 0)
            {
                return 0;
            }
            var written = 0;
            for (var row = start; written < destination.Length && row <= uint.MaxValue; row++, written++)
            {
                destination[written] = Marked.Contains((uint)row) ? (byte)1 : (byte)0;
            }
            return written;
        }
    }

    static MainViewModel MakeCapturing(Opener opener, Store store)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), opener.Open);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10, store);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        return vm;
    }

    [Fact]
    public async Task MarkedOnly_EnabledWhileCapturing()
    {
        using var scope = new TempScope();
        var vm = MakeCapturing(new Opener(), new Store());

        Assert.True(vm.MarkedOnlyEnabled);

        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);
        Assert.True(vm.FilterEnabled);
    }

    /// <summary>引擎仍拒绝 markedOnly：采集下推载荷剔除该开关（本 change D5）。</summary>
    [Fact]
    public async Task MarkedOnly_NotPassedToLiveQuery()
    {
        using var scope = new TempScope();
        var opener = new Opener();
        var store = new Store();
        store.Mark(3);
        var vm = MakeCapturing(opener, store);

        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);

        Assert.True(vm.IsFilterActive);
        Assert.DoesNotContain("markedOnly", opener.Payloads[^1]);
        Assert.Contains("msg", opener.Payloads[^1]);
    }

    [Fact]
    public async Task MarkedOnly_ShowsIntersectionOnly()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3, 5, 7] };
        var store = new Store();
        store.Mark(2);   // 非命中
        store.Mark(3);   // 命中
        store.Mark(9);   // 非命中
        var vm = MakeCapturing(opener, store);

        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);

        await PumpOverlay(vm);
        Assert.Equal(1UL, vm.ViewRowCount);
        var overlay = Assert.IsType<MarkedIntersectionView>(vm.Provider);
        Assert.Equal(3L, overlay.DocRowAt(0));
        Assert.Null(overlay.DocRowAt(1));
    }

    [Fact]
    public async Task MarkedOnly_PagingAndLocateUseIntersectionOrder()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3, 5, 7] };
        var store = new Store();
        store.Mark(1);
        store.Mark(5);
        var vm = MakeCapturing(opener, store);
        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);

        var overlay = Assert.IsType<MarkedIntersectionView>(vm.Provider);
        Assert.Equal(2UL, overlay.TotalRows);
        Assert.Equal(1L, overlay.DocRowAt(0));
        Assert.Equal(5L, overlay.DocRowAt(1));

        var rows = await overlay.FetchRangeAsync(0, 2);
        Assert.NotNull(rows);
        Assert.Equal(new uint[] { 1, 5 }, rows!.Select(row => row.Ord).ToArray());
    }

    /// <summary>打标 / 取消即时反映到交集视图，无需重新判定关键词。</summary>
    [Fact]
    public async Task MarkedOnly_MarkToggleUpdatesViewImmediately()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3] };
        var store = new Store();
        var vm = MakeCapturing(opener, store);
        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);
        Assert.Equal(0UL, vm.ViewRowCount);

        vm.ToggleMark(3);
        Assert.Equal(1UL, vm.ViewRowCount);

        vm.ToggleMark(3);
        Assert.Equal(0UL, vm.ViewRowCount);
    }

    [Fact]
    public async Task MarkedOnly_AppendedHitsJoinWhenMarked()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3] };
        var store = new Store();
        store.Mark(3);
        var vm = MakeCapturing(opener, store);
        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);
        Assert.Equal(1UL, vm.ViewRowCount);

        // 追加发布后新增标记行即时加入交集（不重判关键词，只复检标记）
        vm.ToggleMark(1);
        await PumpOverlay(vm);

        Assert.Equal(2UL, vm.ViewRowCount);
    }

    /// <summary>开启建立叠加、关闭释放叠加回到引擎命中视图。</summary>
    [Fact]
    public async Task MarkedOnly_ToggleBuildsAndReleasesOverlay()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3, 5] };
        var store = new Store();
        store.Mark(3);
        var vm = MakeCapturing(opener, store);
        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);
        Assert.IsType<FilterPageProvider>(vm.Provider);

        await vm.SetMarkedOnlyAsync(true, 0);
        Assert.IsType<MarkedIntersectionView>(vm.Provider);
        Assert.Equal(1UL, vm.ViewRowCount);

        await vm.SetMarkedOnlyAsync(false, 0);
        Assert.IsType<FilterPageProvider>(vm.Provider);
        Assert.Equal(3UL, vm.ViewRowCount);
    }

    [Fact]
    public async Task MarkedOnly_KeywordSwitchRebuildsIntersection()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3] };
        var store = new Store();
        store.Mark(1);
        store.Mark(3);
        var vm = MakeCapturing(opener, store);
        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);
        Assert.Equal(2UL, vm.ViewRowCount);

        opener.Hits = [3];
        vm.FilterText = "other";
        await vm.ApplyFilterAsync(0);

        Assert.Equal(1UL, vm.ViewRowCount);
    }

    /// <summary>交集为空：列表零行、开关保持开启。</summary>
    [Fact]
    public async Task MarkedOnly_EmptyIntersectionKeepsToggle()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3] };
        var vm = MakeCapturing(opener, new Store());
        vm.FilterText = "hit";

        await vm.SetMarkedOnlyAsync(true, 0);

        Assert.True(vm.MarkedOnly);
        Assert.Equal(0UL, vm.ViewRowCount);
        Assert.Equal(0UL, vm.Provider!.TotalRows);
    }

    [Fact]
    public async Task MarkedOnly_FollowsLastHit()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3, 5] };
        var store = new Store();
        store.Mark(1);
        store.Mark(5);
        var vm = MakeCapturing(opener, store);
        long? scrolled = null;
        vm.ScrollRequested += (row, _) => scrolled = row;
        vm.FilterText = "hit";

        await vm.SetMarkedOnlyAsync(true, 0);

        Assert.Equal(1L, scrolled);   // 交集两行，跟随末行（索引 1）
    }

    /// <summary>交集视图按交集序号排布、行记录保留真实文档行号（D5 行号口径）。</summary>
    [Fact]
    public async Task MarkedOnly_IntersectionRowsKeepDocRow()
    {
        using var scope = new TempScope();
        var opener = new Opener { Hits = [1, 3, 5] };
        var store = new Store();
        store.Mark(1);
        store.Mark(5);
        var vm = MakeCapturing(opener, store);
        vm.FilterText = "hit";
        await vm.SetMarkedOnlyAsync(true, 0);

        var overlay = Assert.IsType<MarkedIntersectionView>(vm.Provider);
        var row = overlay.TryGetRow(1);
        if (row is null)
        {
            var rows = await overlay.FetchRangeAsync(1, 1);
            Assert.NotNull(rows);
            row = rows![0];
        }
        Assert.Equal(5u, row!.Ord);
    }

    /// <summary>置位后等待叠加的页数据就绪（取页在后台线程完成）。</summary>
    static async Task PumpOverlay(MainViewModel vm)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(null);
            if (vm.Provider is MarkedIntersectionView overlay && overlay.TryGetRow(0) is not null)
            {
                return;
            }
            if (vm.Provider is MarkedIntersectionView { TotalRows: 0 })
            {
                return;
            }
            await Task.Delay(10);
        }
    }
}
