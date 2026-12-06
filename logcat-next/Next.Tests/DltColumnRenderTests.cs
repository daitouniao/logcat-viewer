using Next.App.Controls;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>DLT 十一列渲染（本 change 任务 7.1/7.2）：单元格取列值、缺失留空、列名双语。</summary>
public class DltColumnRenderTests
{
    static LogcorePageRow Row() => new()
    {
        Ord = 0,
        Time = "2023-11-14 22:13:20.000000",
        Level = 3,
        Ecu = "MGUL",
        Session = 100u,
        MessageCounter = 77,
        Noar = 1,
        TypeName = "log",
        SubtypeName = "info",
        Apid = "MON",
        Ctid = "CPUS",
        Message = "engine ready",
    };

    /// <summary>十一列各自取到对应字段（含数值列的十进制文本）。</summary>
    [Fact]
    public void Dlt_columns_render_all_fields()
    {
        var row = Row();

        Assert.Equal(row.Time, LogCanvas.CellText(row, "time", dltLayout: true));
        Assert.Equal("MGUL", LogCanvas.CellText(row, "ecu", dltLayout: true));
        Assert.Equal("100", LogCanvas.CellText(row, "session", dltLayout: true));
        Assert.Equal("77", LogCanvas.CellText(row, "mcnt", dltLayout: true));
        Assert.Equal("1", LogCanvas.CellText(row, "noar", dltLayout: true));
        Assert.Equal("log", LogCanvas.CellText(row, "type", dltLayout: true));
        Assert.Equal("info", LogCanvas.CellText(row, "subtype", dltLayout: true));
        Assert.Equal("MON", LogCanvas.CellText(row, "apid", dltLayout: true));
        Assert.Equal("CPUS", LogCanvas.CellText(row, "ctid", dltLayout: true));
        Assert.Equal("I", LogCanvas.CellText(row, "level", dltLayout: true));
        Assert.Equal("engine ready", LogCanvas.CellText(row, "message", dltLayout: true));
    }

    /// <summary>缺失字段留空；DLT 非日志类消息级别码 0 也留空。</summary>
    [Fact]
    public void Dlt_columns_blank_when_missing()
    {
        var row = new LogcorePageRow { Level = 0, TypeName = "control" };

        Assert.Equal("", LogCanvas.CellText(row, "ecu", dltLayout: true));
        Assert.Equal("", LogCanvas.CellText(row, "session", dltLayout: true));
        Assert.Equal("0", LogCanvas.CellText(row, "mcnt", dltLayout: true));
        Assert.Equal("0", LogCanvas.CellText(row, "noar", dltLayout: true));
        Assert.Equal("control", LogCanvas.CellText(row, "type", dltLayout: true));
        Assert.Equal("", LogCanvas.CellText(row, "subtype", dltLayout: true));
        Assert.Equal("", LogCanvas.CellText(row, "apid", dltLayout: true));
        Assert.Equal("", LogCanvas.CellText(row, "ctid", dltLayout: true));
        Assert.Equal("", LogCanvas.CellText(row, "level", dltLayout: true));
        // logcat 未知级别沿用既有 `?` 呈现
        Assert.Equal("?", LogCanvas.CellText(row, "level", dltLayout: false));
    }

    /// <summary>列序取引擎声明序（DLT 专属顺序），不带 logcat 的 PID/TID/Tag。</summary>
    [Fact]
    public void ColumnLayout_uses_declared_dlt_order()
    {
        var layout = new ColumnLayout(ColumnLayout.DltDataColumns);

        Assert.Equal(
            [ColumnLayout.RowColumnId, "time", "ecu", "session", "mcnt", "noar",
                "type", "subtype", "apid", "ctid", "level"],
            layout.ColumnIds);
        Assert.Equal(70, layout.Widths[layout.IndexOf("ecu")]);
        Assert.Equal(60, layout.Widths[layout.IndexOf("mcnt")]);
        Assert.Equal(60, layout.Widths[layout.IndexOf("noar")]);
    }

    /// <summary>新增列名中英文都在位：两种语言各自断言，防止只落一种。</summary>
    [Fact]
    public void Dlt_column_labels_localized_in_both_languages()
    {
        var zh = LocalizationService.LoadStrings(AppContext.BaseDirectory, "Strings.zh-CN.json");
        var en = LocalizationService.LoadStrings(AppContext.BaseDirectory, "Strings.en.json");
        var service = new LocalizationService(zh, en, new FakeSettings(), () => LocalizationService.ZhCn);

        service.SetLanguage(LocalizationService.ZhCn, save: false);
        Assert.Equal("ECU", service["column.ecu"]);
        Assert.Equal("会话", service["column.session"]);
        Assert.Equal("消息计数", service["column.mcnt"]);
        Assert.Equal("类型", service["column.type"]);
        Assert.Equal("子类型", service["column.subtype"]);

        service.SetLanguage(LocalizationService.En, save: false);
        Assert.Equal("ECU", service["column.ecu"]);
        Assert.Equal("Session", service["column.session"]);
        Assert.Equal("MCnt", service["column.mcnt"]);
        Assert.Equal("Type", service["column.type"]);
        Assert.Equal("Subtype", service["column.subtype"]);
        Assert.Equal("APID", service["column.apid"]);
        Assert.Equal("CTID", service["column.ctid"]);
    }

    sealed class FakeSettings : ISettingsService
    {
        public string? Lang => null;
        public void SetLanguage(string langCode) { }
    }
}
