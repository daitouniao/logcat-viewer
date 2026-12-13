using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 列选择菜单（本 change 任务 2.8/D7）：DLT 源按列池顺序列出数据列与勾选态、序号列不出现；
/// logcat 源不提供菜单。
/// </summary>
public class DltColumnMenuTests
{
    static LogcoreDescriptor DltDescriptor() => new()
    {
        Format = "Dlt",
        Columns = ColumnLayout.DltColumnPool
            .Select(id => new LogcoreColumnDef(
                id,
                id == ColumnLayout.MessageColumnId ? "column.payload" : $"column.{id}",
                100,
                true))
            .ToArray(),
    };

    [Fact]
    public void MenuListsColumnsInPoolOrder()
    {
        var descriptor = DltDescriptor();
        var items = ColumnMenuModel.Build(
            supported: true,
            descriptor.Columns,
            isVisible: _ => true,
            labelKeyFor: id => descriptor.Columns.Single(c => c.Id == id).LabelKey);

        Assert.Equal(ColumnLayout.DltColumnPool, items.Select(item => item.ColumnId));
        Assert.DoesNotContain(items, item => item.ColumnId == ColumnLayout.RowColumnId);
        Assert.Equal("column.payload", items.Single(item => item.ColumnId == "message").LabelKey);
    }

    [Fact]
    public void MenuReflectsVisibilityState()
    {
        var hidden = new HashSet<string>(["session", "level"], StringComparer.Ordinal);

        var items = ColumnMenuModel.Build(
            supported: true,
            DltDescriptor().Columns,
            isVisible: id => !hidden.Contains(id),
            labelKeyFor: id => $"column.{id}");

        Assert.False(items.Single(item => item.ColumnId == "session").Visible);
        Assert.False(items.Single(item => item.ColumnId == "level").Visible);
        Assert.True(items.Single(item => item.ColumnId == "timestamp").Visible);
    }

    [Fact]
    public void MenuAppendsUnknownDeclaredColumns()
    {
        var columns = DltDescriptor().Columns
            .Append(new LogcoreColumnDef("custom", "column.custom", 80, true))
            .ToArray();

        var items = ColumnMenuModel.Build(true, columns, _ => true, id => $"column.{id}");

        Assert.Equal("custom", items[^1].ColumnId);
    }

    /// <summary>logcat 源表头右键不出菜单（spec 列选择菜单仅 DLT）。</summary>
    [Fact]
    public void LogcatHeaderMenuAbsent()
    {
        var columns = new[]
        {
            new LogcoreColumnDef("time", "column.time", 128, true),
            new LogcoreColumnDef("message", "column.message", 0, true),
        };

        Assert.Empty(ColumnMenuModel.Build(false, columns, _ => true, id => $"column.{id}"));
        Assert.Empty(ColumnMenuModel.Build(true, [], _ => true, id => $"column.{id}"));
    }
}

/// <summary>级别多选入口落点（本 change 任务 2.8/D12）。</summary>
public class LevelEntryPlacementTests
{
    [Fact]
    public void LevelVisibleStaysInColumn()
    {
        var layout = new ColumnLayout(ColumnLayout.DltColumnPool[..^1]);

        Assert.Equal(LevelEntryHost.Column, LevelEntryPlacement.Resolve(layout));
    }

    /// <summary>级别列缺省隐藏（缺省可见八列不含 level）：入口移到过滤行行首区。</summary>
    [Fact]
    public void LevelHiddenMovesToStartPanel()
    {
        var layout = new ColumnLayout(ColumnLayout.DltDataColumns);

        Assert.Equal(LevelEntryHost.StartPanel, LevelEntryPlacement.Resolve(layout));
        Assert.False(FilterRowLayout.PlaceFor(layout, "level").Visible);
    }
}
