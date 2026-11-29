using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>标记目标行解析（tasks 4.3）：锚点 → 选择集首行 → 视口首行。</summary>
public class MarkTargetTests
{
    [Fact]
    public void AnchorInSelectionWins()
    {
        Assert.Equal(5, MarkTarget.Resolve(5, anchorInSelection: true, firstSelectedRow: 3, firstVisibleRow: 100));
    }

    /// <summary>锚点被 Ctrl 单击取消后不在选择集内：取选择集首行。</summary>
    [Fact]
    public void AnchorOutsideSelectionUsesFirstSelected()
    {
        Assert.Equal(3, MarkTarget.Resolve(5, anchorInSelection: false, firstSelectedRow: 3, firstVisibleRow: 100));
    }

    [Fact]
    public void NoSelectionUsesFirstVisibleRow()
    {
        Assert.Equal(100, MarkTarget.Resolve(null, anchorInSelection: false, firstSelectedRow: null, firstVisibleRow: 100));
    }

    [Fact]
    public void NullAnchorWithSelectionUsesFirstSelected()
    {
        Assert.Equal(7, MarkTarget.Resolve(null, anchorInSelection: false, firstSelectedRow: 7, firstVisibleRow: 100));
    }

    /// <summary>双击命中判定：左闭右开，落在行号列右边界内才算。</summary>
    [Fact]
    public void RowNumberColumnHitTestIsHalfOpen()
    {
        Assert.True(MarkTarget.IsRowNumberColumn(0, 62));
        Assert.True(MarkTarget.IsRowNumberColumn(61.9, 62));
        Assert.False(MarkTarget.IsRowNumberColumn(62, 62));
        Assert.False(MarkTarget.IsRowNumberColumn(-1, 62));
    }
}
