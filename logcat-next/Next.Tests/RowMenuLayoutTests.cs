using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 菜单项组成与过滤改写（tasks 2.2 / 3.1 / 3.2）：顺序、取值缺失隐藏、门控置灰、
/// 分隔符、复制行数，以及过滤动作的文本替换与排除开关清除。
/// </summary>
public class RowMenuLayoutTests
{
    static RowMenuTarget FullTarget() => new("MyTag", 300, 400);

    static IReadOnlyList<RowMenuItem> Build(RowMenuTarget? target, bool textFilterEnabled = true,
        bool marksEnabled = true, bool targetMarked = false, long selectionCount = 0) =>
        RowMenuLayout.Build(target, textFilterEnabled, marksEnabled, targetMarked, selectionCount);

    [Fact]
    public void OrderIsStable()
    {
        var kinds = Build(FullTarget(), selectionCount: 2).Select(item => item.Kind).ToArray();

        Assert.Equal(
        [
            RowMenuItemKind.CopyOriginal,
            RowMenuItemKind.CopyAsTable,
            RowMenuItemKind.Separator,
            RowMenuItemKind.FilterByTag,
            RowMenuItemKind.FilterByPid,
            RowMenuItemKind.FilterByTid,
            RowMenuItemKind.Separator,
            RowMenuItemKind.ToggleMark,
            RowMenuItemKind.ViewDetail,
        ], kinds);
    }

    [Fact]
    public void HiddenItemsWhenValueMissing()
    {
        var kinds = Build(new RowMenuTarget(null, -1, 400)).Select(item => item.Kind).ToArray();

        Assert.DoesNotContain(RowMenuItemKind.FilterByTag, kinds);
        Assert.DoesNotContain(RowMenuItemKind.FilterByPid, kinds);
        Assert.Contains(RowMenuItemKind.FilterByTid, kinds);
    }

    /// <summary>留白右键：只出现两项复制，行级动作一个都不出现。</summary>
    [Fact]
    public void BlankAreaOnlyCopies()
    {
        var kinds = Build(target: null).Select(item => item.Kind).ToArray();

        Assert.Equal([RowMenuItemKind.CopyOriginal, RowMenuItemKind.CopyAsTable], kinds);
    }

    /// <summary>过滤动作跟随文本条件门控；标记跟随标记门控；详情始终可用。</summary>
    [Fact]
    public void DisabledItemsFollowGates()
    {
        var items = Build(FullTarget(), textFilterEnabled: false, marksEnabled: false);

        Assert.All(items.Where(item => item.Kind is RowMenuItemKind.FilterByTag
                or RowMenuItemKind.FilterByPid or RowMenuItemKind.FilterByTid),
            item => Assert.False(item.Enabled));
        Assert.False(items.Single(item => item.Kind == RowMenuItemKind.ToggleMark).Enabled);
        Assert.True(items.Single(item => item.Kind == RowMenuItemKind.ViewDetail).Enabled);
    }

    [Fact]
    public void MarkLabelFollowsMarkState()
    {
        var unmarked = Build(FullTarget(), targetMarked: false)
            .Single(item => item.Kind == RowMenuItemKind.ToggleMark);
        var marked = Build(FullTarget(), targetMarked: true)
            .Single(item => item.Kind == RowMenuItemKind.ToggleMark);

        Assert.Equal(RowMenuLayout.MarkKey, unmarked.LabelKey);
        Assert.Equal(RowMenuLayout.UnmarkKey, marked.LabelKey);
    }

    /// <summary>分隔符只在两侧都有项时出现：行菜单与留白菜单都不出现首尾或连续分隔。</summary>
    [Fact]
    public void NoDanglingSeparators()
    {
        foreach (var items in new[] { Build(FullTarget()), Build(new RowMenuTarget(null, -1, -1)), Build(null) })
        {
            Assert.False(items[0].IsSeparator);
            Assert.False(items[^1].IsSeparator);
            for (var i = 1; i < items.Count; i++)
            {
                Assert.False(items[i].IsSeparator && items[i - 1].IsSeparator);
            }
        }
    }

    [Fact]
    public void CopyLabelsCarrySelectionCount()
    {
        var items = Build(FullTarget(), selectionCount: 3);

        Assert.Equal(3L, items[0].Args[0]);
        Assert.Equal(3L, items[1].Args[0]);
        Assert.True(items[0].Enabled);
        Assert.True(items[1].Enabled);
    }

    [Fact]
    public void CopyDisabledWithoutSelection()
    {
        var items = Build(FullTarget(), selectionCount: 0);

        Assert.Equal(0L, items[0].Args[0]);
        Assert.False(items[0].Enabled);
        Assert.False(items[1].Enabled);
    }

    /// <summary>过滤项文案带取值本身（占位参数即目标行取值）。</summary>
    [Fact]
    public void FilterLabelsCarryTargetValue()
    {
        var items = Build(FullTarget());

        Assert.Equal("MyTag", items.Single(item => item.Kind == RowMenuItemKind.FilterByTag).Args[0]);
        Assert.Equal("300", items.Single(item => item.Kind == RowMenuItemKind.FilterByPid).Args[0]);
        Assert.Equal("400", items.Single(item => item.Kind == RowMenuItemKind.FilterByTid).Args[0]);
    }

    [Fact]
    public void KeyboardTargetFallsBackToViewportTop()
    {
        Assert.Equal(100, RowMenuTarget.ResolveViewRow(null, false, null, 100, 1000));
        Assert.Equal(5, RowMenuTarget.ResolveViewRow(5, true, 3, 100, 1000));
        Assert.Equal(3, RowMenuTarget.ResolveViewRow(5, false, 3, 100, 1000));
        Assert.Null(RowMenuTarget.ResolveViewRow(null, false, null, 0, 0));
        Assert.Null(RowMenuTarget.ResolveViewRow(null, false, null, 10, 10));
    }

    [Fact]
    public void FilterActionClearsExclude()
    {
        var before = RowMenuFilterState.Empty with { PidText = "100 200", PidExclude = true };

        var after = before.Replace(RowMenuFilterDimension.Pid, "300");

        Assert.Equal("300", after.PidText);
        Assert.False(after.PidExclude);
        Assert.Equal(before.TidText, after.TidText);
        Assert.Equal(before.TidExclude, after.TidExclude);
        Assert.Equal(before.TagText, after.TagText);
    }

    [Fact]
    public void FilterActionKeepsOptions()
    {
        var before = RowMenuFilterState.Empty with
        {
            TagOptions = new FilterTextOptions(AllValues: true, CaseSensitive: true, Exclude: true),
        };

        var after = before.Replace(RowMenuFilterDimension.Tag, "MyTag");

        Assert.Equal("MyTag", after.TagText);
        Assert.True(after.TagOptions.AllValues);
        Assert.True(after.TagOptions.CaseSensitive);
        Assert.False(after.TagOptions.Exclude);
    }

    /// <summary>其余维度与排除开关不动：只有被点的那一维被改写。</summary>
    [Fact]
    public void FilterActionKeepsOtherConditions()
    {
        var before = RowMenuFilterState.Empty with
        {
            PidText = "100 200",
            PidExclude = true,
            TidText = "7",
            TidExclude = true,
        };

        var after = before.Replace(RowMenuFilterDimension.Tag, "MyTag");

        Assert.Equal("MyTag", after.TagText);
        Assert.Equal("100 200", after.PidText);
        Assert.True(after.PidExclude);
        Assert.Equal("7", after.TidText);
        Assert.True(after.TidExclude);
    }
}
