using System.Text;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 复制按源格式分派（copy-source-text）：Logcat 格式源每行输出记录源文本原样
/// （无序号、无分隔符、不转义，崩溃行整行原文）；Dlt 格式源维持既有序号 + 可见列分号拼装。
/// </summary>
public class TableCopySourceFormatTests
{
    const string RawLine1 = "11-14 12:00:00.000  1000  1001 I  Log.Tag: hello;world";
    const string RawLine2 = "11-14 12:00:01.000  1000  1001 D  Log.Tag: second;line";

    static LogcorePageRow LogcatRow(uint ord, string raw, byte? crashKind = null) => new()
    {
        Ord = ord,
        Raw = Encoding.UTF8.GetBytes(raw),
        Time = "11-14 12:00:00.000",
        Level = 3,
        Message = raw,
        CrashKind = crashKind,
    };

    [Fact]
    public void LogcatSourceSingleRowOutputsRawSourceText()
    {
        var text = TableCopyBuilder.Build(
            [LogcatRow(7, RawLine1)], ["time", "level", "message"], isDltFormat: false);

        // 与源文本行逐字符一致：无序号、无分隔符、列参数被忽略
        Assert.Equal(RawLine1, text);
    }

    [Fact]
    public void LogcatSourceMultiRowsJoinedByNewlineInRowOrder()
    {
        var text = TableCopyBuilder.Build(
            [LogcatRow(0, RawLine1), LogcatRow(1, RawLine2)], [], isDltFormat: false);

        Assert.Equal($"{RawLine1}\n{RawLine2}", text);
    }

    [Fact]
    public void LogcatSourceKeepsSemicolonsAndDoesNotEscape()
    {
        var text = TableCopyBuilder.Build(
            [LogcatRow(0, RawLine1)], ["message"], isDltFormat: false);

        // 正文含分号原样保留，不做替换或转义
        Assert.Contains("hello;world", text);
        Assert.DoesNotContain(";", text.Replace("hello;world", ""));
    }

    [Fact]
    public void LogcatSourceCrashRowOutputsFullRawLine()
    {
        var text = TableCopyBuilder.Build(
            [LogcatRow(3, RawLine1, crashKind: 1)], ["message"], isDltFormat: false);

        // 崩溃行的界面正文列显示摘要，复制仍输出完整源文本行
        Assert.Equal(RawLine1, text);
    }

    /// <summary>Dlt 源回归：序号起头 + 可见列分号拼装，不受 Logcat 分派影响。</summary>
    [Fact]
    public void DltSourceKeepsOrdinalAndSemicolonAssembly()
    {
        var row = new LogcorePageRow
        {
            Ord = 4,
            Raw = Encoding.UTF8.GetBytes("binary-decoded"),
            Time = "12-06 09:00:00.000",
            Ecu = "MGUL",
            Message = "payload;with;semicolons",
        };
        var text = TableCopyBuilder.Build([row], ["ecu", "message"], isDltFormat: true);

        Assert.Equal("4;MGUL;payload;with;semicolons", text);
    }
}
