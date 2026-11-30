namespace Next.App.Services;

/// <summary>崩溃类别角标（design D2）：J=Java、N=原生、R=ANR、T=Tombstone、?=未知。</summary>
public enum CrashBadgeKind
{
    None,
    Java,
    Native,
    Anr,
    Tombstone,
    Unknown,
}

/// <summary>
/// 崩溃类别到角标字母与主题令牌键的唯一映射（design D2/D3）：
/// 解码层保留 core 原始字节，展示层只经这里取字母与颜色键，未知类别兜底为中性角标。
/// </summary>
public static class CrashBadge
{
    public static CrashBadgeKind FromKind(byte? kind) => kind switch
    {
        null => CrashBadgeKind.None,
        0 => CrashBadgeKind.Java,
        1 => CrashBadgeKind.Native,
        2 => CrashBadgeKind.Anr,
        3 => CrashBadgeKind.Tombstone,
        _ => CrashBadgeKind.Unknown,
    };

    /// <summary>角标字母；非崩溃返回 null。</summary>
    public static string? Glyph(CrashBadgeKind kind) => kind switch
    {
        CrashBadgeKind.None => null,
        CrashBadgeKind.Java => "J",
        CrashBadgeKind.Native => "N",
        CrashBadgeKind.Anr => "R",
        CrashBadgeKind.Tombstone => "T",
        _ => "?",
    };

    /// <summary>角标色令牌键；非崩溃返回 null。</summary>
    public static string? BadgeBrushKey(CrashBadgeKind kind) =>
        kind == CrashBadgeKind.None ? null : "Crash." + Suffix(kind) + ".Badge";

    /// <summary>行底色令牌键；非崩溃返回 null。</summary>
    public static string? RowBrushKey(CrashBadgeKind kind) =>
        kind == CrashBadgeKind.None ? null : "Crash." + Suffix(kind) + ".Row";

    /// <summary>详情窗口的本地化类别名键；非崩溃按未知兜底。</summary>
    public static string CategoryKey(CrashBadgeKind kind) =>
        "Crash.Kind." + (kind == CrashBadgeKind.None ? "Unknown" : Suffix(kind));

    static string Suffix(CrashBadgeKind kind) => kind switch
    {
        CrashBadgeKind.Java => "Java",
        CrashBadgeKind.Native => "Native",
        CrashBadgeKind.Anr => "Anr",
        CrashBadgeKind.Tombstone => "Tombstone",
        _ => "Unknown",
    };
}
