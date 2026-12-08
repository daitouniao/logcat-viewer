using System.Text.Json;
using Xunit;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 描述符列集与警告解析（本 change 任务 1.2）：正常形状、缺字段降级与非法形状整组为空，
/// 全部无原生依赖（直接喂 JSON 元素）。
/// </summary>
public class LogcoreWarningsParsingTests
{
    static LogcoreDescriptor Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return LogcoreDescriptor.Parse(doc.RootElement);
    }

    static string DescriptorJson(string columns, string warnings) => $$"""
        {
          "channel": "Local",
          "format": "Dlt",
          "encoding": "Utf8",
          "rowCount": 2,
          "docSize": 100,
          "loadMode": "Progressive",
          "displayPath": null,
          "sourcePath": "a.dlt",
          "columns": {{columns}},
          "warnings": {{warnings}}
        }
        """;

    const string LogcatColumnsJson = """
        [
          {"id":"time","labelKey":"column.time","width":150},
          {"id":"level","labelKey":"column.level","width":90},
          {"id":"pid","labelKey":"column.pid","width":70},
          {"id":"tid","labelKey":"column.tid","width":70},
          {"id":"tag","labelKey":"column.tag","width":160},
          {"id":"message","labelKey":"column.message","width":600}
        ]
        """;

    const string DltColumnsJson = """
        [
          {"id":"time","labelKey":"column.time","width":150},
          {"id":"ecu","labelKey":"column.ecu","width":70},
          {"id":"session","labelKey":"column.session","width":70},
          {"id":"mcnt","labelKey":"column.mcnt","width":60},
          {"id":"noar","labelKey":"column.noar","width":60},
          {"id":"type","labelKey":"column.type","width":80},
          {"id":"subtype","labelKey":"column.subtype","width":90},
          {"id":"apid","labelKey":"column.apid","width":70},
          {"id":"ctid","labelKey":"column.ctid","width":70},
          {"id":"level","labelKey":"column.level","width":90},
          {"id":"message","labelKey":"column.message","width":600}
        ]
        """;

    [Fact]
    public void ParsesDltColumnsInDeclaredOrder()
    {
        var descriptor = Parse(DescriptorJson(DltColumnsJson, "[]"));

        Assert.Equal("Dlt", descriptor.Format);
        Assert.Equal(11, descriptor.Columns.Count);
        Assert.Equal(
            ["time", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level", "message"],
            descriptor.Columns.Select(c => c.Id).ToArray());
    }

    [Fact]
    public void ParsesLogcatColumns()
    {
        var descriptor = Parse(DescriptorJson(LogcatColumnsJson, "[]"));

        Assert.Equal(6, descriptor.Columns.Count);
        Assert.Equal(["time", "level", "pid", "tid", "tag", "message"], descriptor.Columns.Select(c => c.Id).ToArray());
    }

    [Fact]
    public void EmptyWarningsParseToEmptyList()
    {
        var descriptor = Parse(DescriptorJson(DltColumnsJson, "[]"));

        Assert.Empty(descriptor.Warnings);
    }

    [Fact]
    public void ParsesKnownWarningCodes()
    {
        var descriptor = Parse(DescriptorJson(DltColumnsJson, """
            [
              {"code":"DLT_RECORD_SKIPPED","count":3},
              {"code":"DLT_TRUNCATED","count":1}
            ]
            """));

        Assert.Equal(2, descriptor.Warnings.Count);
        Assert.Equal("DLT_RECORD_SKIPPED", descriptor.Warnings[0].Code);
        Assert.Equal(3UL, descriptor.Warnings[0].Count);
        Assert.Equal("DLT_TRUNCATED", descriptor.Warnings[1].Code);
        Assert.Equal(1UL, descriptor.Warnings[1].Count);
    }

    /// <summary>细分跳过码（DLT_SKIP_* 只追加族，dlt-decode-diagnostics）按既有形状解析。</summary>
    [Fact]
    public void FineGrainedSkipCodeParsing()
    {
        var descriptor = Parse(DescriptorJson(DltColumnsJson, """
            [
              {"code":"DLT_RECORD_SKIPPED","count":2},
              {"code":"DLT_SKIP_LEN_MIN","count":1},
              {"code":"DLT_SKIP_PARAM_TYLE","count":1}
            ]
            """));

        Assert.Equal(3, descriptor.Warnings.Count);
        Assert.Equal("DLT_SKIP_LEN_MIN", descriptor.Warnings[1].Code);
        Assert.Equal(1UL, descriptor.Warnings[1].Count);
        Assert.Equal("DLT_SKIP_PARAM_TYLE", descriptor.Warnings[2].Code);
        Assert.Equal(1UL, descriptor.Warnings[2].Count);
    }

    [Fact]
    public void MissingColumnsAndWarningsFallBackToEmpty()
    {
        var descriptor = Parse("""
            {
              "channel": "Local",
              "format": "Logcat",
              "encoding": "Utf8",
              "rowCount": 0,
              "docSize": 0,
              "loadMode": "Progressive",
              "displayPath": null,
              "sourcePath": "a.log"
            }
            """);

        Assert.Empty(descriptor.Columns);
        Assert.Empty(descriptor.Warnings);
    }

    [Fact]
    public void MalformedColumnsWholeGroupDiscarded()
    {
        // 一个元素缺 id：整组为空（不拖垮装载），宿主回退 logcat 默认列集
        var descriptor = Parse(DescriptorJson(
            """[{"id":"time"},{"labelKey":"column.level"}]""",
            "[]"));

        Assert.Empty(descriptor.Columns);
    }

    [Fact]
    public void MalformedWarningsWholeGroupDiscarded()
    {
        var descriptor = Parse(DescriptorJson(
            DltColumnsJson,
            """[{"code":"DLT_RECORD_SKIPPED","count":-1}]"""));

        Assert.Empty(descriptor.Warnings);
    }

    [Fact]
    public void NonObjectColumnEntriesDiscardGroup()
    {
        var descriptor = Parse(DescriptorJson(
            """["time","level"]""",
            "[]"));

        Assert.Empty(descriptor.Columns);
    }
}
