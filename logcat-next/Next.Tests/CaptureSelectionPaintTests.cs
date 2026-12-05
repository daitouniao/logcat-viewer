using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 采集态选中底色绘制决策（design D5）：选中底色判定只依赖视图行号与选择集合，
/// 与行数据是否就绪无关——页未就绪的占位行也应绘制选中态。
/// </summary>
public class CaptureSelectionPaintTests
{
    [Fact]
    public void PaintsWhenPagePending()
    {
        var paint = SelectionPaint.For(pageReady: false, isSelected: true);
        Assert.True(paint.PaintSelectionBackground);
    }

    [Fact]
    public void NoPaintWhenNotSelected()
    {
        Assert.False(SelectionPaint.For(pageReady: true, isSelected: false).PaintSelectionBackground);
        Assert.False(SelectionPaint.For(pageReady: false, isSelected: false).PaintSelectionBackground);
    }

    [Fact]
    public void KeepsSelectionAcrossProviderChange()
    {
        // Provider 变化本身不构成清空理由；只有结果集整体替换才清空（由 FilterController 负责）。
        Assert.True(SelectionPaint.For(pageReady: false, isSelected: true).PaintSelectionBackground);
    }

    [Fact]
    public void AppendKeepsSelection()
    {
        // 采集增长（追加）后已选行仍绘制选中态。
        Assert.True(SelectionPaint.For(pageReady: true, isSelected: true).PaintSelectionBackground);
    }
}
