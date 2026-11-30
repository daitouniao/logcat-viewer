using Xunit;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Next.Interop;

namespace Next.Tests;

/// <summary>页布局 v1 解码与释放契约（tasks 2.2）。</summary>
public class PageDecodeTests
{
    /// <summary>解码后释放恰好一次，释放参数与传入一致（design D6：不跨帧持有）。</summary>
    [Fact]
    public void ReleasesNativeBufferAfterDecode()
    {
        var data = BuildPage(rowCount: 2);
        var buffer = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, buffer, data.Length);
        var calls = new List<(IntPtr Buffer, int Length)>();
        try
        {
            var rows = LogcorePageDecoder.DecodeAndRelease(
                buffer, (UIntPtr)data.Length, (ptr, len) => calls.Add((ptr, (int)(ulong)len)));
            Assert.Equal(2, rows.Length);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        var call = Assert.Single(calls);
        Assert.Equal(buffer, call.Buffer);
        Assert.Equal(data.Length, call.Length);
    }

    /// <summary>解析失败时缓冲仍被释放恰好一次（finally 保证）。</summary>
    [Fact]
    public void ReleasesBufferEvenWhenParseFails()
    {
        var calls = 0;
        var buffer = Marshal.AllocHGlobal(8);
        try
        {
            Assert.ThrowsAny<Exception>(() =>
            {
                LogcorePageDecoder.DecodeAndRelease(buffer, (UIntPtr)8, (_, _) => { calls++; });
            });
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        Assert.Equal(1, calls);
    }

    /// <summary>行字段解码：ord / level / pid / tid / tag / time / message 切片正确。</summary>
    [Fact]
    public void DecodesRowFields()
    {
        var rows = LogcorePageDecoder.Decode(BuildPage(rowCount: 2));
        Assert.Equal([10u, 11u], rows.Select(r => r.Ord));
        Assert.Equal([3, 5], rows.Select(r => r.Level));
        Assert.Equal([1000, 1001], rows.Select(r => r.Pid));
        Assert.Equal([2000, 2001], rows.Select(r => r.Tid));
        Assert.Equal(["Alpha", "Beta"], rows.Select(r => r.Tag));
        Assert.Equal("12:00:01.123", rows[0].Time);
        Assert.Equal("msg-0", rows[0].Message);
        Assert.Equal("msg-1", rows[1].Message);
    }

    /// <summary>无 tag 行（NoRef）Tag 为 null，正文不受影响。</summary>
    [Fact]
    public void HandlesNoRef()
    {
        var rows = LogcorePageDecoder.Decode(BuildPage(rowCount: 1, noTag: true));
        Assert.Null(rows[0].Tag);
        Assert.Equal("msg-0", rows[0].Message);
        Assert.Equal("12:00:01.123", rows[0].Time);
    }

    /// <summary>页头首行序号（第 4 字段）解码为 FirstOrd；行数组入口行为不变。</summary>
    [Fact]
    public void DecodesPageFirstOrd()
    {
        var page = LogcorePageDecoder.DecodePage(BuildPage(rowCount: 2, firstOrd: 41));
        Assert.Equal(41u, page.FirstOrd);
        Assert.Equal([10u, 11u], page.Rows.Select(r => r.Ord));

        // 空页按 core 约定序号为 0
        Assert.Equal(0u, LogcorePageDecoder.DecodePage(BuildPage(rowCount: 0)).FirstOrd);
    }

    /// <summary>长度不足 36 字节头的缓冲抛明确异常。</summary>
    [Fact]
    public void RejectsTruncatedHeader()
    {
        Assert.ThrowsAny<Exception>(() => LogcorePageDecoder.Decode(new byte[8]));
    }

    /// <summary>页缓冲长度小于头字段声明的正文长度时仍拒绝。</summary>
    [Fact]
    public void RejectsBufferShorterThanHeaderClaims()
    {
        var data = BuildPage(rowCount: 1);
        var truncated = data.AsSpan(0, data.Length - 1).ToArray();
        Assert.ThrowsAny<Exception>(() => LogcorePageDecoder.DecodePage(truncated));
    }

    /// <summary>崩溃行解码：类别、异常类型与包名；非崩溃行三者为空。</summary>
    [Fact]
    public void CrashRowFieldsDecoded()
    {
        var rows = LogcorePageDecoder.Decode(BuildPage(
            rowCount: 2, crashRow: 0, crashKind: 2,
            exception: "java.lang.RuntimeException", package: "com.example.app"));

        Assert.Equal((byte?)2, rows[0].CrashKind);
        Assert.Equal("java.lang.RuntimeException", rows[0].ExceptionType);
        Assert.Equal("com.example.app", rows[0].Package);
        Assert.Null(rows[1].CrashKind);
        Assert.Null(rows[1].ExceptionType);
        Assert.Null(rows[1].Package);
    }

    /// <summary>非崩溃行即使表中有值也不暴露崩溃字段。</summary>
    [Fact]
    public void NonCrashRowCrashFieldsEmpty()
    {
        var rows = LogcorePageDecoder.Decode(BuildPage(
            rowCount: 1, exception: "java.lang.RuntimeException", package: "com.example.app"));

        Assert.Null(rows[0].CrashKind);
        Assert.Null(rows[0].ExceptionType);
        Assert.Null(rows[0].Package);
    }

    /// <summary>崩溃行但异常/包名下标为无值时对应字段为 null。</summary>
    [Fact]
    public void MissingExceptionAndPackageAreNull()
    {
        var rows = LogcorePageDecoder.Decode(BuildPage(rowCount: 1, crashRow: 0, crashKind: 3));

        Assert.Equal((byte?)3, rows[0].CrashKind);
        Assert.Null(rows[0].ExceptionType);
        Assert.Null(rows[0].Package);
    }

    /// <summary>超出已支持范围的类别值在解码层原样保留，不抛错。</summary>
    [Fact]
    public void UnknownCrashKindTolerated()
    {
        var rows = LogcorePageDecoder.Decode(BuildPage(rowCount: 1, crashRow: 0, crashKind: 9));
        Assert.Equal((byte?)9, rows[0].CrashKind);
    }

    /// <summary>
    /// 手工构造布局 v1 页缓冲（手写期望，不用实现回填）：头 36 + 行 52×n +
    /// tag 表（可选）+ 异常表 / 包名表（可选）+ 正文 blob。行文本 = 时间 + 空格 + 消息。
    /// </summary>
    public static byte[] BuildPage(
        int rowCount, bool noTag = false, uint firstOrd = 0,
        int crashRow = -1, byte crashKind = 0, string? exception = null, string? package = null)
    {
        string[] tags = ["Alpha", "Beta"];
        var lines = new string[rowCount];
        for (var i = 0; i < rowCount; i++)
        {
            lines[i] = $"12:00:{(i + 1):D2}.{123 + i:D3} msg-{i}";
        }
        var tagBytes = noTag ? [] : tags.Select(Encoding.UTF8.GetBytes).ToArray();
        byte[][] excBytes = exception is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(exception)];
        byte[][] pkgBytes = package is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(package)];
        var lineBytes = lines.Select(Encoding.UTF8.GetBytes).ToArray();
        var textBytes = lineBytes.Sum(l => l.Length);

