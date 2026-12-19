using Next.App.Services;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>切字号按视口首行锚定滚动 + 命中行一致（tasks 4.2 / design D6）。</summary>
public class FontSizeViewportAnchorTests
{
    [Theory]
    [InlineData(9, 14, 500)]
    [InlineData(14, 9, 500)]
    [InlineData(10, 12, 1200)]
    public void AnchorRowStaysAtViewportTopAfterFontSizeChange(int oldSize, int newSize, long anchorRow)
    {
        var oldOffset = anchorRow * LogFontSizes.RowHeightFor(oldSize);
        var viewportHeight = 600.0;
        var rowCount = 5000L;

        var offset = FontSizeViewportAnchor.ComputeOffset(oldOffset, oldSize, newSize, rowCount, viewportHeight);

        Assert.Equal(anchorRow, FontSizeViewportAnchor.AnchorRow(offset, newSize));
        var hitRow = (long)(offset / LogFontSizes.RowHeightFor(newSize));
        Assert.Equal(anchorRow, hitRow);
    }

    [Fact]
    public void EmptyDocumentDoesNotThrow()
    {
        var offset = FontSizeViewportAnchor.ComputeOffset(300, 10, 14, 0, 600);

        Assert.Equal(0, offset);
        Assert.Equal(0, FontSizeViewportAnchor.AnchorRow(offset, 14));
    }

    [Fact]
    public void OutOfRangeAnchorIsClampedToContentEnd()
    {
        var offset = FontSizeViewportAnchor.ComputeOffset(99000, 10, 14, 100, 600);

        Assert.Equal(Math.Max(0, 100 * LogFontSizes.RowHeightFor(14) - 600), offset);
        Assert.True(offset >= 0);
    }

    [Fact]
    public void SmallDocumentClampsAnchorWithinScrollableRange()
    {
        var offset = FontSizeViewportAnchor.ComputeOffset(500 * 15, 10, 14, 20, 600);

        Assert.Equal(0, offset);
    }
}
