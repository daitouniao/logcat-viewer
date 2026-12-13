using Xunit;
using Next.App.Services;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 表格行复制按可见列输出（本 change 任务 2.10/D7）：被隐藏的列不输出，列序与界面一致。
/// </summary>
public class TableCopyHiddenColumnsTests
{
    static LogcorePageRow Row(uint ord) => new()
    {
        Ord = ord,
        Time = "12-06 09:00:00.000",
        Ecu = "MGUL",
        TypeName = "log",
        SubtypeName = "info",
        Apid = "APP",
        Ctid = "CTX",
        Level = 3,
        Message = "hello",
        Timestamp = "1700000000.000001",
    };

    [Fact]
    public void HiddenColumnsAreOmitted()
    {
        var text = TableCopyBuilder.Build(
            [Row(0)], ["time", "ecu", "type", "message"], dltLayout: true);

        Assert.Equal("1\t12-06 09:00:00.000\tMGUL\tlog\thello", text);
        Assert.DoesNotContain("APP", text);
    }

    [Fact]
    public void TimestampColumnIsCopied()
    {
        var text = TableCopyBuilder.Build(
            [Row(2)], ["timestamp", "message"], dltLayout: true);

        Assert.Equal("3\t1700000000.000001\thello", text);
    }

    /// <summary>正文列隐藏时行尾不再有正文单元格。</summary>
    [Fact]
    public void HiddenMessageColumnEndsAtLastVisibleColumn()
    {
        var text = TableCopyBuilder.Build([Row(0)], ["ecu"], dltLayout: true);

        Assert.Equal("1\tMGUL", text);
    }
}
