using Next.App.Storage;

namespace Next.App.Services;

/// <summary>窗口三态的纯枚举表示（与 Avalonia WindowState 解耦，便于单测）。</summary>
public enum GeometryWindowState { Normal, Maximized, Minimized }

/// <summary>
/// 主窗口几何应用与关闭保存的可测桥接（design D2/D3/D4）：
/// 应用时注入回调、保存时由三态纯函数生成快照，真实窗口只负责采集当前屏幕与状态。
/// </summary>
public static class WindowGeometryController
{
    public delegate void GeometryApplier(GeometryRect rect, bool maximized);

    /// <summary>解析候选几何并交给注入的 applier；最大化时 applier 应先设正常态尺寸再置最大化。</summary>
    public static GeometryResolution ApplyInitial(
        WindowGeometrySettings? stored,
        IReadOnlyList<DisplayArea> displays,
        double currentScaling,
        GeometryApplier applier)
    {
        var resolved = WindowGeometryResolver.Resolve(stored, displays, currentScaling);
        applier(resolved.Rect, resolved.Maximized);
        return resolved;
    }

    /// <summary>
    /// 关闭三态保存快照：最大化写缓存正常态 + Maximized=true；
    /// 最小化写缺省几何 + Maximized=false；正常态写当前正常态几何。
    /// </summary>
    public static WindowGeometrySettings SnapshotForSave(
        GeometryWindowState state,
        GeometryRect lastNormalDip,
        GeometryRect defaultDip)
    {
        var rect = state switch
        {
            GeometryWindowState.Maximized => lastNormalDip,
            GeometryWindowState.Minimized => defaultDip,
            _ => lastNormalDip,
        };
        return new WindowGeometrySettings
        {
            X = rect.X,
            Y = rect.Y,
            Width = rect.Width,
            Height = rect.Height,
            Maximized = state == GeometryWindowState.Maximized,
        };
    }

    /// <summary>物理像素位置 + DIP 客户区尺寸 → DIP 几何（design D4 唯一持久化单位）。</summary>
    public static GeometryRect CaptureNormal(
        double positionXPhysical,
        double positionYPhysical,
        double widthDip,
        double heightDip,
        double scaling)
    {
        var scale = scaling > 0 ? scaling : 1.0;
        return new GeometryRect(positionXPhysical / scale, positionYPhysical / scale, widthDip, heightDip);
    }
}

/// <summary>
/// 主窗口几何会话（design D2/D3）：拖动与缩放只缓存正常态，不写盘；
/// 关闭时按三态落盘一次，测试可注入 persist 断言写入次数与落盘值。
/// </summary>
public sealed class WindowGeometrySession
{
    readonly Action<WindowGeometrySettings> _persist;
    GeometryRect _lastNormal;
    GeometryWindowState _closingState;
    GeometryRect _closingNormal;

    public WindowGeometrySession(
        GeometryRect initialNormal,
        GeometryWindowState initialState,
        Action<WindowGeometrySettings> persist)
    {
        _lastNormal = initialNormal;
        _closingState = initialState;
        _closingNormal = initialNormal;
        _persist = persist;
    }

    public int SaveCount { get; private set; }

    /// <summary>窗口状态变化：仅缓存正常态几何，不写盘。</summary>
    public void ObserveState(GeometryWindowState state, GeometryRect? normalDip = null)
    {
        if (state == GeometryWindowState.Normal && normalDip is { } normal)
        {
            _lastNormal = normal;
        }
    }

    /// <summary>移动或缩放：仅更新缓存，不写盘。</summary>
    public void ObserveResize(GeometryRect normalDip) => _lastNormal = normalDip;

    /// <summary>捕获关闭瞬间状态与正常态几何（不写盘）。</summary>
    public void OnClosing(GeometryWindowState closingState, GeometryRect? normalDip = null)
    {
        _closingState = closingState;
        if (closingState == GeometryWindowState.Normal && normalDip is { } normal)
        {
            _lastNormal = normal;
        }
        _closingNormal = _lastNormal;
    }

    /// <summary>关闭收尾：按三态落盘一次。</summary>
    public void OnClosed(GeometryRect defaultDip)
    {
        _persist(WindowGeometryController.SnapshotForSave(_closingState, _closingNormal, defaultDip));
        SaveCount++;
    }
}
