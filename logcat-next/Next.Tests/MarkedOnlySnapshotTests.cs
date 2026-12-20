using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 「仅看标记」随过滤快照保持（本 change 任务 6.6/D5）：切换文档 / 重启 / 采集重开后按快照恢复开关，
/// 目标源无标记时开关保持并给出提示（提示文案由任务 8 落地）。
/// </summary>
[Collection("app-storage")]
public class MarkedOnlySnapshotTests
{
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-marked-snap-{Guid.NewGuid():N}");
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

    sealed class HitQuery(long[] hits) : IQueryPageSource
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
            return new LogcorePage(
                [new LogcorePageRow { Ord = (uint)hits[index], Message = $"row{hits[index]}" }],
                (uint)index);
        }

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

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

    static MainViewModel MakeCapturing(Store store) =>
        MakeCapturing(store, new MultiQuery().Open);

    static MainViewModel MakeCapturing(Store store, Func<string, IQueryPageSource> open)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), open);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10, store);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        return vm;
    }

    sealed class MultiQuery
    {
        public IQueryPageSource Open(string payload) => new HitQuery([1, 3, 5]);
    }

    [Fact]
    public async Task MarkedOnly_RestoredFromSnapshot()
    {
        using var scope = new TempScope();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings
        {
            Message = "hit",
            MarkedOnly = true,
        });
        var store = new Store();
        store.Mark(3);
        var open = new MultiQuery();
        var vm = MakeCapturing(store, open.Open);

        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.MarkedOnly);
        Assert.True(vm.IsFilterActive);
        Assert.IsType<MarkedIntersectionView>(vm.Provider);
        Assert.Equal(1UL, vm.ViewRowCount);
        Assert.True(AppStorage.Current!.FilterStateFor("Logcat")!.MarkedOnly);
    }

    [Fact]
    public async Task MarkedOnly_NoMarksKeepsToggleWithHint()
    {
        using var scope = new TempScope();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings
        {
            Message = "hit",
            MarkedOnly = true,
        });
        var open = new MultiQuery();
        var vm = MakeCapturing(new Store(), open.Open);

        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.MarkedOnly);          // 开关保持开启
        Assert.Equal(0UL, vm.ViewRowCount);  // 交集为空
        Assert.Equal(0UL, vm.Provider!.TotalRows);
    }

    /// <summary>「仅看标记」随生效进入快照内容（本 change D1/D2；落盘路径见装载恢复用例）。</summary>
    [Fact]
    public async Task MarkedOnly_IncludedInCapturedSnapshot()
    {
        using var scope = new TempScope();
        var store = new Store();
        store.Mark(1);
        var open = new MultiQuery();
        var vm = MakeCapturing(store, open.Open);
        vm.FilterText = "hit";

        await vm.SetMarkedOnlyAsync(true, 0);

        var snapshot = vm.Filter.CaptureSnapshot();
        Assert.True(snapshot.MarkedOnly);
        Assert.Equal("hit", snapshot.Message);
    }
}
