using Next.App.Controls;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>字号→行高派生与画布不变量（tasks 4.1 / design D5）。</summary>
public class LogCanvasFontSizeTests
{
    [Theory]
    [InlineData(9, 14)]
    [InlineData(10, 15)]
    [InlineData(11, 16)]
    [InlineData(12, 17)]
    [InlineData(14, 19)]
    public void RowHeightDerivesFromFontSize(int fontSize, double expectedRowHeight)
    {
        Assert.Equal(expectedRowHeight, LogFontSizes.RowHeightFor(fontSize));
        Assert.Equal(expectedRowHeight, LogCanvas.RowHeightFor(fontSize));
    }

    [Fact]
    public void BaselineTwelveKeepsSeventeen()
    {
        Assert.Equal(17, LogFontSizes.RowHeightFor(12));
    }

    [Fact]
    public void CanvasConstantsDoNotVaryWithFontSize()
    {
        Assert.Equal(8, LogCanvas.TextPadding);
        Assert.Equal(13, LogCanvas.BadgeSlotWidth);
        Assert.Equal(21, LogCanvas.NumberTextInset);
        Assert.Equal(LogFontSizes.Default, 10);
        Assert.Equal([9, 10, 11, 12, 14], LogFontSizes.Allowed);
    }
}
