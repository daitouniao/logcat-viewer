using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>过滤行输入框宽度（tasks 4.5）：常规、窄窗钳制、列宽变化。</summary>
public class FilterRowLayoutTests
{
    const double Padding = 8;

    [Fact]
    public void NormalWidthCoversMessageBody()
    {
        var width = FilterRowLayout.ComputeInputWidth(
            availableWidth: 1200, fixedWidth: 556, textPadding: Padding);

        Assert.Equal(636, width);
    }

    [Fact]
    public void NarrowWindowClampsToZero()
    {
        var width = FilterRowLayout.ComputeInputWidth(
            availableWidth: 500, fixedWidth: 556, textPadding: Padding);

        Assert.Equal(0, width);
    }

    [Fact]
    public void WiderFixedColumnsShrinkInput()
    {
        var narrow = FilterRowLayout.ComputeInputWidth(1200, 500, Padding);
        var wide = FilterRowLayout.ComputeInputWidth(1200, 600, Padding);

        Assert.Equal(100, narrow - wide);
    }
}
