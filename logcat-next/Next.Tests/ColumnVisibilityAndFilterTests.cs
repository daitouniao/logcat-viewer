using System.Text.Json;
using Xunit;
using Next.App.Services;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 列声明解析（本 change 任务 2.1）：`defaultVisible` 缺失按可见处理（旧引擎缺字段},
/// 显式 false 记入缺省隐藏。
/// </summary>
public class ColumnDefDefaultVisibleParsingTests
{
    static LogcoreDescriptor Parse(string columnsJson) => LogcoreDescriptor.Parse(
        JsonDocument.Parse($$"""
            {
              "channel": "file",
              "format": "Dlt",
              "encoding": "utf-8",
              "rowCount": 0,
              "docSize": 0,
              "loadMode": "indexed",
              "displayPath": null,
              "sourcePath": "a.dlt",
              "columns": {{columnsJson}}
            }
            """).RootElement);

    [Fact]
    public void MissingDefaultVisibleCountsAsVisible()
    {
        var descriptor = Parse("""
            [
              { "id": "time", "labelKey": "column.time", "width": 128 },
              { "id": "level", "labelKey": "column.level", "width": 30, "defaultVisible": true }
            ]
            """);

        Assert.Equal(2, descriptor.Columns.Count);
        Assert.All(descriptor.Columns, column => Assert.True(column.DefaultVisible));
    }

    [Fact]
    public void ExplicitFalseIsHidden()
    {
        var descriptor = Parse("""
            [
              { "id": "time", "labelKey": "column.time", "width": 128, "defaultVisible": true },
              { "id": "session", "labelKey": "column.session", "width": 70, "defaultVisible": false }
            ]
            """);

        Assert.True(descriptor.Columns[0].DefaultVisible);
        Assert.False(descriptor.Columns[1].DefaultVisible);
    }

    /// <summary>非布尔取值按可见处理（容错，不因新字段形状异常把列全藏起来）。</summary>
    [Fact]
    public void NonBooleanValueCountsAsVisible()
    {
        var descriptor = Parse("""
            [{ "id": "time", "labelKey": "column.time", "width": 128, "defaultVisible": "no" }]
            """);

        Assert.True(Assert.Single(descriptor.Columns).DefaultVisible);
    }
}

/// <summary>logcat 表头右键不出列选择菜单（本 change 任务 2.3）。</summary>
public class LogcatHeaderMenuAbsentTests
{
    static LogcoreColumnDef[] LogcatColumns() =>
    [
        new("time", "column.time", 128, true),
        new("pid", "column.pid", 68, true),
        new("message", "column.message", 0, true),
    ];

    [Fact]
    public void LogcatMenuIsEmpty()
    {
        Assert.Empty(ColumnMenuModel.Build(false, LogcatColumns(), _ => true, id => $"column.{id}"));
    }

    /// <summary>logcat 视图模型不支持列显隐（窗口据此不挂菜单）。</summary>
    [Fact]
    public void LogcatViewModelDoesNotSupportVisibility()
    {
        var vm = new Next.App.ViewModels.MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(new LogcoreDescriptor
        {
            Format = "Logcat",
            Columns = LogcatColumns(),
        });

        Assert.False(vm.ColumnVisibilitySupported);
        Assert.Empty(vm.DeclaredColumns.Count > 0
            ? ColumnMenuModel.Build(vm.ColumnVisibilitySupported, vm.DeclaredColumns, _ => true, id => $"column.{id}")
            : []);
    }
}

/// <summary>过滤行按可见列推导、隐藏列控件消失并重排（本 change 任务 2.5）。</summary>
public class FilterRowVisibilityTests
{
    [Fact]
    public void HiddenColumnControlIsNotPlaced()
    {
        var full = new ColumnLayout(ColumnLayout.DltColumnPool[..^1]);
        var hidden = new ColumnLayout(["time", "timestamp", "ecu"]);

        Assert.True(FilterRowLayout.PlaceFor(full, "apid").Visible);
        Assert.False(FilterRowLayout.PlaceFor(hidden, "apid").Visible);
        Assert.True(FilterRowLayout.PlaceFor(hidden, "timestamp").Visible);
    }

    [Fact]
    public void RemainingControlsReflowToNewStarts()
    {
        var full = new ColumnLayout(ColumnLayout.DltColumnPool[..^1]);
        var hidden = new ColumnLayout(["time", "timestamp", "ecu"]);

        var before = FilterRowLayout.PlaceFor(full, "type");
        var after = FilterRowLayout.PlaceFor(hidden, "type");

        Assert.True(after.Left < before.Left);
        Assert.Equal(hidden.Start(hidden.IndexOf("type")), after.Left);
    }

    /// <summary>级别入口在级别列隐藏时改落行首区（两处不并存）。</summary>
    [Fact]
    public void LevelEntryFallsBackToStartPanel()
    {
        var hidden = new ColumnLayout(ColumnLayout.DltDataColumns);
        var shown = new ColumnLayout(ColumnLayout.DltColumnPool[..^1]);

        Assert.Equal(LevelEntryHost.StartPanel, LevelEntryPlacement.Resolve(hidden));
        Assert.Equal(LevelEntryHost.Column, LevelEntryPlacement.Resolve(shown));
    }
}

/// <summary>隐藏维度从已生效条件中剔除，级别条件例外（本 change 任务 2.5）。</summary>
public class HiddenColumnConditionDropTests
{
    static FilterInputs FullInputs() => new(
        Message: "msg", Pid: "100", Tid: "200", Tag: "Alpha", Minute: "12:00",
        LevelMask: 0x1F, MarkedOnly: true,
        Ecu: "MGUL", Session: "1", Mcnt: "2", Noar: "1",
        Type: "log", Subtype: "info", Apid: "APP", Ctid: "CTX",
        TimeFrom: "2024-01-01 00:00:00.000", TimeTo: "2024-01-02 00:00:00.000");

    [Fact]
    public void HiddenDimensionsAreCleared()
    {
        var inputs = FilterConditions.DropHiddenDimensions(
            FullInputs(), ["pid", "tag", "ecu", "message"]);

        Assert.Equal("", inputs.Pid);
        Assert.Equal("", inputs.Tag);
        Assert.Equal("", inputs.Ecu);
        Assert.Equal("", inputs.Message);
        Assert.Equal("200", inputs.Tid);
        Assert.Equal("log", inputs.Type);
    }

    /// <summary>级别筛选恒可用：隐藏集合含 level 也不改级别掩码与标记开关。</summary>
    [Fact]
    public void LevelConditionSurvivesHiding()
    {
        var inputs = FilterConditions.DropHiddenDimensions(FullInputs(), ["level"]);

        Assert.Equal(0x1F, inputs.LevelMask);
        Assert.True(inputs.MarkedOnly);
    }

    [Fact]
    public void NoHiddenColumnsKeepsInputsUnchanged()
    {
        var inputs = FullInputs();

        Assert.Equal(inputs, FilterConditions.DropHiddenDimensions(inputs, []));
    }
}
