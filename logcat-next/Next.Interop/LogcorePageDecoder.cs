using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Next.Interop;

/// <summary>
/// 页缓冲布局 v4 解码，并保证原生缓冲「无论成败都恰好释放一次」。
/// 头 56 字节：rows/startOrd/tagCount/excCount/pkgCount/textBytes 与五张 DLT 字符串表计数；
/// 行 96 字节定宽（偏移 80 / 88 为数值时间戳秒与微秒，偏移 92–95 为 DLT 相对时间戳计数，
/// 行标志 bit3 为其存在标志）；其后八张长度前缀字符串表与 UTF-8 正文 blob。释放责任经
/// <see cref="FreePage"/> 委托注入，便于测试断言恰好释放一次（design D6：解码后立即释放，不跨帧持有）。
/// </summary>
public static class LogcorePageDecoder
{
    const int HeaderBytes = 56;
    const int RowBytes = 96;
    const uint SupportedVersion = 4;
    const uint NoRef = uint.MaxValue;
    const byte FlagSession = 0x04;
    const byte FlagTm = 0x08;

    /// <summary>解码并释放。解析抛异常时缓冲仍被释放（finally 保证）。释放委托与导出签名同型。</summary>
    public static LogcorePageRow[] DecodeAndRelease(IntPtr buffer, UIntPtr length, LogcoreLibrary.FreePageFn free)
        => DecodePageAndRelease(buffer, length, free).Rows;

    /// <summary>解码出页头首行序号并释放缓冲；解析失败同样保证释放。</summary>
    public static LogcorePage DecodePageAndRelease(IntPtr buffer, UIntPtr length, LogcoreLibrary.FreePageFn free)
    {
        try
        {
            return DecodePage(buffer, length);
        }
        finally
        {
            free(buffer, length);
        }
    }

    /// <summary>纯解码，不释放缓冲。</summary>
    public static LogcorePageRow[] Decode(IntPtr buffer, UIntPtr length) => DecodePage(buffer, length).Rows;

    /// <summary>纯解码（含页头首行序号），不释放缓冲。</summary>
    public static LogcorePage DecodePage(IntPtr buffer, UIntPtr length)
    {
        var data = new byte[checked((int)(ulong)length)];
        Marshal.Copy(buffer, data, 0, data.Length);
        return DecodePage(data);
    }

    /// <summary>纯解码托管副本（测试直接喂字节用）。</summary>
    public static LogcorePageRow[] Decode(ReadOnlySpan<byte> span) => DecodePage(span).Rows;

