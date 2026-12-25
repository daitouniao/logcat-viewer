using System.Text.Json;
using Next.App.Controls;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 对外行号口径（physical-line-number tasks 4.1–4.8）：描述解析、双向换算、`#` 列、
/// 详情标题、上下文行号、复制首列与采集提升后的口径切换。
/// </summary>
public class LineNumberingTests
{
    static LogcoreLineNumbering Physical(params LogcoreLineRange[] ranges) =>
        new(LogcoreLineNumbering.PhysicalMode, ranges);

    static LogcoreDescriptor Parse(string lineNumberingJson)
    {
        var json = $$"""
            {
              "channel": "Local",
              "format": "Logcat",
              "encoding": "Utf8",
              "rowCount": 4,
              "docSize": 0,
              "loadMode": "OneShot",
              "displayPath": null,
              "sourcePath": "a.log",
              "columns": [],
              "warnings": [],
              "lineNumbering": {{lineNumberingJson}}
            }
            """;
        using var doc = JsonDocument.Parse(json);
        return LogcoreDescriptor.Parse(doc.RootElement);
    }

    [Fact]
    public void PhysicalModeConvertsBothDirections()
    {
        // 物理行 0 是横幅、15 与 16 是空行：文档 0 → 物理 1，文档 14 → 物理 17
        var numbering = Physical(new LogcoreLineRange(0, 0), new LogcoreLineRange(15, 16));
        Assert.True(numbering.IsPhysical);
        Assert.Equal(1u, numbering.ToDisplay(0));
        Assert.Equal(2u, numbering.ToDisplay(1));
        Assert.Equal(17u, numbering.ToDisplay(14));
        Assert.Equal(0u, numbering.ToDocument(1));
        Assert.Equal(14u, numbering.ToDocument(17));
        // 记录行号往返不变
        for (uint doc = 0; doc < 20; doc++)
        {
            Assert.Equal(doc, numbering.ToDocument(numbering.ToDisplay(doc)));
        }
    }

    [Fact]
    public void DocumentModeIsIdentity()
    {
        var numbering = LogcoreLineNumbering.Document;
        Assert.False(numbering.IsPhysical);
        Assert.Equal(7u, numbering.ToDisplay(7));
        Assert.Equal(7u, numbering.ToDocument(7));
    }

    [Fact]
    public void MissingKeyFallsBackToDocument()
    {
        var json = """
            {
              "channel": "Local", "format": "Logcat", "encoding": "Utf8",
              "rowCount": 1, "docSize": 0, "loadMode": "OneShot",
              "displayPath": null, "sourcePath": "a.log", "columns": [], "warnings": []
            }
            """;
        using var doc = JsonDocument.Parse(json);
        var descriptor = LogcoreDescriptor.Parse(doc.RootElement);
        Assert.False(descriptor.LineNumbering.IsPhysical, "旧引擎缺键时回退文档行号");
        Assert.Equal(3u, descriptor.LineNumbering.ToDisplay(3));
    }

    [Fact]
    public void ParsedPhysicalDescriptorCarriesRanges()
    {
        var descriptor = Parse("""{ "mode": "physical", "skippedRanges": [[0, 0], [15, 16]] }""");
        Assert.True(descriptor.LineNumbering.IsPhysical);
        Assert.Equal(2, descriptor.LineNumbering.SkippedRanges.Count);
        Assert.Equal(1u, descriptor.LineNumbering.ToDisplay(0));
        Assert.Equal(17u, descriptor.LineNumbering.ToDisplay(14));
    }

    [Fact]
    public void ParsedDocumentDescriptorHasNoRanges()
    {
        var descriptor = Parse("""{ "mode": "document" }""");
        Assert.False(descriptor.LineNumbering.IsPhysical);
        Assert.Equal(5u, descriptor.LineNumbering.ToDisplay(5));
    }

    [Fact]
    public void MalformedRangesFallBackToDocument()
    {
        // 区间形状非法（末项小于首项 / 非二元数组）：整组作废并回退文档行号
        Assert.False(Parse("""{ "mode": "physical", "skippedRanges": [[5, 1]] }""").LineNumbering.IsPhysical);
        Assert.False(Parse("""{ "mode": "physical", "skippedRanges": [[1]] }""").LineNumbering.IsPhysical);
        Assert.False(Parse("""{ "mode": "physical", "skippedRanges": "x" }""").LineNumbering.IsPhysical);
    }
}

/// <summary>`#` 列文本按对外行号呈现（tasks 4.2）。</summary>
public class RowNumberColumnTests
{
    static readonly LogcoreLineNumbering Numbering =
        new(LogcoreLineNumbering.PhysicalMode, [new LogcoreLineRange(0, 0)]);

    static LogcorePageRow Row(uint ord) => new() { Ord = ord };

