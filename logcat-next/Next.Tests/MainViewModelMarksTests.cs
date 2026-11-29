using Next.App.ViewModels;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 视图模型标记生命周期（tasks 2.3）：无文档不可用、装载后计数、成功 / 失败提示、
/// 装载复位与换文件后计数归零。
/// </summary>
public class MainViewModelMarksTests
{
    [Fact]
    public void NoDocumentMarksUnavailable()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());

        Assert.False(vm.MarksEnabled);
        Assert.Equal(0ul, vm.MarkCount);
        Assert.Null(vm.MarkView);
        Assert.Null(vm.ToggleMark(1));
    }

    [Fact]
    public void AttachExposesCountAndLabel()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        store.Marked.Add(2);
        store.Marked.Add(7);
        var vm = new MainViewModel(MarkTestSupport.Loc());

        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100, store);

        Assert.True(vm.MarksEnabled);
        Assert.Equal(2ul, vm.MarkCount);
        Assert.Equal("仅看标记 (2)", vm.MarkedOnlyText);
        Assert.Equal("[2]", vm.MarkedOnlyCheckText);
        Assert.NotNull(vm.MarkView);
    }

    [Fact]
    public void ToggleMarkShowsSuccessAndUpdatesCount()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100, store);

        Assert.True(vm.ToggleMark(5));

        Assert.Equal(1ul, vm.MarkCount);
        Assert.Contains("已标记第 6 行", vm.StatusText);
    }

    [Fact]
    public void ToggleMarkFailureKeepsStateAndShowsMessage()
    {
        var store = new MarkTestSupport.FakeMarkStore { ThrowOnWrite = true };
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100, store);

        Assert.Null(vm.ToggleMark(5));

        Assert.Equal(0ul, vm.MarkCount);
        Assert.Equal("标记失败", vm.StatusText);
    }

    [Fact]
    public void ResetForLoadDisablesMarks()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        store.Marked.Add(1);
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100, store);

        vm.ResetForLoad();

        Assert.False(vm.MarksEnabled);
        Assert.Equal(0ul, vm.MarkCount);
        Assert.Null(vm.MarkView);
    }

    [Fact]
    public void ChangingFileResetsCount()
    {
        var first = new MarkTestSupport.FakeMarkStore();
        first.Marked.Add(1);
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100, first);

        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 50 }, 50,
            new MarkTestSupport.FakeMarkStore());

        Assert.Equal(0ul, vm.MarkCount);
        Assert.Equal("仅看标记 (0)", vm.MarkedOnlyText);
        Assert.Equal("[0]", vm.MarkedOnlyCheckText);
    }
}
