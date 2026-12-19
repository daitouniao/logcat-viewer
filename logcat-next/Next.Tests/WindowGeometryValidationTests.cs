using Next.App.Services;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>几何校验纯函数逐场景断言（tasks 2.1 / spec next/desktop-integration）。</summary>
public class WindowGeometryValidationTests
{
    static readonly DisplayArea Primary = new(new GeometryRect(0, 0, 1920, 1040), 1.0, true);
    static readonly DisplayArea[] Single = [Primary];

    static WindowGeometrySettings Candidate(double x, double y, double w, double h, bool maximized = false) =>
        new() { X = x, Y = y, Width = w, Height = h, Maximized = maximized };

    [Fact]
    public void NullCandidateFallsBackToTwoThirdsPrimaryWorkArea()
    {
        var result = WindowGeometryResolver.Resolve(null, Single, 1.0);

        Assert.True(result.FellBack);
        Assert.False(result.Maximized);
        Assert.Equal(1280, result.Rect.Width);
        Assert.Equal(1040 * 2.0 / 3.0, result.Rect.Height, precision: 6);
        Assert.Equal(320, result.Rect.X);
        Assert.Equal((1040 - result.Rect.Height) / 2.0, result.Rect.Y, precision: 6);
    }

    [Fact]
    public void ValidRecordIsRestoredWithMaximizedFlag()
    {
        var result = WindowGeometryResolver.Resolve(Candidate(120, 80, 1000, 700, true), Single, 1.0);

        Assert.False(result.FellBack);
        Assert.True(result.Maximized);
        Assert.Equal(new GeometryRect(120, 80, 1000, 700), result.Rect);
    }

    [Fact]
    public void MissingMonitorFallsBackToDefault()
    {
        // 记录位于已断开的负坐标副屏，与当前主屏完全不相交
        var result = WindowGeometryResolver.Resolve(Candidate(-1800, 100, 900, 650), Single, 1.0);

        Assert.True(result.FellBack);
        Assert.False(result.Maximized);
        Assert.Equal(WindowGeometryResolver.DefaultRect(Single), result.Rect);
    }

    [Fact]
    public void OffScreenRectFallsBackToDefault()
    {
        var result = WindowGeometryResolver.Resolve(Candidate(3000, 2000, 900, 650), Single, 1.0);

        Assert.True(result.FellBack);
        Assert.Equal(WindowGeometryResolver.DefaultRect(Single), result.Rect);
    }

    [Theory]
    [InlineData(200, 600)]
    [InlineData(900, 120)]
    [InlineData(0, 600)]
    public void TooSmallRectFallsBackToDefault(double width, double height)
    {
        var result = WindowGeometryResolver.Resolve(Candidate(100, 100, width, height), Single, 1.0);

        Assert.True(result.FellBack);
        Assert.Equal(WindowGeometryResolver.DefaultRect(Single), result.Rect);
    }

    [Fact]
    public void PartiallyOutOfBoundsRectIsClampedIntoDisplay()
    {
        var result = WindowGeometryResolver.Resolve(Candidate(1700, 900, 900, 650), Single, 1.0);

        Assert.False(result.FellBack);
        Assert.Equal(1920 - 900, result.Rect.X);
        Assert.Equal(1040 - 650, result.Rect.Y);
        Assert.Equal(900, result.Rect.Width);
        Assert.Equal(650, result.Rect.Height);
    }

    [Fact]
    public void CrossScalingRestorationMapsRelativePositionAndVisibleSize()
    {
        // 记录来自右侧 1.5 倍缩放副屏（DIP 工作区 1920,0,1280×720），现恢复到 1.0 主屏（1920×1040）
        DisplayArea[] displays =
        [
            Primary,
            new DisplayArea(new GeometryRect(1920, 0, 1280, 720), 1.5, false),
        ];
        var result = WindowGeometryResolver.Resolve(Candidate(2048, 72, 640, 360), displays, 1.0);

        Assert.False(result.FellBack);
        Assert.Equal(192, result.Rect.X);
        Assert.Equal(104, result.Rect.Y);
        Assert.Equal(960, result.Rect.Width);
        Assert.Equal(520, result.Rect.Height);
        Assert.True(result.Rect.Intersects(Primary.WorkingAreaDip));
        Assert.True(result.Rect.Right <= Primary.WorkingAreaDip.Right);
        Assert.True(result.Rect.Bottom <= Primary.WorkingAreaDip.Bottom);
    }

    [Fact]
    public void EmptyDisplaysYieldSafeDefault()
    {
        var result = WindowGeometryResolver.Resolve(Candidate(100, 100, 800, 600), [], 1.0);

        Assert.True(result.FellBack);
        Assert.Equal(new GeometryRect(0, 0, 1200, 720), result.Rect);
    }
}
