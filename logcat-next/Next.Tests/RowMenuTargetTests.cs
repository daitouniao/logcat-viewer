using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>目标行取值判定（tasks 2.1）：标签非空、进程 / 线程号非负。</summary>
public class RowMenuTargetTests
{
    [Fact]
    public void TagRequiresNonEmpty()
    {
        Assert.False(new RowMenuTarget(null, 1, 2).HasTag);
        Assert.False(new RowMenuTarget("", 1, 2).HasTag);
        Assert.False(new RowMenuTarget("   ", 1, 2).HasTag);
        Assert.True(new RowMenuTarget("MyTag", 1, 2).HasTag);
    }

    [Fact]
    public void PidTidRequireNonNegative()
    {
        Assert.True(new RowMenuTarget(null, 0, 0).HasPid);
        Assert.True(new RowMenuTarget(null, 0, 0).HasTid);
        Assert.False(new RowMenuTarget(null, -1, 0).HasPid);
        Assert.False(new RowMenuTarget(null, 0, -1).HasTid);
    }

    /// <summary>负进程号（DLT 合成行）不出现该项：可用维度里没有 PID。</summary>
    [Fact]
    public void NegativePidHidesItem()
    {
        var target = new RowMenuTarget("MyTag", -1, 42);

        Assert.Equal(
            new[] { RowMenuFilterDimension.Tag, RowMenuFilterDimension.Tid },
            target.FilterDimensions.ToArray());

        var items = RowMenuLayout.Build(target, textFilterEnabled: true, marksEnabled: true,
            targetMarked: false, selectionCount: 0);
        Assert.DoesNotContain(items, item => item.Kind == RowMenuItemKind.FilterByPid);
        Assert.Contains(items, item => item.Kind == RowMenuItemKind.FilterByTid);
    }

    /// <summary>取值文本原样写入：标签不归一，数值按十进制（不补零、不带进制前缀）。</summary>
    [Fact]
    public void ValuesAreWrittenVerbatim()
    {
        var target = new RowMenuTarget("  MyTag  ", 300, 0);

        Assert.Equal("  MyTag  ", target.ValueOf(RowMenuFilterDimension.Tag));
        Assert.Equal("300", target.ValueOf(RowMenuFilterDimension.Pid));
        Assert.Equal("0", target.ValueOf(RowMenuFilterDimension.Tid));
    }
}
