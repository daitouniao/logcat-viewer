using Next.App.Storage;

namespace Next.App.Services;

/// <summary>DIP 单位矩形（design D4：持久化与几何校验的唯一单位）。</summary>
public readonly record struct GeometryRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Intersects(GeometryRect other) =>
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
}

/// <summary>单块显示器的 DIP 工作区与缩放倍率。</summary>
public readonly record struct DisplayArea(GeometryRect WorkingAreaDip, double Scaling, bool IsPrimary);

/// <summary>几何解析结果：最终生效 DIP 矩形、最大化标志、是否回退到缺省几何。</summary>
public readonly record struct GeometryResolution(GeometryRect Rect, bool Maximized, bool FellBack);

/// <summary>
/// 窗口几何校验与缩放换算纯函数（design D4）：不依赖真实窗口，便于确定性单元测试。
/// 与任一显示区不相交、宽高低于最小值、显示器缺失或记录为空时，一律回退主屏 2/3 工作区居中正常态。
/// </summary>
public static class WindowGeometryResolver
{
    public const double MinWidth = 320;
    public const double MinHeight = 240;
    public const double DefaultFillRatio = 2.0 / 3.0;

    /// <summary>主屏工作区 2/3 宽高居中；无可用显示区时给出安全的 1200×720 兜底。</summary>
    public static GeometryRect DefaultRect(IReadOnlyList<DisplayArea> displays)
    {
        var primary = displays.FirstOrDefault(d => d.IsPrimary);
        if (primary.WorkingAreaDip.Width <= 0 || primary.WorkingAreaDip.Height <= 0)
        {
            primary = displays.FirstOrDefault(d => d.WorkingAreaDip.Width > 0 && d.WorkingAreaDip.Height > 0);
        }
        if (primary.WorkingAreaDip.Width <= 0 || primary.WorkingAreaDip.Height <= 0)
        {
            return new GeometryRect(0, 0, 1200, 720);
        }

        var area = primary.WorkingAreaDip;
        var width = Math.Max(MinWidth, area.Width * DefaultFillRatio);
        var height = Math.Max(MinHeight, area.Height * DefaultFillRatio);
        if (width > area.Width) width = area.Width;
        if (height > area.Height) height = area.Height;
        return new GeometryRect(
            area.X + (area.Width - width) / 2.0,
            area.Y + (area.Height - height) / 2.0,
            width,
            height);
    }

    /// <summary>
    /// 解析候选几何：先按尺寸与相交性筛选归属显示器，再按目标显示器缩放做比例换算并 clamp。
    /// <paramref name="currentScaling"/> 为应用启动时主窗口的 RenderScaling；
    /// 当归属显示器与当前缩放不同，按两者 DIP 工作区比例映射位置与可见尺寸。
    /// </summary>
    public static GeometryResolution Resolve(
        WindowGeometrySettings? candidate,
        IReadOnlyList<DisplayArea> displays,
        double currentScaling)
    {
        var fallback = DefaultRect(displays);
        if (candidate is null)
        {
            return new GeometryResolution(fallback, false, true);
        }
        if (!double.IsFinite(candidate.X) || !double.IsFinite(candidate.Y)
            || !double.IsFinite(candidate.Width) || !double.IsFinite(candidate.Height)
            || candidate.Width < MinWidth || candidate.Height < MinHeight)
        {
            return new GeometryResolution(fallback, false, true);
        }

        var rect = new GeometryRect(candidate.X, candidate.Y, candidate.Width, candidate.Height);
        var source = FindDisplay(rect, displays);
        if (source is null)
        {
            return new GeometryResolution(fallback, false, true);
        }

        var sourceArea = source.Value.WorkingAreaDip;
        var target = PickTargetDisplay(displays, currentScaling);
        var targetArea = target.WorkingAreaDip;
        GeometryRect resolved;

        if (Math.Abs(source.Value.Scaling - target.Scaling) > 0.01
            && sourceArea.Width > 0 && sourceArea.Height > 0
            && targetArea.Width > 0 && targetArea.Height > 0)
        {
            // 跨不同显示缩放：按 DIP 工作区相对比例映射，保持窗口落点与可见尺寸比例一致
            var relX = (rect.X - sourceArea.X) / sourceArea.Width;
            var relY = (rect.Y - sourceArea.Y) / sourceArea.Height;
            var relW = rect.Width / sourceArea.Width;
            var relH = rect.Height / sourceArea.Height;
            var width = Clamp(relW * targetArea.Width, Math.Min(MinWidth, targetArea.Width), targetArea.Width);
            var height = Clamp(relH * targetArea.Height, Math.Min(MinHeight, targetArea.Height), targetArea.Height);
            var x = Clamp(targetArea.X + relX * targetArea.Width, targetArea.X, targetArea.Right - width);
            var y = Clamp(targetArea.Y + relY * targetArea.Height, targetArea.Y, targetArea.Bottom - height);
            resolved = new GeometryRect(x, y, width, height);
        }
        else
        {
            var width = Math.Min(rect.Width, sourceArea.Width);
            var height = Math.Min(rect.Height, sourceArea.Height);
            var x = Clamp(rect.X, sourceArea.X, sourceArea.Right - width);
            var y = Clamp(rect.Y, sourceArea.Y, sourceArea.Bottom - height);
            resolved = new GeometryRect(x, y, width, height);
        }

        return new GeometryResolution(resolved, candidate.Maximized, false);
    }

    /// <summary>中心点所在显示器优先，其次按相交面积最大；完全不相交返回 null。</summary>
    static DisplayArea? FindDisplay(GeometryRect rect, IReadOnlyList<DisplayArea> displays)
    {
        DisplayArea? best = null;
        var bestScore = 0.0;
        foreach (var display in displays)
        {
            var area = display.WorkingAreaDip;
            if (display.Scaling <= 0 || area.Width <= 0 || area.Height <= 0 || !rect.Intersects(area))
            {
                continue;
            }
            var overlapW = Math.Min(rect.Right, area.Right) - Math.Max(rect.X, area.X);
            var overlapH = Math.Min(rect.Bottom, area.Bottom) - Math.Max(rect.Y, area.Y);
            var centerX = rect.X + rect.Width / 2.0;
            var centerY = rect.Y + rect.Height / 2.0;
            var centerInside = centerX >= area.X && centerX <= area.Right
                && centerY >= area.Y && centerY <= area.Bottom;
            var score = (centerInside ? 1e12 : 0) + overlapW * overlapH;
            if (score > bestScore)
            {
                bestScore = score;
                best = display;
            }
        }
        return best;
    }

    /// <summary>目标显示器：优先与当前缩放一致的主屏，否则取主屏或首块可用屏。</summary>
    static DisplayArea PickTargetDisplay(IReadOnlyList<DisplayArea> displays, double currentScaling)
    {
        var usable = displays.Where(d => d.Scaling > 0 && d.WorkingAreaDip.Width > 0 && d.WorkingAreaDip.Height > 0).ToList();
        if (usable.Count == 0)
        {
            return new DisplayArea(new GeometryRect(0, 0, 0, 0), 0, false);
        }
        foreach (var display in usable)
        {
            if (display.IsPrimary && Math.Abs(display.Scaling - currentScaling) <= 0.01)
            {
                return display;
            }
        }
        foreach (var display in usable)
        {
            if (display.IsPrimary)
            {
                return display;
            }
        }
        return usable[0];
    }

    static double Clamp(double value, double min, double max) =>
        Math.Max(min, Math.Min(max, value));
}
