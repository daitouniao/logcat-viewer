namespace Next.App.Services;

/// <summary>
/// 标记目标行解析纯函数（design D4）：选择锚点 → 选择集首行 → 视口首行。
/// 入参均为视图行号；调用方负责再换算为源文件行号。
/// </summary>
public static class MarkTarget
{
    /// <param name="anchor">最近一次普通 / Ctrl 单击的行（视图行号）。</param>
    /// <param name="anchorInSelection">锚点当前仍在选择集内。</param>
    /// <param name="firstSelectedRow">选择集首行；无选择为 null。</param>
    /// <param name="firstVisibleRow">视口首行（无选择时的回退）。</param>
    public static long Resolve(long? anchor, bool anchorInSelection, long? firstSelectedRow, long firstVisibleRow)
    {
        if (anchor is { } value && anchorInSelection)
        {
            return value;
        }
        return firstSelectedRow ?? firstVisibleRow;
    }

    /// <summary>点击 / 双击坐标是否落在行号列（`#` 列），用于双击行号切换标记。</summary>
    public static bool IsRowNumberColumn(double x, double firstColumnEnd) =>
        x >= 0 && x < firstColumnEnd;
}
