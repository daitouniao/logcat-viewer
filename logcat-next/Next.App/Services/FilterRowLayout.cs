namespace Next.App.Services;

/// <summary>单个过滤行控件的摆放结果：可见性与画布坐标（左缘、宽）。</summary>
public readonly record struct FilterPlacement(bool Visible, double Left, double Width);

/// <summary>
/// 过滤行布局纯函数：输入框左端对齐列起点（列边界，与列头分隔线上下连续），
/// 宽取列宽；正文框宽度用 ColumnLayout.MessageWidth（next-filter-boundary-align）。
/// </summary>
public static class FilterRowLayout
{
    /// <summary>按维度列 id 决定条件控件位置；维度列不存在时不可见（DLT 无进程、线程）。</summary>
    public static FilterPlacement PlaceFor(ColumnLayout layout, string columnId)
    {
        var index = layout.IndexOf(columnId);
        if (index < 0)
        {
            return new FilterPlacement(false, 0, 0);
        }
        return new FilterPlacement(true, layout.Start(index), layout.Widths[index]);
    }
}