        var header = 36;
        var rowsArea = rowCount * 52;
        var tableArea = tagBytes.Sum(b => 4 + b.Length)
            + excBytes.Sum(b => 4 + b.Length)
            + pkgBytes.Sum(b => 4 + b.Length);
        var data = new byte[header + rowsArea + tableArea + textBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)rowCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), firstOrd);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), (uint)tagBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), (uint)excBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), (uint)pkgBytes.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(28), (ulong)textBytes);

        var tableAt = header + rowsArea;
        foreach (var tag in tagBytes)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(tableAt), (uint)tag.Length);
            tableAt += 4;
            tag.CopyTo(data, tableAt);
            tableAt += tag.Length;
        }
        foreach (var value in excBytes.Concat(pkgBytes))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(tableAt), (uint)value.Length);
            tableAt += 4;
            value.CopyTo(data, tableAt);
            tableAt += value.Length;
        }
        var blobStart = tableAt;

        for (var i = 0; i < rowCount; i++)
        {
            var rec = data.AsSpan(header + i * 52, 52);
            var line = lineBytes[i];
            const int timeLen = 12;   // "12:00:01.123" 定长
            var msgOff = timeLen + 1; // 空格之后
            var isCrash = i == crashRow;

            BinaryPrimitives.WriteUInt32LittleEndian(rec, (uint)(10 + i));          // ord
            rec[4] = (byte)(3 + i * 2);                                             // level
            rec[5] = isCrash ? (byte)0x01 : (byte)0;                                // flags
            rec[6] = isCrash ? crashKind : (byte)0;                                 // crash kind
            BinaryPrimitives.WriteInt32LittleEndian(rec[8..], 1000 + i);            // pid
            BinaryPrimitives.WriteInt32LittleEndian(rec[12..], 2000 + i);           // tid
            BinaryPrimitives.WriteUInt32LittleEndian(rec[16..], (uint)msgOff);      // msgOff
            BinaryPrimitives.WriteUInt32LittleEndian(rec[20..], 0);                 // timeOff
            BinaryPrimitives.WriteUInt32LittleEndian(rec[24..], timeLen);           // timeLen
            BinaryPrimitives.WriteUInt64LittleEndian(rec[28..],                     // textOff
                (ulong)(lineBytes.Take(i).Sum(l => l.Length)));
            BinaryPrimitives.WriteUInt32LittleEndian(rec[36..], (uint)line.Length); // textLen
            BinaryPrimitives.WriteUInt32LittleEndian(rec[40..],                     // tagRef
                noTag ? uint.MaxValue : (uint)(i % tags.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(rec[44..],                     // excRef
                isCrash && exception is not null ? 0u : uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[48..],                     // pkgRef
                isCrash && package is not null ? 0u : uint.MaxValue);
            line.CopyTo(data, blobStart + lineBytes.Take(i).Sum(l => l.Length));
        }
        return data;
    }
}
