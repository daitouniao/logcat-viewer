using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 过滤锚点捕获纯函数（tasks 3.2，spec 正文过滤锚定）：有选中行取 MarkTarget 规则的锚点行
/// 与屏幕行偏移；无选中行维持可见首行口径；命中视图页未缓存回退上次锚点、偏移按 0 退化。
/// </summary>
public class FilterAnchorTests
{
    [Fact]
    public void FullViewWithSelectionUsesAnchorRowAndOffset()
    {
        // 全量视图：视图行号即文档行号；锚点行 503，视口首行 500，偏移 3
        var anchor = FilterAnchorCapture.Capture(
            totalRows: 1000, isFilterActive: false, firstVisible: 500,
            anchor: 503, anchorInSelection: true, firstSelectedRow: 503,
            docRowOf: _ => throw new InvalidOperationException("全量视图不应查缓存页"),
            fallbackDocRow: 0);

        Assert.Equal(new FilterAnchor(503, 3, HasSelection: true), anchor);
    }

    [Fact]
    public void CtrlMultiSelectionAnchorOutsideSelectionFallsBackToFirstSelected()
    {
        // Ctrl 多选后锚点行被取消勾选：取选择集首行（MarkTarget 规则）
        var anchor = FilterAnchorCapture.Capture(
            totalRows: 1000, isFilterActive: false, firstVisible: 500,
            anchor: 510, anchorInSelection: false, firstSelectedRow: 502,
            docRowOf: _ => throw new InvalidOperationException("全量视图不应查缓存页"),
            fallbackDocRow: 0);

        Assert.Equal(new FilterAnchor(502, 2, HasSelection: true), anchor);
    }

    [Fact]
    public void NoSelectionInFullViewKeepsFirstVisible()
    {
        var anchor = FilterAnchorCapture.Capture(
            totalRows: 1000, isFilterActive: false, firstVisible: 1000,
            anchor: null, anchorInSelection: false, firstSelectedRow: null,
            docRowOf: _ => throw new InvalidOperationException("全量视图不应查缓存页"),
            fallbackDocRow: 0);

        Assert.Equal(new FilterAnchor(1000, 0, HasSelection: false), anchor);
    }

    [Fact]
    public void FilteredViewWithSelectionMapsDocRowAndOffset()
    {
        // 命中视图：锚点视图行 12 → 缓存页文档行号 4000；视口首行 10，偏移 2
        var anchor = FilterAnchorCapture.Capture(
            totalRows: 50, isFilterActive: true, firstVisible: 10,
            anchor: 12, anchorInSelection: true, firstSelectedRow: 12,
            docRowOf: row => row == 12 ? 4000 : 3800,
            fallbackDocRow: 0);

        Assert.Equal(new FilterAnchor(4000, 2, HasSelection: true), anchor);
    }

    [Fact]
    public void FilteredViewUncachedAnchorRowFallsBackWithZeroOffset()
    {
        // 页未就绪：回退上次套用锚点、偏移按 0 退化（不报错，行为退化为贴顶）
        var anchor = FilterAnchorCapture.Capture(
            totalRows: 50, isFilterActive: true, firstVisible: 10,
            anchor: 12, anchorInSelection: true, firstSelectedRow: 12,
            docRowOf: _ => null,
            fallbackDocRow: 3900);

        Assert.Equal(new FilterAnchor(3900, 0, HasSelection: true), anchor);
    }

    [Fact]
    public void NoSelectionInFilteredViewUsesCachedOrFallback()
    {
        var cached = FilterAnchorCapture.Capture(
            totalRows: 50, isFilterActive: true, firstVisible: 10,
            anchor: null, anchorInSelection: false, firstSelectedRow: null,
            docRowOf: _ => 4096,
            fallbackDocRow: 3900);
        Assert.Equal(new FilterAnchor(4096, 0, HasSelection: false), cached);

        var fallback = FilterAnchorCapture.Capture(
            totalRows: 50, isFilterActive: true, firstVisible: 10,
            anchor: null, anchorInSelection: false, firstSelectedRow: null,
            docRowOf: _ => null,
            fallbackDocRow: 3900);
        Assert.Equal(new FilterAnchor(3900, 0, HasSelection: false), fallback);
    }

    [Fact]
    public void EmptyDocumentYieldsZeroAnchorWithoutSelection()
    {
        var anchor = FilterAnchorCapture.Capture(
            totalRows: 0, isFilterActive: false, firstVisible: 0,
            anchor: null, anchorInSelection: false, firstSelectedRow: null,
            docRowOf: _ => throw new InvalidOperationException("空文档不应查缓存页"),
            fallbackDocRow: 0);

        Assert.Equal(new FilterAnchor(0, 0, HasSelection: false), anchor);
    }
}
