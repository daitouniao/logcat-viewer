using Next.App.Storage;

namespace Next.App.Services;

/// <summary>切字号时的视口锚点纯计算（design D6 / spec next/desktop-integration）。</summary>
public static class FontSizeViewportAnchor
{
    /// <summary>
    /// 以切换前视口首行行号为锚点，返回切换后的 Y 偏移并 clamp 到新内容高度内。
    /// 空文档（rowCount=0）或锚点越界时结果落在 [0, max]，不抛错、不归零非空滚动位置。
    /// </summary>
    public static double ComputeOffset(
        double oldOffsetY,
        int oldFontSize,
        int newFontSize,
        long rowCount,
        double viewportHeight)
    {
        var oldHeight = LogFontSizes.RowHeightFor(oldFontSize);
        var newHeight = LogFontSizes.RowHeightFor(newFontSize);
        var anchorRow = Math.Max(0L, (long)(oldOffsetY / oldHeight));
        var max = Math.Max(0.0, rowCount * newHeight - viewportHeight);
        return Math.Clamp(anchorRow * newHeight, 0.0, max);
    }

    /// <summary>当前视口首行行号；旧行高取自当前字号。</summary>
    public static long AnchorRow(double offsetY, int fontSize) =>
        Math.Max(0L, (long)(offsetY / LogFontSizes.RowHeightFor(fontSize)));
}
