namespace Next.App.Services;

/// <summary>套用 / 清除过滤的锚点（design D5）：锚点行文档行号 + 屏幕行偏移 + 套用前是否有选中。</summary>
public readonly record struct FilterAnchor(long DocRow, long RowOffset, bool HasSelection);

/// <summary>
/// 过滤锚点捕获纯函数（design D1/D5）：有选中行时锚点取 MarkTarget 规则（选择锚点行 → 选择集首行），
/// 偏移为锚点视图行号与视口首行之差；无选中行时锚点为可见首行、偏移为 0（design D3 行为零变化）。
/// 命中视图的视图行号 → 文档行号换算页未缓存时回退上次套用锚点、偏移按 0 退化（不报错）。
/// </summary>
public static class FilterAnchorCapture
{
    /// <param name="totalRows">当前视图总行数（0 视为无文档）。</param>
    /// <param name="isFilterActive">当前是否处于命中视图。</param>
    /// <param name="firstVisible">视口首行视图行号（已 clamp）。</param>
    /// <param name="anchor">选择锚点视图行号（最近一次普通 / Ctrl 单击）。</param>
    /// <param name="anchorInSelection">锚点当前仍在选择集内。</param>
    /// <param name="firstSelectedRow">选择集首行视图行号；无选择为 null。</param>
    /// <param name="docRowOf">视图行号 → 文档行号（命中视图页未缓存返回 null；全量视图恒等映射）。</param>
    /// <param name="fallbackDocRow">换算不可用时的回退锚点（上次套用锚点）。</param>
    public static FilterAnchor Capture(
        long totalRows,
        bool isFilterActive,
        long firstVisible,
        long? anchor,
        bool anchorInSelection,
        long? firstSelectedRow,
        Func<long, long?> docRowOf,
        long fallbackDocRow)
    {
        if (totalRows <= 0)
        {
            return new(0, 0, false);
        }
        if (firstSelectedRow is null)
        {
            // 无选中行：维持现状口径——全量视图取可见首行；命中视图取缓存文档行号或回退
            var docRow = !isFilterActive ? firstVisible : docRowOf(firstVisible) ?? fallbackDocRow;
            return new(docRow, 0, false);
        }
        var row = MarkTarget.Resolve(anchor, anchorInSelection, firstSelectedRow, firstVisible);
        if (!isFilterActive)
        {
            // 全量视图：视图行号即文档行号
            return new(row, row - firstVisible, true);
        }
        if (docRowOf(row) is not { } selectedDocRow)
        {
            // 锚点行页未就绪：回退上次套用锚点、偏移按 0 退化（design 风险节口径），
            // 但选中事实保留——收敛目标仍按有选中行下发，不误清选择
            return new(fallbackDocRow, 0, true);
        }
        return new(selectedDocRow, row - firstVisible, true);
    }
}
