namespace Next.App.Services;

/// <summary>
/// 整行文字着色决策（design D1）：所有纯文本列统一取该行级别的 Level.X 前景 token；
/// 标记行的行号列保留 Mark.Foreground，避免淹没标记状态。崩溃角标 / 选中底色
/// 由各自决策负责，不受级别色影响。token 键由本函数给出，画刷解析在渲染层。
/// </summary>
public readonly record struct RowTextPaint(string LevelBrushKey, string NumberBrushKey)
{
    public static RowTextPaint For(byte level, bool marked)
    {
        var levelKey = "Level." + LevelName(level);
        return new RowTextPaint(levelKey, marked ? "Mark.Foreground" : levelKey);
    }

    public static string LevelName(byte level) => level switch
    {
        1 => "Verbose",
        2 => "Debug",
        3 => "Info",
        4 => "Warn",
        5 => "Error",
        6 => "Fatal",
        7 => "Assert",
        _ => "Unknown",
    };
}
