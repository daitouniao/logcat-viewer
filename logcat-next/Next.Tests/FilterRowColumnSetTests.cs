using Xunit;
using Next.App.Controls;
using Next.App.Services;

namespace Next.Tests;

/// <summary>
/// 过滤行结构化控件按列集排布（本 change 任务 2.3）：DLT 列集不含 pid/tid 时对应输入框
/// 不呈现且其余控件按新列起点对齐（不错位），切回 logcat 列集恢复呈现（spec 条件输入可用性）。
/// 决策逻辑在 FilterRowLayout.PlaceFor（纯函数），视图层只套用结果。
/// </summary>
public class FilterRowColumnSetTests
{
    static FilterPlacement Place(ColumnLayout layout, string columnId) =>
        FilterRowLayout.PlaceFor(layout, columnId, LogCanvas.TextPadding);

    [Fact]
    public void DltColumnSetHidesPidTidAndTag()
    {
        var layout = new ColumnLayout(ColumnLayout.DltDataColumns);

        Assert.False(Place(layout, "pid").Visible);
        Assert.False(Place(layout, "tid").Visible);
        Assert.False(Place(layout, "tag").Visible);
        Assert.True(Place(layout, "time").Visible);
        Assert.True(Place(layout, "level").Visible);
        foreach (var id in new[] { "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid" })
        {
            Assert.True(Place(layout, id).Visible, id);
        }
    }

    /// <summary>DLT 下八个新控件与时间/级别控件都按各自列起点对齐（不错位）。</summary>
    [Fact]
    public void FilterRow_dlt_controls_aligned()
    {
        var layout = new ColumnLayout(ColumnLayout.DltDataColumns);

        foreach (var id in ColumnLayout.DltDataColumns)
        {
            var placement = Place(layout, id);
            Assert.True(placement.Visible, id);
            Assert.Equal(LogCanvas.TextPadding + layout.Start(layout.IndexOf(id)), placement.Left);
            Assert.Equal(layout.Widths[layout.IndexOf(id)], placement.Width);
        }
    }

    /// <summary>各格式只呈现自身声明维度：DLT 无 pid/tid/tag，logcat 无 DLT 八维。</summary>
    [Fact]
    public void FilterRow_hides_absent_dimensions()
    {
        var dlt = new ColumnLayout(ColumnLayout.DltDataColumns);
        var logcat = ColumnLayout.LogcatDefault();

        foreach (var id in new[] { "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid" })
        {
            Assert.False(Place(logcat, id).Visible, id);
        }
        Assert.False(Place(dlt, "pid").Visible);
        Assert.False(Place(dlt, "tag").Visible);
    }

    /// <summary>拖动列宽后控件位置与宽度跟随新列宽（同源于 ColumnLayout）。</summary>
    [Fact]
    public void FilterRow_follows_column_resize()
    {
        var layout = new ColumnLayout(ColumnLayout.DltDataColumns);
        var before = Place(layout, "ctid");
        var index = layout.IndexOf("ctid");

        Assert.True(layout.SetWidth(layout.IndexOf("ecu"), 120, 2000));

        var after = Place(layout, "ctid");
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Left + 50, after.Left);
        Assert.Equal(LogCanvas.TextPadding + layout.Start(index), after.Left);
    }

    /// <summary>可见控件左缘 = 内边距 + 对应列起点、宽 = 列宽：与自绘列对齐不错位。</summary>
    [Fact]
    public void VisibleControlsAlignToColumnStarts()
    {
        var layout = new ColumnLayout(["time", "level", "tag"]);

        var time = Place(layout, "time");
        Assert.Equal(LogCanvas.TextPadding + layout.Start(layout.IndexOf("time")), time.Left);
        Assert.Equal(layout.Widths[layout.IndexOf("time")], time.Width);

        var tag = Place(layout, "tag");
        Assert.Equal(LogCanvas.TextPadding + layout.Start(layout.IndexOf("tag")), tag.Left);
        Assert.Equal(layout.Widths[layout.IndexOf("tag")], tag.Width);
    }

    [Fact]
    public void SwitchingBackToLogcatRestoresPidAndTid()
    {
        var dlt = new ColumnLayout(["time", "level", "tag"]);
        Assert.False(Place(dlt, "pid").Visible);

        var logcat = ColumnLayout.LogcatDefault();
        var pid = Place(logcat, "pid");
        Assert.True(pid.Visible);
        Assert.Equal(LogCanvas.TextPadding + logcat.Start(logcat.IndexOf("pid")), pid.Left);
        Assert.Equal(logcat.Widths[logcat.IndexOf("pid")], pid.Width);
        Assert.True(Place(logcat, "tid").Visible);
    }

    /// <summary>未知维度 id 与缺失列一致：不呈现，不抛错。</summary>
    [Fact]
    public void UnknownDimensionIsHidden()
    {
        var layout = ColumnLayout.LogcatDefault();

        Assert.False(Place(layout, "custom").Visible);
    }
}
