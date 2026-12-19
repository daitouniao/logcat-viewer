using Next.App.Services;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>主窗口启动几何应用：注入解析结果断言有效恢复、最大化还原态、离屏回退与首次启动缺省（tasks 3.1）。</summary>
public class MainWindowGeometryApplyTests
{
    static readonly DisplayArea Primary = new(new GeometryRect(0, 0, 1920, 1040), 1.0, true);
    static readonly DisplayArea[] Displays = [Primary];

    static (GeometryRect Rect, bool Maximized) Apply(WindowGeometrySettings? stored, double scaling = 1.0)
    {
        GeometryRect applied = default;
        var maximized = false;
        var calls = 0;
        var result = WindowGeometryController.ApplyInitial(stored, Displays, scaling, (rect, flag) =>
        {
            applied = rect;
            maximized = flag;
            calls++;
        });
        Assert.Equal(1, calls);
        Assert.Equal(result.Rect, applied);
        Assert.Equal(result.Maximized, maximized);
        return (applied, maximized);
    }

    [Fact]
    public void AppliesValidStoredGeometry()
    {
        var (rect, maximized) = Apply(new WindowGeometrySettings
        {
            X = 120, Y = 90, Width = 900, Height = 650, Maximized = false,
        });

        Assert.Equal(new GeometryRect(120, 90, 900, 650), rect);
        Assert.False(maximized);
    }

    [Fact]
    public void AppliesMaximizedWithNormalRestoreGeometry()
    {
        var (rect, maximized) = Apply(new WindowGeometrySettings
        {
            X = 120, Y = 90, Width = 900, Height = 650, Maximized = true,
        });

        // 正常态几何保留用于还原；窗口启动流程先设位置尺寸再置最大化
        Assert.Equal(new GeometryRect(120, 90, 900, 650), rect);
        Assert.True(maximized);
    }

    [Fact]
    public void OffScreenGeometryFallsBackToDefaultWithoutError()
    {
        var (rect, maximized) = Apply(new WindowGeometrySettings
        {
            X = 5000, Y = 5000, Width = 900, Height = 650, Maximized = true,
        });

        Assert.Equal(WindowGeometryResolver.DefaultRect(Displays), rect);
        Assert.False(maximized);
    }

    [Fact]
    public void FirstLaunchWithoutRecordUsesDefault()
    {
        var (rect, maximized) = Apply(null);

        Assert.Equal(WindowGeometryResolver.DefaultRect(Displays), rect);
        Assert.Equal(1280, rect.Width);
        Assert.False(maximized);
    }
}
