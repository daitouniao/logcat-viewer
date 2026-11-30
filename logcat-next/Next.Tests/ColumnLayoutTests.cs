using Xunit;
using Next.App.Controls;
using Next.App.Services;

namespace Next.Tests;

/// <summary>列宽布局（tasks 2.1）：默认起点、拖动限位与无效记录回退，全部无 UI 依赖。</summary>
public class ColumnLayoutTests
{
    [Fact]
    public void DefaultStartsArePrefixSums()
    {
        var layout = new ColumnLayout();
        double[] expected = { 0, 78, 206, 274, 342, 372, 572 };

        Assert.Equal(ColumnLayout.ColumnCount, expected.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], layout.Start(i));
        }
    }

    [Fact]
    public void StartsFollowPrefixSumsAfterDrag()
    {
        var layout = new ColumnLayout();
        Assert.True(layout.SetWidth(1, 200, 1200));

        for (var i = 0; i < ColumnLayout.ColumnCount; i++)
        {
            var expected = 0d;
            for (var j = 0; j < i; j++)
            {
                expected += layout.Widths[j];
            }
            Assert.Equal(expected, layout.Start(i));
        }
        Assert.Equal(78, layout.Start(1));
        Assert.Equal(278, layout.Start(2));
    }

    /// <summary># 列默认与最小宽度为崩溃角标槽位留出空间（design D2）。</summary>
    [Fact]
    public void DefaultNumberWidthFitsBadgeSlot()
    {
        Assert.Equal(78, ColumnLayout.DefaultWidths[0]);
        Assert.Equal(53, ColumnLayout.MinWidths[0]);
        Assert.True(ColumnLayout.MinWidths[0] > LogCanvas.NumberTextInset);
    }

    /// <summary>已保存的旧列宽值不迁移，仍按用户记录使用（design D2）。</summary>
    [Fact]
    public void StoredWidthNotMigrated()
    {
        var layout = new ColumnLayout(new double[] { 62, 128, 68, 68, 30, 200 });
        Assert.Equal(62, layout.Widths[0]);
    }

    /// <summary>行号数字与 # 列表头共用角标槽位后的同一起点（design D2）。</summary>
    [Fact]
    public void HeaderAndNumberStartShiftedByBadgeSlot()
    {
        Assert.Equal(LogCanvas.TextPadding + LogCanvas.BadgeSlotWidth, LogCanvas.NumberTextInset);
        Assert.Equal(13, LogCanvas.BadgeSlotWidth);
    }

    [Fact]
    public void OnlyLeftColumnChangesOnDrag()
    {
        var layout = new ColumnLayout();
        var before = layout.Widths.ToArray();

        Assert.True(layout.SetWidth(2, 120, 1200));

        for (var i = 0; i < ColumnLayout.FixedColumnCount; i++)
        {
            Assert.Equal(i == 2 ? 120 : before[i], layout.Widths[i]);
        }
    }

    [Fact]
    public void DragClampsToMinWidth()
    {
        var layout = new ColumnLayout();

        Assert.True(layout.SetWidth(1, 10, 1200));

        Assert.Equal(ColumnLayout.MinWidths[1], layout.Widths[1]);
    }

    [Fact]
    public void DragStopsBeforeMessageBelowMin()
    {
        var layout = new ColumnLayout();

        Assert.True(layout.SetWidth(5, 5000, 800));

        Assert.Equal(800 - ColumnLayout.MessageMinWidth, layout.FixedWidth);
        Assert.Equal(ColumnLayout.MessageMinWidth, layout.MessageWidth(800));
    }

    [Fact]
    public void MessageWidthNeverNegative()
    {
        var layout = new ColumnLayout();

        Assert.Equal(0, layout.MessageWidth(100));
        Assert.Equal(0, layout.MessageWidth(0));
        Assert.Equal(0, layout.MessageWidth(layout.FixedWidth));
    }

    [Fact]
    public void PositiveWidthsBelowMinAreClamped()
    {
        var normalized = ColumnLayout.NormalizeStored(new double[] { 1, 1, 1, 1, 1, 1 });

        Assert.NotNull(normalized);
        Assert.Equal(ColumnLayout.MinWidths, normalized!);
    }

    [Fact]
    public void InvalidStoredWidthsFallBackToDefaults()
    {
        Assert.Equal(ColumnLayout.DefaultWidths, new ColumnLayout(null).Widths);
        Assert.Equal(ColumnLayout.DefaultWidths, new ColumnLayout(new double[] { 62, 128, 68 }).Widths);
        Assert.Equal(ColumnLayout.DefaultWidths, new ColumnLayout(new double[] { 62, 128, 68, 68, 30, 0 }).Widths);
        Assert.Equal(ColumnLayout.DefaultWidths, new ColumnLayout(new double[] { 62, 128, 68, 68, 30, -5 }).Widths);
        Assert.Equal(ColumnLayout.DefaultWidths, new ColumnLayout(new double[] { 62, 128, 68, 68, 30, double.NaN }).Widths);
    }
}