    /// <summary>纯解码托管副本（含页头首行序号）。</summary>
    public static LogcorePage DecodePage(ReadOnlySpan<byte> span)
    {
        if (span.Length < HeaderBytes)
        {
            throw new ArgumentException("页缓冲不足 56 字节头", nameof(span));
        }
        var version = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
        if (version != SupportedVersion)
        {
            throw new ArgumentException($"不支持的页布局版本 {version}", nameof(span));
        }
        var rows = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
        // 页头第 4 字段（偏移 12）= 本页首行的结果集序号；空页为 0（core 既定行为）
        var firstOrd = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
        var tagCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
        var excCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
        var pkgCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
        var textBytes = (int)BinaryPrimitives.ReadUInt64LittleEndian(span[28..]);
        var ecuCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[36..]);
        var apidCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[40..]);
        var ctidCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[44..]);
        var typeCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[48..]);
        var subtypeCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[52..]);
        var at = HeaderBytes + checked(rows * RowBytes);
        if (span.Length < at + textBytes)
        {
            throw new ArgumentException("页缓冲长度与头字段不一致", nameof(span));
        }
        var tags = ReadTable(span, ref at, tagCount);
        var exceptions = ReadTable(span, ref at, excCount);
        var packages = ReadTable(span, ref at, pkgCount);
        var ecus = ReadTable(span, ref at, ecuCount);
        var apids = ReadTable(span, ref at, apidCount);
        var ctids = ReadTable(span, ref at, ctidCount);
        var types = ReadTable(span, ref at, typeCount);
        var subtypes = ReadTable(span, ref at, subtypeCount);
        var blob = span.Slice(at, textBytes);

        var result = new LogcorePageRow[rows];
        for (var i = 0; i < rows; i++)
        {
            var rec = span.Slice(HeaderBytes + i * RowBytes, RowBytes);
            var textOff = (int)BinaryPrimitives.ReadUInt64LittleEndian(rec[28..]);
            var textLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[36..]);
            var raw = blob.Slice(textOff, textLen).ToArray();
            var flags = rec[5];
            var isCrash = (flags & 0x01) != 0;
            result[i] = new LogcorePageRow
            {
                Ord = BinaryPrimitives.ReadUInt32LittleEndian(rec),
                Level = rec[4],
                IsMarked = (flags & 0x02) != 0,
                Pid = BinaryPrimitives.ReadInt32LittleEndian(rec[8..]),
                Tid = BinaryPrimitives.ReadInt32LittleEndian(rec[12..]),
                Tag = Ref(tags, BinaryPrimitives.ReadUInt32LittleEndian(rec[40..])),
                CrashKind = isCrash ? rec[6] : null,
                ExceptionType = isCrash ? Ref(exceptions, BinaryPrimitives.ReadUInt32LittleEndian(rec[44..])) : null,
                Package = isCrash ? Ref(packages, BinaryPrimitives.ReadUInt32LittleEndian(rec[48..])) : null,
                Ecu = Ref(ecus, BinaryPrimitives.ReadUInt32LittleEndian(rec[52..])),
                Apid = Ref(apids, BinaryPrimitives.ReadUInt32LittleEndian(rec[56..])),
                Ctid = Ref(ctids, BinaryPrimitives.ReadUInt32LittleEndian(rec[60..])),
                TypeName = Ref(types, BinaryPrimitives.ReadUInt32LittleEndian(rec[64..])),
                SubtypeName = Ref(subtypes, BinaryPrimitives.ReadUInt32LittleEndian(rec[68..])),
                Session = (flags & FlagSession) != 0
                    ? BinaryPrimitives.ReadUInt32LittleEndian(rec[72..])
                    : null,
                MessageCounter = rec[76],
                Noar = rec[77],
                Timestamp = DecodeTimestamp(
                    (flags & FlagTm) != 0,
                    BinaryPrimitives.ReadUInt32LittleEndian(rec[92..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(rec[80..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(rec[88..])),
                Raw = raw,
                Time = Slice(raw,
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[20..]),
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[24..])),
                Message = Slice(raw,
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[16..]),
                    raw.Length),
            };
        }
        return new LogcorePage(result, firstOrd);
    }

    static string[] ReadTable(ReadOnlySpan<byte> data, ref int at, int count)
    {
        var values = new string[count];
        for (var i = 0; i < count; i++)
        {
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
            at += 4;
            values[i] = Encoding.UTF8.GetString(data.Slice(at, len));
            at += len;
        }
        return values;
    }

    static string? Ref(string[] table, uint index) =>
        index == NoRef ? null : table[index];

    /// <summary>DLT 时间戳：`秒.微秒`（微秒六位零填充）；两字段皆为 0 视为无值（非 DLT 源）。</summary>
    public static string? FormatTimestamp(ulong seconds, uint micros) =>
        seconds == 0 && micros == 0 ? null : $"{seconds}.{micros:D6}";

    /// <summary>
    /// 时间戳列取值判序（design D2）：有相对时间戳按 `分:秒.四位小数`（分不封顶，秒两位，
    /// 小数四位；1 计数 = 0.1 毫秒 = 0.0001 秒，四位小数与计数的原生分辨率一一对应）；
    /// 否则数值时间戳 `秒.微秒`（外部导出文本源）；两者皆无为空。
    /// </summary>
    public static string? DecodeTimestamp(bool hasTm, uint tm, ulong seconds, uint micros) =>
        hasTm
            ? $"{tm / 600_000}:{(tm / 10_000) % 60:D2}.{tm % 10_000:D4}"
            : FormatTimestamp(seconds, micros);

    static string Slice(ReadOnlySpan<byte> raw, int start, int len)
    {
        start = Math.Clamp(start, 0, raw.Length);
        len = Math.Clamp(len, 0, raw.Length - start);
        return len == 0 ? "" : Encoding.UTF8.GetString(raw.Slice(start, len));
    }
}
