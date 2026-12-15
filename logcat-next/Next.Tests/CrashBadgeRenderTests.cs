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
        // 标记只影响行号文本，不影响角标判定；`#` 列 0 基显示 ord 原值
        Assert.Equal("● 4", CrashPaint.NumberLabel(marked: true, ord: 4));
    }

    /// <summary>`#` 列序号 0 基：首行显示 `0`，对齐官方查看器 Index 口径（本 change 任务 4.1/4.5）。</summary>
    [Fact]
    public void NumberLabelIsZeroBased()
    {
        Assert.Equal("0", CrashPaint.NumberLabel(marked: false, ord: 0));
        Assert.Equal("● 0", CrashPaint.NumberLabel(marked: true, ord: 0));
    }

    /// <summary>标记的崩溃行同时保留 ● 前缀与独立角标。</summary>
    [Fact]
    public void MarkedCrashRowKeepsBothPrefixes()
    {
        var paint = CrashPaint.For(1);
        var label = CrashPaint.NumberLabel(marked: true, ord: 9);

        Assert.Equal("N", paint.BadgeGlyph);
        Assert.StartsWith("● ", label);
        Assert.Equal("● 9", label);
    }
}
