using System.Text;
using Next.App.Localization;
using Next.Interop;

namespace Next.App.Services;

/// <summary>上下文区一行：对外行号（与 `#` 列、「完整记录」标题同口径）、整行规范文本与锚点标记。</summary>
public sealed record RecordContextLine(long LineNumber, string Text, bool IsAnchor);

/// <summary>上下文读取结果：可用时携带行集（升序），任何失败降级为不可用（design D4）。</summary>
public sealed record RecordContextResult(bool Available, IReadOnlyList<RecordContextLine> Lines)
{
    public static readonly RecordContextResult Unavailable = new(false, []);
}

/// <summary>
/// 记录上下文读取（design D3/D4）：默认锚点前后各 10 行，经引擎上下文窗口接口读取；
/// 每行展示整行规范文本（<see cref="LogcorePageRow.Raw"/>，与详情原文同口径），不按列拆分。
/// 调用失败、越界或解码失败一律降级为不可用结果，MUST NOT 抛出到 UI 线程导致窗口打不开。
/// </summary>
public sealed class RecordContextReader
{
    /// <summary>默认窗口：锚点前后各 10 行（design D3；大小可配置不在本期）。</summary>
    public const int DefaultBefore = 10;
    public const int DefaultAfter = 10;

    readonly IContextFetcher _fetcher;
    readonly LogcoreLineNumbering _numbering;

    public RecordContextReader(IContextFetcher fetcher, LogcoreLineNumbering? numbering = null)
    {
        _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
        _numbering = numbering ?? LogcoreLineNumbering.Document;
    }

    public RecordContextResult Read(long anchor)
    {
        try
        {
            var rows = _fetcher.GetContext(anchor, DefaultBefore, DefaultAfter);
            var lines = rows
                .OrderBy(static row => row.Ord)
                .Select(row => new RecordContextLine(
                    _numbering.ToDisplay(row.Ord),
                    Encoding.UTF8.GetString(row.Raw),
                    row.Ord == anchor))
                .ToArray();
            return new RecordContextResult(true, lines);
        }
        catch (Exception)
        {
            return RecordContextResult.Unavailable;
        }
    }
}

/// <summary>编码线格式值 → 本地化键映射与状态栏展示段（design D7）。</summary>
public static class EncodingLabels
{
    /// <summary>descriptor <c>encoding</c> 线格式值（engine 契约：恒为具体编码，无 Auto）对应的本地化键；未知值返回 null。</summary>
    public static string? KeyForWire(string? wire) => wire switch
    {
        "Utf8" => "Encoding.Utf8",
        "Gbk" => "Encoding.Gbk",
        "Utf16Le" => "Encoding.Utf16Le",
        "Utf16Be" => "Encoding.Utf16Be",
        _ => null,
    };

    /// <summary>状态栏编码段：无键时不产生任何附加段（不残留、不显示未知值）。</summary>
    public static string? StatusSuffix(string? wire, LocalizationService loc) =>
        KeyForWire(wire) is { } key ? "  ·  " + loc[key] : null;
}
