namespace Next.App.Services;

/// <summary>
/// 崩溃行绘制决策（design D4）：底色令牌键与角标字母由崩溃类别唯一决定，
/// 与选中 / 标记态无关，因此叠加后角标仍会被绘制。
/// </summary>
public readonly record struct CrashPaint(string? RowBrushKey, string? BadgeGlyph)
{
    public bool IsCrash => BadgeGlyph is not null;

    public static CrashPaint For(byte? crashKind)
    {
        var kind = CrashBadge.FromKind(crashKind);
        return new CrashPaint(CrashBadge.RowBrushKey(kind), CrashBadge.Glyph(kind));
    }

    /// <summary>行号文本：标记时保留 ● 前缀；角标单独占槽位、不并入此串（design D2）。</summary>
    /// <summary>
    /// `#` 列序号文本（0 基源文件行号，对齐官方查看器 Index 口径）：已标记行以 `● ` 前缀。
    /// </summary>
    public static string NumberLabel(bool marked, uint ord) =>
        marked ? "● " + ord : ord.ToString();
}
