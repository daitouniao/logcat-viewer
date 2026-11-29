using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 标记控制层（tasks 2.2）：打标与取消、实时读与回退、导航哨兵、计数刷新、异常不吞。
/// </summary>
public class MarkControllerTests
{
    [Fact]
    public void ToggleMarksAndUnmarksAndRefreshesCount()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var controller = new MarkController(store);
        var raised = 0;
        controller.Changed += () => raised++;

        Assert.True(controller.Toggle(5));
        Assert.True(controller.IsMarked(5, false));
        Assert.Equal(1ul, controller.Count);

        Assert.False(controller.Toggle(5));
        Assert.False(controller.IsMarked(5, false));
        Assert.Equal(0ul, controller.Count);
        Assert.Equal(2, raised);
    }

    /// <summary>源可用时读实时位，覆盖页快照里可能滞后的标记位。</summary>
    [Fact]
    public void LiveBitOverridesPageFlag()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        store.Marked.Add(3);
        var controller = new MarkController(store);

        Assert.True(controller.IsMarked(3, false));
        Assert.False(controller.IsMarked(4, true));
    }

    /// <summary>源读取异常时回退页快照，不打断渲染。</summary>
    [Fact]
    public void FallsBackToPageFlagWhenReadFails()
    {
        var store = new MarkTestSupport.FakeMarkStore { ThrowOnRead = true };
        var controller = new MarkController(store);

        Assert.True(controller.IsMarked(3, true));
        Assert.False(controller.IsMarked(3, false));
    }

    [Fact]
    public void NavigationReturnsMinusOneWhenNoResult()
    {
        var controller = new MarkController(new MarkTestSupport.FakeMarkStore());

        Assert.Equal(-1, controller.TryNext(10));
        Assert.Equal(-1, controller.TryPrev(10));
    }

    [Fact]
    public void NavigationForwardsAnchorAndReturnsTarget()
    {
        var store = new MarkTestSupport.FakeMarkStore { NextResult = 30, PrevResult = 8 };
        var controller = new MarkController(store);

        Assert.Equal(30, controller.TryNext(10));
        Assert.Equal(10, store.LastAnchor);
        Assert.Equal(8, controller.TryPrev(10));
    }

    /// <summary>写入失败必须上抛给调用方转成状态栏提示，不在控制层吞掉。</summary>
    [Fact]
    public void TogglePropagatesStoreFailure()
    {
        var store = new MarkTestSupport.FakeMarkStore { ThrowOnWrite = true };
        var controller = new MarkController(store);

        Assert.Throws<InvalidOperationException>(() => controller.Toggle(1));
    }
}
