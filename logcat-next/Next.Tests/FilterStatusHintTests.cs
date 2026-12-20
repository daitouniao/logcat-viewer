using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 状态栏无命中 / 无标记提示（本 change 任务 8.1/D6）：过滤生效且无可呈现行时给出提示，
/// 不引导按键清除；采集态同样给出；复制反馈等临时信息优先于提示。
/// </summary>
[Collection("app-storage")]
public class FilterStatusHintTests
{
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-hint-{Guid.NewGuid():N}");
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

    sealed class Query(long[] hits) : IQueryPageSource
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

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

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
            row = -1;
            return false;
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

    static MainViewModel MakeViewModel(long[] hits, IMarkStore? store = null)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), _ => new Query(hits));
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10,
            store ?? new MarkTestSupport.FakeMarkStore());
        return vm;
    }

    /// <summary>零命中提示存在且不引导按键清除（spec 命中为零时消息区提示）。</summary>
    [Fact]
    public async Task ZeroHitsShowsHintWithoutEsc()
    {
        using var scope = new TempScope();
        var vm = MakeViewModel([]);
        vm.FilterText = "nomatch";

        await vm.ApplyFilterAsync(0);

        Assert.True(vm.IsFilterActive);
        Assert.Equal("当前过滤无命中", vm.StatusText);
        Assert.DoesNotContain("Esc", vm.StatusText);
        Assert.DoesNotContain("按", vm.StatusText);
    }

    [Fact]
    public async Task CaptureZeroHitsShowsHint()
    {
        using var scope = new TempScope();
        var vm = MakeViewModel([]);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FilterText = "nomatch";

        await vm.ApplyFilterAsync(0);

        Assert.True(vm.IsFilterActive);
        Assert.Equal("当前过滤无命中", vm.StatusText);
    }

    /// <summary>命中非零时不提示（消息区保持装载完成 / 采集状态）。</summary>
    [Fact]
    public async Task HitsSuppressHint()
    {
        using var scope = new TempScope();
        var vm = MakeViewModel([1, 3]);
        vm.FilterText = "hit";

        await vm.ApplyFilterAsync(0);

        Assert.NotEqual("当前过滤无命中", vm.StatusText);
    }

    /// <summary>复制反馈优先于提示（spec 复制反馈不覆盖计数、消息区承担临时信息）。</summary>
    [Fact]
    public async Task CopyFeedbackStillWinsOverHint()
    {
        using var scope = new TempScope();
        var vm = MakeViewModel([]);
        vm.FilterText = "nomatch";
        await vm.ApplyFilterAsync(0);

        vm.ShowCopied(3);

        Assert.Equal("已复制 3 行", vm.StatusText);
    }

    /// <summary>「仅看标记」交集为空且源无标记：给「无标记」提示而不是「过滤无命中」。</summary>
    [Fact]
    public async Task MarkedOnlyNoMarksShowsOwnHint()
    {
        using var scope = new TempScope();
        var vm = MakeViewModel([1, 3], new Store());
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FilterText = "hit";

        await vm.SetMarkedOnlyAsync(true, 0);

        Assert.True(vm.MarkedOnly);
        Assert.Equal("当前源没有标记行", vm.StatusText);
    }

    /// <summary>交集为空但源有标记（均未命中）：按过滤无命中提示。</summary>
    [Fact]
    public async Task MarkedOnlyEmptyIntersectionShowsNoHitsHint()
    {
        using var scope = new TempScope();
        var store = new Store();
        store.Mark(2);   // 非命中行
        var vm = MakeViewModel([1, 3], store);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FilterText = "hit";

        await vm.SetMarkedOnlyAsync(true, 0);

        Assert.Equal("当前过滤无命中", vm.StatusText);
    }
}
