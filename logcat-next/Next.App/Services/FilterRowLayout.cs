namespace Next.App.Services;

/// <summary>
/// 过滤行布局纯函数（design D7）：输入框宽度 = 可用宽度减去固定列与正文左内边距；
/// 窄窗钳制到 0，保持既有右侧裁剪行为。
/// </summary>
public static class FilterRowLayout
{
    public static double ComputeInputWidth(
        double availableWidth,
        double fixedWidth,
        double textPadding) =>
        Math.Max(0, availableWidth - fixedWidth - textPadding);
}
