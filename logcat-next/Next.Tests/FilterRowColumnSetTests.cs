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
    public void DltColumnSetHidesPidAndTid()
    {
        var layout = new ColumnLayout(["time", "level", "tag"]);

        Assert.False(Place(layout, "pid").Visible);
        Assert.False(Place(layout, "tid").Visible);
        Assert.True(Place(layout, "time").Visible);
        Assert.True(Place(layout, "level").Visible);
        Assert.True(Place(layout, "tag").Visible);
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
