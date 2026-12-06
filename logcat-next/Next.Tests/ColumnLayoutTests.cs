using Xunit;
using Next.App.Controls;
using Next.App.Services;

namespace Next.Tests;

/// <summary>
/// 列宽布局（本 change D1 参数化）：logcat 与 DLT 两种列集下的默认起点、拖动限位与
/// 无效记录回退，全部无 UI 依赖；列集按 id 驱动（IndexOf），列数不再硬编码。
/// </summary>
public class ColumnLayoutTests
{
    [Fact]
    public void LogcatDefaultStartsArePrefixSums()
    {
        var layout = ColumnLayout.LogcatDefault();
        double[] expected = { 0, 78, 206, 274, 342, 372, 572 };

        Assert.Equal(7, layout.ColumnCount);
        Assert.Equal(6, layout.FixedColumnCount);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], layout.Start(i));
        }
    }

    /// <summary>logcat 列 id 序按宿主既有界面呈现序（Time PID TID Lv Tag），与引擎契约序不同（design D1）。</summary>
    [Fact]
    public void LogcatColumnIdsFollowHostPresentationOrder()
    {
        var layout = ColumnLayout.LogcatDefault();

        Assert.Equal(
            new[] { ColumnLayout.RowColumnId, "time", "pid", "tid", "level", "tag" },
            layout.ColumnIds);
        Assert.Equal(5, layout.IndexOf("tag"));
        Assert.Equal(0, layout.IndexOf(ColumnLayout.RowColumnId));
        Assert.Equal(-1, layout.IndexOf("unknown"));
    }

    [Fact]
    public void DltColumnSetOmitsPidAndTid()
    {
        var layout = new ColumnLayout(["time", "level", "tag"]);

        Assert.Equal(5, layout.ColumnCount);
        Assert.Equal(4, layout.FixedColumnCount);
        Assert.Equal(
            new[] { ColumnLayout.RowColumnId, "time", "level", "tag" },
            layout.ColumnIds);
        Assert.Equal(-1, layout.IndexOf("pid"));
        Assert.Equal(-1, layout.IndexOf("tid"));
    }

    /// <summary>DLT 四列默认宽度沿用参数表中对应列的 logcat 现值（design D1 决策 C）。</summary>
    [Fact]
    public void DltDefaultsReuseLogcatValues()
    {
        var layout = new ColumnLayout(["time", "level", "tag"]);

        Assert.Equal(78, layout.Widths[0]);
        Assert.Equal(128, layout.Widths[layout.IndexOf("time")]);
        Assert.Equal(30, layout.Widths[layout.IndexOf("level")]);
        Assert.Equal(200, layout.Widths[layout.IndexOf("tag")]);
    }

    [Fact]
    public void StartsFollowPrefixSumsAfterDrag()
    {
        var layout = ColumnLayout.LogcatDefault();
        Assert.True(layout.SetWidth(1, 200, 1200));

        for (var i = 0; i < layout.ColumnCount; i++)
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
        var layout = ColumnLayout.LogcatDefault();

        Assert.Equal(78, layout.Widths[0]);
        Assert.True(ResolveMinWidthByDrag(layout, 0) > LogCanvas.NumberTextInset);
    }

    static double ResolveMinWidthByDrag(ColumnLayout layout, int index)
    {
        // 最小宽经拖拽钳制验证：往最小拖到底即得该列最小宽
        layout.SetWidth(index, 0.01, 4000);
        return layout.Widths[index];
    }

    /// <summary>已保存的旧列宽值不迁移，仍按用户记录使用（design D2）。</summary>
    [Fact]
    public void StoredWidthNotMigrated()
    {
        var layout = new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new double[] { 72, 128, 68, 68, 30, 200 });
        Assert.Equal(72, layout.Widths[0]);
    }

    /// <summary>低于最小值但为正值的记录截到该列最小值（spec app-storage 容错读取）。</summary>
    [Fact]
    public void StoredWidthBelowMinClampsToMin()
    {
        var layout = new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new double[] { 10, 128, 68, 68, 30, 200 });

        Assert.Equal(ColumnLayout.RowColumnMinWidth, layout.Widths[0]);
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
        var layout = ColumnLayout.LogcatDefault();
        var before = layout.Widths.ToArray();

        Assert.True(layout.SetWidth(2, 120, 1200));

        for (var i = 0; i < layout.FixedColumnCount; i++)
        {
            Assert.Equal(i == 2 ? 120 : before[i], layout.Widths[i]);
        }
    }

    [Fact]
    public void DragClampsToMinWidth()
    {
        var layout = ColumnLayout.LogcatDefault();
        var minTime = ResolveMinWidthByDrag(ColumnLayout.LogcatDefault(), 1);

        Assert.True(layout.SetWidth(1, 10, 1200));

        Assert.Equal(minTime, layout.Widths[1]);
        Assert.Equal(80, layout.Widths[1]);
    }

    [Fact]
    public void DltDragClampsToMinWidth()
    {
        var layout = new ColumnLayout(["time", "level", "tag"]);

        Assert.True(layout.SetWidth(layout.IndexOf("level"), 5, 1200));

        Assert.Equal(24, layout.Widths[layout.IndexOf("level")]);
    }

    [Fact]
    public void DragStopsBeforeMessageBelowMin()
    {
        var layout = ColumnLayout.LogcatDefault();

        Assert.True(layout.SetWidth(5, 5000, 800));

        Assert.Equal(800 - ColumnLayout.MessageMinWidth, layout.FixedWidth);
        Assert.Equal(ColumnLayout.MessageMinWidth, layout.MessageWidth(800));
    }

    [Fact]
    public void MessageWidthNeverNegative()
    {
        var layout = ColumnLayout.LogcatDefault();

        Assert.Equal(0, layout.MessageWidth(100));
        Assert.Equal(0, layout.MessageWidth(0));
        Assert.Equal(0, layout.MessageWidth(layout.FixedWidth));
    }

    [Fact]
    public void PositiveWidthsBelowMaxAreKept()
    {
        var normalized = ColumnLayout.NormalizeStored(new double[] { 1, 1, 1, 1, 1, 1 }, 6);

        Assert.NotNull(normalized);
        Assert.Equal(new double[] { 1, 1, 1, 1, 1, 1 }, normalized!);
    }

    [Fact]
    public void NormalizeStoredRejectsShapeMismatch()
    {
        Assert.Null(ColumnLayout.NormalizeStored(null, 6));
        Assert.Null(ColumnLayout.NormalizeStored(new double[] { 62, 128, 68 }, 6));
        Assert.Null(ColumnLayout.NormalizeStored(new double[] { 62, 128, 68, 68, 30, 0 }, 6));
        Assert.Null(ColumnLayout.NormalizeStored(new double[] { 62, 128, 68, 68, 30, -5 }, 6));
        Assert.Null(ColumnLayout.NormalizeStored(new double[] { 62, 128, 68, 68, 30, double.NaN }, 6));
    }

    [Fact]
    public void InvalidStoredWidthsFallBackToDefaults()
    {
        var expected = ColumnLayout.LogcatDefault().Widths;
        Assert.Equal(expected, new ColumnLayout(ColumnLayout.LogcatDataColumns, null).Widths);
        Assert.Equal(expected, new ColumnLayout(ColumnLayout.LogcatDataColumns, new double[] { 62, 128, 68 }).Widths);
        Assert.Equal(expected, new ColumnLayout(ColumnLayout.LogcatDataColumns, new double[] { 62, 128, 68, 68, 30, 0 }).Widths);
    }

    [Fact]
    public void EmptyDataColumnsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new ColumnLayout([]));
    }
}
