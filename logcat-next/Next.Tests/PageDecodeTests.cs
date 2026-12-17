using Xunit;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Next.Interop;

namespace Next.Tests;

/// <summary>页布局 v2 解码与释放契约（tasks 6.2）。</summary>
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

    /// <summary>长度不足 56 字节头的缓冲抛明确异常。</summary>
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

    /// <summary>v4 完整 DLT 行：八个字段、会话存在位与时间戳一起解码（无 tm 走数值时间戳口径）。</summary>
    [Fact]
    public void DecodePage_v4_full_dlt_row()
    {
        var page = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, firstOrd: 5, dltRow: 0,
            ecu: "MGUL", apid: "MON", ctid: "CPUS",
            typeName: "dlt", subtypeName: "log",
            session: 0x12345678, messageCounter: 77, noar: 1,
            tsSecs: 1700000000, tsMicros: 123456));

        var row = page.Rows[0];
        Assert.Equal(5u, page.FirstOrd);
        Assert.Equal("MGUL", row.Ecu);
        Assert.Equal("MON", row.Apid);
        Assert.Equal("CPUS", row.Ctid);
        Assert.Equal("dlt", row.TypeName);
        Assert.Equal("log", row.SubtypeName);
        Assert.Equal(0x12345678u, row.Session);
        Assert.Equal((byte)77, row.MessageCounter);
        Assert.Equal((byte)1, row.Noar);
        Assert.Equal("1700000000.123456", row.Timestamp);
        Assert.Equal("12:00:01.123", row.Time);
        Assert.Equal("msg-0", row.Message);
    }

    /// <summary>v4 非 DLT 行：DLT 字段为空、无会话、消息计数与 Noar 为零、无时间戳。</summary>
    [Fact]
    public void DecodePage_v4_non_dlt_defaults()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(rowCount: 1)).Rows[0];

        Assert.Null(row.Ecu);
        Assert.Null(row.Apid);
        Assert.Null(row.Ctid);
        Assert.Null(row.TypeName);
        Assert.Null(row.SubtypeName);
        Assert.Null(row.Session);
        Assert.Equal((byte)0, row.MessageCounter);
        Assert.Equal((byte)0, row.Noar);
        Assert.Null(row.Timestamp);
    }

    /// <summary>时间戳微秒按六位零填充（无 tm 的 DLT 行走数值时间戳口径）。</summary>
    [Fact]
    public void DecodePage_timestamp_zero_padded_micros()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, dltRow: 0, tsSecs: 42, tsMicros: 7)).Rows[0];

        Assert.Equal("42.000007", row.Timestamp);
    }

    /// <summary>相对时间戳按 D2 公式呈现 分:秒.四位小数（四位与 0.1 毫秒计数一一对应）。</summary>
    [Fact]
    public void DecodePage_v4_dlt_row_tm_mm_ss_ffff()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, dltRow: 0, tm: 72_453, hasTm: true)).Rows[0];

        Assert.Equal("0:07.2453", row.Timestamp);
    }

    /// <summary>计数为零时四位小数补零。</summary>
    [Fact]
    public void DecodePage_v4_dlt_row_tm_zero_counts_zero_padded()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, dltRow: 0, tm: 0, hasTm: true)).Rows[0];

        Assert.Equal("0:00.0000", row.Timestamp);
    }

    /// <summary>分超 59 不进位不折算，原样呈现（本 change 任务 4.2）。</summary>
    [Fact]
    public void DecodePage_v4_dlt_row_tm_minutes_unbounded()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, dltRow: 0, tm: 54_000_000, hasTm: true)).Rows[0];

        Assert.Equal("90:00.0000", row.Timestamp);
    }

    /// <summary>无相对时间戳且数值时间戳缺省（二进制 DLT 源 ts 清零）时单元格留空。</summary>
    [Fact]
    public void DecodePage_v4_dlt_row_no_tm_no_ts_blank()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, dltRow: 0)).Rows[0];

        Assert.Null(row.Timestamp);
    }

    /// <summary>flags 未置 tm 位时 tm 槽值被忽略，仍走数值时间戳口径。</summary>
    [Fact]
    public void DecodePage_v4_tm_slot_ignored_without_flag()
    {
        var row = LogcorePageDecoder.DecodePage(BuildPage(
            rowCount: 1, dltRow: 0, tm: 999_999, tsSecs: 1, tsMicros: 2)).Rows[0];

        Assert.Equal("1.000002", row.Timestamp);
    }

    /// <summary>非 v4 页布局版本被显式拒绝，不按旧版本误读。</summary>
    [Fact]
    public void DecodePage_rejects_unknown_version()
    {
        var data = BuildPage(rowCount: 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 2);
        Assert.ThrowsAny<ArgumentException>(() => LogcorePageDecoder.DecodePage(data));
    }

    /// <summary>
    /// 手工构造布局 v4 页缓冲（手写期望，不用实现回填）：头 56 + 行 96×n +
    /// tag / 异常 / 包名 / ECU / APID / CTID / Type / Subtype 八张字符串表（可选）+ 正文 blob。
    /// 行文本 = 时间 + 空格 + 消息。
    /// </summary>
    /// <summary>v4 页缓冲：版本号 4，行记录 96 字节；数值时间戳由偏移 80 / 88 解出，
    /// 相对时间戳 tm 由原填充槽偏移 92 解出、flags bit3 承载存在标志。</summary>
    public static byte[] BuildPage(
        int rowCount, bool noTag = false, uint firstOrd = 0,
        int crashRow = -1, byte crashKind = 0, string? exception = null, string? package = null,
        int dltRow = -1, string? ecu = null, string? apid = null, string? ctid = null,
        string? typeName = null, string? subtypeName = null, uint? session = null,
        byte messageCounter = 0, byte noar = 0, ulong tsSecs = 0, uint tsMicros = 0,
        uint tm = 0, bool hasTm = false)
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
        byte[][] ecuBytes = ecu is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(ecu)];
        byte[][] apidBytes = apid is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(apid)];
        byte[][] ctidBytes = ctid is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(ctid)];
        byte[][] typeBytes = typeName is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(typeName)];
        byte[][] subtypeBytes = subtypeName is null ? Array.Empty<byte[]>() : [Encoding.UTF8.GetBytes(subtypeName)];
        var lineBytes = lines.Select(Encoding.UTF8.GetBytes).ToArray();
        var textBytes = lineBytes.Sum(l => l.Length);

        var header = 56;
        var rowsArea = rowCount * 96;
        byte[][][] tables =
        [
            tagBytes, excBytes, pkgBytes, ecuBytes, apidBytes, ctidBytes, typeBytes, subtypeBytes,
        ];
        var tableArea = tables.Sum(t => t.Sum(b => 4 + b.Length));
        var data = new byte[header + rowsArea + tableArea + textBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)rowCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), firstOrd);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), (uint)tagBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), (uint)excBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), (uint)pkgBytes.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(28), (ulong)textBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), (uint)ecuBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), (uint)apidBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), (uint)ctidBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), (uint)typeBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(52), (uint)subtypeBytes.Length);

        var tableAt = header + rowsArea;
        foreach (var table in tables)
        {
            foreach (var value in table)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(tableAt), (uint)value.Length);
                tableAt += 4;
                value.CopyTo(data, tableAt);
                tableAt += value.Length;
            }
        }
        var blobStart = tableAt;

        for (var i = 0; i < rowCount; i++)
        {
            var rec = data.AsSpan(header + i * 96, 96);
            var line = lineBytes[i];
            const int timeLen = 12;   // "12:00:01.123" 定长
            var msgOff = timeLen + 1; // 空格之后
            var isCrash = i == crashRow;
            var isDlt = i == dltRow;
            var flags = (byte)((isCrash ? 0x01 : 0) | (isDlt && session is not null ? 0x04 : 0)
                | (isDlt && hasTm ? 0x08 : 0));

            BinaryPrimitives.WriteUInt32LittleEndian(rec, (uint)(10 + i));          // ord
            rec[4] = (byte)(3 + i * 2);                                             // level
            rec[5] = flags;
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
            BinaryPrimitives.WriteUInt32LittleEndian(rec[52..],                     // ecuRef
                isDlt && ecu is not null ? 0u : uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[56..],                     // apidRef
                isDlt && apid is not null ? 0u : uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[60..],                     // ctidRef
                isDlt && ctid is not null ? 0u : uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[64..],                     // typeRef
                isDlt && typeName is not null ? 0u : uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[68..],                     // subtypeRef
                isDlt && subtypeName is not null ? 0u : uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[72..],                     // session
                isDlt ? session ?? 0u : 0u);
            rec[76] = isDlt ? messageCounter : (byte)0;
            rec[77] = isDlt ? noar : (byte)0;
            BinaryPrimitives.WriteUInt64LittleEndian(rec[80..], isDlt ? tsSecs : 0ul);   // tsSecs
            BinaryPrimitives.WriteUInt32LittleEndian(rec[88..], isDlt ? tsMicros : 0u);  // tsMicros
            BinaryPrimitives.WriteUInt32LittleEndian(rec[92..], isDlt ? tm : 0u);        // tm（v4 原填充槽）
            line.CopyTo(data, blobStart + lineBytes.Take(i).Sum(l => l.Length));
        }
        return data;
    }
}
