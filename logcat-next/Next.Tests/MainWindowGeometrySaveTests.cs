using Next.App.Services;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>主窗口关闭三态落盘与拖动期间零写盘（tasks 3.2 / spec next/desktop-integration）。</summary>
public class MainWindowGeometrySaveTests
{
    static readonly GeometryRect Default = new(320, 173, 1280, 693);
    static readonly GeometryRect Normal = new(120, 90, 900, 650);

    static (WindowGeometrySession Session, List<WindowGeometrySettings> Saved) CreateSession()
    {
        var saved = new List<WindowGeometrySettings>();
        var session = new WindowGeometrySession(Normal, GeometryWindowState.Normal, saved.Add);
        return (session, saved);
    }

    [Fact]
    public void NormalCloseSavesCurrentNormalGeometry()
    {
        var (session, saved) = CreateSession();
        session.ObserveResize(new GeometryRect(200, 110, 1024, 720));
        session.OnClosing(GeometryWindowState.Normal, new GeometryRect(200, 110, 1024, 720));
        session.OnClosed(Default);

        Assert.Equal(1, session.SaveCount);
        var geometry = Assert.Single(saved);
        Assert.Equal(new GeometryRect(200, 110, 1024, 720),
            new GeometryRect(geometry.X, geometry.Y, geometry.Width, geometry.Height));
        Assert.False(geometry.Maximized);
    }

    [Fact]
    public void MaximizedCloseSavesCachedNormalGeometryNotFullScreen()
    {
        var (session, saved) = CreateSession();
        session.ObserveResize(new GeometryRect(140, 70, 960, 680));
        session.ObserveState(GeometryWindowState.Maximized);
        // 最大化态的窗口 Bounds（全屏）不参与保存
        session.OnClosing(GeometryWindowState.Maximized);
        session.OnClosed(Default);

        Assert.Equal(1, session.SaveCount);
        var geometry = Assert.Single(saved);
        Assert.Equal(140, geometry.X);
        Assert.Equal(70, geometry.Y);
        Assert.Equal(960, geometry.Width);
        Assert.Equal(680, geometry.Height);
        Assert.True(geometry.Maximized);
    }

    [Fact]
    public void MinimizedCloseSavesDefaultGeometryAndNormalFlag()
    {
        var (session, saved) = CreateSession();
        session.ObserveState(GeometryWindowState.Minimized);
        session.OnClosing(GeometryWindowState.Minimized);
        session.OnClosed(Default);

        Assert.Equal(1, session.SaveCount);
        var geometry = Assert.Single(saved);
        Assert.Equal(Default.X, geometry.X);
        Assert.Equal(Default.Y, geometry.Y);
        Assert.Equal(Default.Width, geometry.Width);
        Assert.Equal(Default.Height, geometry.Height);
        Assert.False(geometry.Maximized);
    }

    [Fact]
    public void DraggingAndResizingNeverWritesUntilClose()
    {
        var (session, saved) = CreateSession();
        for (var i = 0; i < 30; i++)
        {
            session.ObserveResize(new GeometryRect(100 + i, 80 + i, 800 + i, 600 + i));
        }
        Assert.Empty(saved);
        Assert.Equal(0, session.SaveCount);

        session.OnClosing(GeometryWindowState.Normal, new GeometryRect(129, 109, 829, 629));
        Assert.Empty(saved);
        Assert.Equal(0, session.SaveCount);

        session.OnClosed(Default);
        Assert.Equal(1, session.SaveCount);
        Assert.Equal(129, Assert.Single(saved).X);
    }

    [Fact]
    public void CaptureNormalConvertsPhysicalPositionToDip()
    {
        var rect = WindowGeometryController.CaptureNormal(240, 180, 900, 650, 1.5);

        Assert.Equal(160, rect.X);
        Assert.Equal(120, rect.Y);
        Assert.Equal(900, rect.Width);
        Assert.Equal(650, rect.Height);
    }
}
