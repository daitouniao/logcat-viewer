using Next.App.Services;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>十三类设置交替修改后同时保留，验证单一写入口的整体落盘口径（tasks 1.2）。</summary>
public class DesktopSettingsIsolationTests
{
    [Fact]
    public void AllThirteenSettingCategoriesSurviveAlternatingUpdates()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-settings-isolation-{Guid.NewGuid():N}.json");
        File.Delete(path);
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetLanguage("zh-CN");
            service.SetTheme("dark");
            service.AddRecentFile(@"C:\logs\a.log");
            service.SetColumnWidths("Logcat", new Dictionary<string, double>
            {
                ["row"] = 72, ["time"] = 132, ["pid"] = 68, ["tid"] = 68, ["level"] = 30, ["tag"] = 210,
            });
            service.SetHiddenColumns("Dlt", ["session"]);
            service.SetDltType(DltMessageType.Control, false);
            service.SetFileProxy(new FileProxySettings { Mode = "on", PipeName = "logcat-pipe" });
            service.ToggleFavorite(FavoriteDimension.Tag, "MyTag");
            service.ToggleFavorite(FavoriteDimension.Message, "MyMsg");
            service.ToggleFavorite(FavoriteDimension.Apid, "0x10");
            service.ToggleFavorite(FavoriteDimension.Ctid, "0x20");
            service.SetWindowGeometry(new WindowGeometrySettings
            {
                X = 40, Y = 30, Width = 1100, Height = 740, Maximized = false,
            });
            service.SetLogFontSize(12);

            // 交替再改一轮：后写项不得覆盖前写项
            service.SetLogFontSize(14);
            service.SetTheme("light");
            service.SetWindowGeometry(new WindowGeometrySettings
            {
                X = 60, Y = 50, Width = 1280, Height = 800, Maximized = true,
            });

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
            Assert.Equal("zh-CN", reloaded.Lang);
            Assert.Equal("light", reloaded.Theme);
            Assert.Equal<IEnumerable<string>>([@"C:\logs\a.log"], reloaded.RecentFiles);
            Assert.Equal(72, reloaded.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths[0]);
            Assert.Equal(["session"], reloaded.HiddenColumnsFor("Dlt"));
            Assert.False(reloaded.IsDltTypeEnabled(DltMessageType.Control));
            Assert.Equal("on", reloaded.FileProxy!.Mode);
            Assert.Equal("logcat-pipe", reloaded.FileProxy.PipeName);
            Assert.Equal(["MyTag"], reloaded.FavoritesFor(FavoriteDimension.Tag));
            Assert.Equal(["MyMsg"], reloaded.FavoritesFor(FavoriteDimension.Message));
            Assert.Equal(["0x10"], reloaded.FavoritesFor(FavoriteDimension.Apid));
            Assert.Equal(["0x20"], reloaded.FavoritesFor(FavoriteDimension.Ctid));
            Assert.Equal(60, reloaded.WindowGeometry!.X);
            Assert.Equal(1280, reloaded.WindowGeometry.Width);
            Assert.True(reloaded.WindowGeometry.Maximized);
            Assert.Equal(14, reloaded.LogFontSize);
        }
        finally { File.Delete(path); }
    }
}
