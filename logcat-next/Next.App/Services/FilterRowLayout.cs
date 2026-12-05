namespace Next.App.Services;

/// <summary>单个过滤行控件的摆放结果：可见性与画布坐标（左缘、宽）。</summary>
public readonly record struct FilterPlacement(bool Visible, double Left, double Width);

/// <summary>
/// 过滤行布局纯函数（design D7）：输入框宽度 = 可用宽度减去固定列与正文左内边距；
/// 窄窗钳制到 0，保持既有右侧裁剪行为。
/// 维度控件摆放按列集决策（本 change 任务 2.3）：列集不含对应维度列时不呈现
/// （spec message-filter 条件输入可用性），否则按列起点对齐、宽取列宽。
/// </summary>
public static class FilterRowLayout
{
    public static double ComputeInputWidth(
        double availableWidth,
        double fixedWidth,
        double textPadding) =>
        Math.Max(0, availableWidth - fixedWidth - textPadding);

    /// <summary>按维度列 id 决定条件控件位置；维度列不存在时不可见（DLT 无进程、线程）。</summary>
    public static FilterPlacement PlaceFor(ColumnLayout layout, string columnId, double textPadding)
    {
        var index = layout.IndexOf(columnId);
        if (index < 0)
        {
            return new FilterPlacement(false, 0, 0);
        }
        return new FilterPlacement(true, textPadding + layout.Start(index), layout.Widths[index]);
    }
}
