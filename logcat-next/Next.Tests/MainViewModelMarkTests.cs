using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 标记导航（tasks 4.4）：目标行、无结果提示、过滤视图拒绝。
/// </summary>
public class MainViewModelMarkTests
{
    sealed class Query : IQueryPageSource, IDisposable
    {
        public ulong RowCount => 1;

        public long? Resolve(long docRow) => 0;

        public LogcorePage GetPage(long start, int count) =>
            new([new LogcorePageRow { Ord = 0 }], 0);

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;

        public void Dispose() { }
    }

    static MainViewModel MakeViewModel(MarkTestSupport.FakeMarkStore store)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), _ => new Query());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 1000 }, 1000, store);
        return vm;
    }

    [Fact]
    public void NavigateReturnsSourceRowAndForwardsAnchor()
    {
        var store = new MarkTestSupport.FakeMarkStore { NextResult = 30, PrevResult = 80 };
        var vm = MakeViewModel(store);

        Assert.Equal(30, vm.NavigateMark(forward: true, anchor: 10));
        Assert.Equal(10, store.LastAnchor);
        Assert.Equal(80, vm.NavigateMark(forward: false, anchor: 100));
        Assert.Equal(100, store.LastAnchor);
    }

    [Fact]
    public void NoNextLeavesViewAndShowsMessage()
    {
        var vm = MakeViewModel(new MarkTestSupport.FakeMarkStore { NextResult = -1 });

        Assert.Null(vm.NavigateMark(forward: true, anchor: 10));
        Assert.Equal("没有更多标记", vm.StatusText);
    }

    [Fact]
    public void NoPrevLeavesViewAndShowsMessage()
    {
        var vm = MakeViewModel(new MarkTestSupport.FakeMarkStore { PrevResult = -1 });

        Assert.Null(vm.NavigateMark(forward: false, anchor: 10));
        Assert.Equal("没有更早的标记", vm.StatusText);
    }

    [Fact]
    public async Task FilterActiveRejectsNavigation()
    {
        var vm = MakeViewModel(new MarkTestSupport.FakeMarkStore { NextResult = 30 });
        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);

        Assert.Null(vm.NavigateMark(forward: true, anchor: 10));
        Assert.Equal("过滤视图中不可用", vm.StatusText);
    }

    [Fact]
    public void NoDocumentNavigationUnavailable()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());

        Assert.Null(vm.NavigateMark(forward: true, anchor: 0));
    }

    /// <summary>菜单读标记状态与画布同口径：存储优先（tasks 2.3）。</summary>
    [Fact]
    public void MenuSeesMarkStateFromStore()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        store.Marked.Add(120);
        var vm = MakeViewModel(store);

        Assert.True(vm.IsMarked(120, pageFlag: false));   // 存储命中，页快照过期为 false
        Assert.False(vm.IsMarked(121, pageFlag: false));
    }

    /// <summary>存储读失败时回退页标记（与画布同口径，不打断菜单）。</summary>
    [Fact]
    public void MenuFallsBackToPageFlagWhenStoreUnavailable()
    {
        var vm = MakeViewModel(new MarkTestSupport.FakeMarkStore { ThrowOnRead = true });

        Assert.True(vm.IsMarked(5, pageFlag: true));
        Assert.False(vm.IsMarked(5, pageFlag: false));
    }
}
