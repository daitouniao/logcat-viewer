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

    /// <summary>已保存的旧列宽值不迁移，仍按用户记录使用（design D2）；记录按列标识取值。</summary>
    [Fact]
    public void StoredWidthNotMigrated()
    {
        var layout = new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new Dictionary<string, double>
            {
                ["row"] = 72, ["time"] = 128, ["pid"] = 68, ["tid"] = 68, ["level"] = 30, ["tag"] = 200,
            });
        Assert.Equal(72, layout.Widths[0]);
    }

    /// <summary>低于最小值但为正值的记录截到该列最小值（spec app-storage 容错读取）。</summary>
    [Fact]
    public void StoredWidthBelowMinClampsToMin()
    {
        var layout = new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new Dictionary<string, double>
            {
                ["row"] = 10, ["time"] = 128, ["pid"] = 68, ["tid"] = 68, ["level"] = 30, ["tag"] = 200,
            });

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
        var layout = new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new Dictionary<string, double>
            {
                ["row"] = 1, ["time"] = 1, ["pid"] = 1, ["tid"] = 1, ["level"] = 1, ["tag"] = 1,
            });

        Assert.Equal(new double[] { 68, 80, 48, 48, 24, 60 }, layout.Widths);
    }

    /// <summary>非数值 / 非正值的列按默认宽处理，其余列照常恢复（spec 容错读取）。</summary>
    [Fact]
    public void InvalidStoredEntriesFallBackPerColumn()
    {
        var layout = new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new Dictionary<string, double>
            {
                ["row"] = 0, ["time"] = 200, ["pid"] = -5, ["tid"] = double.NaN, ["level"] = 40,
            });

        var defaults = ColumnLayout.LogcatDefault().Widths;
        Assert.Equal(defaults[0], layout.Widths[0]);
        Assert.Equal(200, layout.Widths[1]);
        Assert.Equal(defaults[2], layout.Widths[2]);
        Assert.Equal(defaults[3], layout.Widths[3]);
        Assert.Equal(40, layout.Widths[4]);
        Assert.Equal(defaults[5], layout.Widths[5]);
    }

    [Fact]
    public void MissingStoredWidthsFallBackToDefaults()
    {
        var expected = ColumnLayout.LogcatDefault().Widths;
        Assert.Equal(expected, new ColumnLayout(ColumnLayout.LogcatDataColumns, null).Widths);
        Assert.Equal(expected, new ColumnLayout(
            ColumnLayout.LogcatDataColumns,
            new Dictionary<string, double>()).Widths);
    }

    /// <summary>DLT 时间戳列按参数表取默认宽 140、最小宽 100（本 change 任务 2.1）。</summary>
    [Fact]
    public void DltColumnLayout_timestamp_default_width()
    {
        var layout = new ColumnLayout(ColumnLayout.DltDataColumns);

        Assert.Equal(140, layout.Widths[layout.IndexOf("timestamp")]);
        layout.SetWidth(layout.IndexOf("timestamp"), 1, 4000);
        Assert.Equal(100, layout.Widths[layout.IndexOf("timestamp")]);
    }

    /// <summary>全部数据列隐藏时只呈现序号列，不抛错（spec 全部数据列隐藏）。</summary>
    [Fact]
    public void EmptyDataColumnsYieldRowColumnOnly()
    {
        var layout = new ColumnLayout([], includeMessage: false);

        Assert.Equal(1, layout.FixedColumnCount);
        Assert.Equal(1, layout.ColumnCount);
        Assert.False(layout.HasMessage);
        Assert.Equal([ColumnLayout.RowColumnId], layout.ColumnIds);
    }
}
