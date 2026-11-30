using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>崩溃行渲染决策（design D4）：底色与角标只由类别决定，叠加态不影响（tasks 3.3）。</summary>
public class CrashBadgeRenderTests
{
    /// <summary>非崩溃行不画角标、不铺崩溃底色。</summary>
    [Fact]
    public void NonCrashRowDrawsNoBadge()
    {
        var paint = CrashPaint.For(null);

        Assert.False(paint.IsCrash);
        Assert.Null(paint.RowBrushKey);
        Assert.Null(paint.BadgeGlyph);
    }

    /// <summary>崩溃行在选中且标记时角标判定仍成立（绘制顺序保证角标置顶）。</summary>
    [Fact]
    public void BadgeStillDecidedWhenSelectedAndMarked()
    {
        var paint = CrashPaint.For(0);

        Assert.True(paint.IsCrash);
        Assert.Equal("J", paint.BadgeGlyph);
        Assert.Equal("Crash.Java.Row", paint.RowBrushKey);
        // 标记只影响行号文本，不影响角标判定
        Assert.Equal("● 5", CrashPaint.NumberLabel(marked: true, ord: 4));
    }

    /// <summary>标记的崩溃行同时保留 ● 前缀与独立角标。</summary>
    [Fact]
    public void MarkedCrashRowKeepsBothPrefixes()
    {
        var paint = CrashPaint.For(1);
        var label = CrashPaint.NumberLabel(marked: true, ord: 9);

        Assert.Equal("N", paint.BadgeGlyph);
        Assert.StartsWith("● ", label);
        Assert.Equal("● 10", label);
    }
}