    [Fact]
    public void DisplayUsesPhysicalLine()
    {
        // 文档 0 落在物理 1（首行横幅占号），标记行保留 ● 前缀
        Assert.Equal("1", LogCanvas.NumberText(Row(0), marked: false, Numbering));
        Assert.Equal("● 1", LogCanvas.NumberText(Row(0), marked: true, Numbering));
        Assert.Equal("3", LogCanvas.NumberText(Row(2), marked: false, Numbering));
        // 无物理行源：数值与改动前一致
        Assert.Equal("2", LogCanvas.NumberText(Row(2), marked: false, LogcoreLineNumbering.Document));
        Assert.Equal("2", LogCanvas.NumberText(Row(2), marked: false, null));
    }
}

/// <summary>过滤视图命中行的 `#` 列同口径（tasks 4.2，spec message-filter）。</summary>
public class FilterViewRowNumberTests
{
    [Fact]
    public void HitsShowPhysicalLine()
    {
        var numbering = new LogcoreLineNumbering(
            LogcoreLineNumbering.PhysicalMode, [new LogcoreLineRange(0, 1)]);
        // 命中行携带真实文档行号：文档 4 → 物理 6
        var hit = new LogcorePageRow { Ord = 4, IsMarked = true };
        Assert.Equal("6", LogCanvas.NumberText(hit, marked: false, numbering));
        Assert.Equal("● 6", LogCanvas.NumberText(hit, marked: true, numbering));
    }
}

/// <summary>「完整记录」窗口标题按对外行号格式化（tasks 4.6）。</summary>
public class DetailTitleTests
{
    [Fact]
    public void TitleUsesPhysicalLine()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.SetLineNumberingForTest(
            new LogcoreLineNumbering(LogcoreLineNumbering.PhysicalMode, [new LogcoreLineRange(0, 0)]));
        var title = vm.DetailTitleFor(new LogcorePageRow { Ord = 4 });
        Assert.Contains("5", title);
        Assert.DoesNotContain("#4", title);

        // 无物理行源：标题数字即文档行号（与改动前一致）
        var vm2 = new MainViewModel(MarkTestSupport.Loc());
        Assert.Contains("#4", vm2.DetailTitleFor(new LogcorePageRow { Ord = 4 }));
    }
}

/// <summary>详情窗口上下文区行号标签按对外行号呈现（tasks 4.7）。</summary>
public class RecordContextLineNumberTests
{
    sealed class FakeFetcher(LogcorePageRow[] rows) : IContextFetcher
    {
        public LogcorePageRow[] GetContext(long anchor, int before, int after) => rows;
    }

    static LogcorePageRow Row(uint ord, string text) => new()
    {
        Ord = ord,
        Raw = System.Text.Encoding.UTF8.GetBytes(text),
    };

    [Fact]
    public void LabelsUsePhysicalLine()
    {
        var numbering = new LogcoreLineNumbering(
            LogcoreLineNumbering.PhysicalMode, [new LogcoreLineRange(0, 0)]);
        var reader = new RecordContextReader(
            new FakeFetcher([Row(3, "a"), Row(4, "b")]), numbering);
        var result = reader.Read(4);
        Assert.True(result.Available);
        Assert.Equal(new long[] { 4, 5 }, result.Lines.Select(line => line.LineNumber));
        Assert.Equal(new[] { false, true }, result.Lines.Select(line => line.IsAnchor));
    }

    [Fact]
    public void DocumentModeKeepsDocumentLines()
    {
        var reader = new RecordContextReader(new FakeFetcher([Row(3, "a"), Row(4, "b")]));
        var result = reader.Read(4);
        Assert.Equal(new long[] { 3, 4 }, result.Lines.Select(line => line.LineNumber));
    }
}

/// <summary>复制首列按对外行号拼装（tasks 4.4；导出不含行号列，不受影响）。</summary>
public class CopyExportLineNumberTests
{
    [Fact]
    public void LeadingColumnIsPhysicalLine()
    {
        var numbering = new LogcoreLineNumbering(
            LogcoreLineNumbering.PhysicalMode, [new LogcoreLineRange(0, 0)]);
        var row = new LogcorePageRow
        {
            Ord = 3,
            Raw = System.Text.Encoding.UTF8.GetBytes("row"),
            Time = "08:00:00.000",
        };
        var text = TableCopyBuilder.Build([row], ["time"], isDltFormat: true, numbering);
        Assert.StartsWith("4;", text);

        // 无物理行源：与改动前一致（文档行号）
        var plain = TableCopyBuilder.Build([row], ["time"], isDltFormat: true);
        Assert.StartsWith("3;", plain);
    }
}

/// <summary>采集提升为文件视图后 `#` 列跟随物理行号（tasks 4.8，design §2.7）。</summary>
public class CapturePromoteLineNumberTests
{
    [Fact]
    public void NumbersFollowPhysicalAfterPromote()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        var row = new LogcorePageRow { Ord = 0 };
        // 采集期：文档行号
        Assert.Equal("0", LogCanvas.NumberText(row, marked: false, vm.LineNumbering));
        // 提升为文件源：采集文件首行为横幅，数字整体后移一位
        vm.SetLineNumberingForTest(
            new LogcoreLineNumbering(LogcoreLineNumbering.PhysicalMode, [new LogcoreLineRange(0, 0)]));
        Assert.Equal("1", LogCanvas.NumberText(row, marked: false, vm.LineNumbering));
    }
}
