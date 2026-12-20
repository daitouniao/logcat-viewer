using Xunit;
using Next.App.Storage;
using Next.App.Services;

namespace Next.Tests;

/// <summary>
/// 过滤快照与其他设置项共存（本 change 任务 2.2/D1）：按格式各成一套、整体落盘互不覆盖、
/// 清除后移除该格式键、缺键按未设置过滤。
/// </summary>
public class FilterStateIsolationTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-settings-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    [Fact]
    public void FilterStateIsKeptPerFormat()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetFilterState("Logcat", new FilterSnapshotSettings { Message = "timeout" });
            service.SetFilterState("Dlt", new FilterSnapshotSettings { Ecu = "ECU1" });

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal("timeout", reloaded.FilterStateFor("Logcat")!.Message);
            Assert.Null(reloaded.FilterStateFor("Logcat")!.Ecu);
            Assert.Equal("ECU1", reloaded.FilterStateFor("Dlt")!.Ecu);
            Assert.Null(reloaded.FilterStateFor("Dlt")!.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>空快照等价于清除：该格式键移除，重启后不再恢复（spec 清除过滤后不再恢复）。</summary>
    [Fact]
    public void EmptySnapshotDropsFormatKey()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetFilterState("Logcat", new FilterSnapshotSettings { Message = "timeout" });
            service.SetFilterState("Logcat", new FilterSnapshotSettings());

            Assert.Null(service.FilterStateFor("Logcat"));

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
            Assert.Null(reloaded.FilterStateFor("Logcat"));
            Assert.DoesNotContain("FilterByFormat", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>十四类设置交替修改后同时保留（spec next/app-storage 设置项互不覆盖）。</summary>
    [Fact]
    public void FilterStateCoexistsWithAllOtherSettings()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetLanguage("en");
            service.SetTheme("dark");
            service.AddRecentFile(@"C:\logs\a.log");
            service.SetColumnWidths("Logcat", new Dictionary<string, double>
            {
                ["row"] = 70, ["time"] = 128, ["pid"] = 68, ["tid"] = 68, ["level"] = 30, ["tag"] = 200,
            });
            service.SetHiddenColumns("Dlt", ["pid", "tid"]);
            service.SetDltType(DltMessageType.NwTrace, false);
            service.SetFileProxy(new FileProxySettings { Mode = "auto", PipeName = "logcat-fileproxy" });
            service.ToggleFavorite(FavoriteDimension.Tag, "Activity");
            service.SetWindowGeometry(new WindowGeometrySettings
            {
                X = 10, Y = 20, Width = 1200, Height = 800, Maximized = false,
            });
            service.SetLogFontSize(12);
            service.SetFilterState("Logcat", new FilterSnapshotSettings
            {
                Message = "timeout",
                LevelMask = 0b1000,
                CrashKinds = [2],
            });

            // 再写另一格式的过滤快照与主题：其余十三类设置项必须同时保留
            service.SetFilterState("Dlt", new FilterSnapshotSettings { Ecu = "ECU1", PidExclude = true });
            service.SetTheme("light");

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal("en", reloaded.Lang);
            Assert.Equal("light", reloaded.Theme);
            Assert.Equal<IEnumerable<string>>([@"C:\logs\a.log"], reloaded.RecentFiles);
            Assert.Equal(new double[] { 70, 128, 68, 68, 30, 200 },
                reloaded.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
            Assert.Equal<IEnumerable<string>>(["pid", "tid"], reloaded.HiddenColumnsFor("Dlt"));
            Assert.False(reloaded.IsDltTypeEnabled(DltMessageType.NwTrace));
            Assert.True(reloaded.IsDltTypeEnabled(DltMessageType.Log));
            Assert.Equal("auto", reloaded.FileProxy!.Mode);
            Assert.Equal("logcat-fileproxy", reloaded.FileProxy.PipeName);
            Assert.Equal<IEnumerable<string>>(["Activity"], reloaded.FavoritesFor(FavoriteDimension.Tag));
            Assert.Equal(10, reloaded.WindowGeometry!.X);
            Assert.Equal(1200, reloaded.WindowGeometry.Width);
            Assert.Equal(12, reloaded.LogFontSize);
            Assert.Equal("timeout", reloaded.FilterStateFor("Logcat")!.Message);
            Assert.Equal(0b1000, reloaded.FilterStateFor("Logcat")!.LevelMask);
            Assert.Equal<int[]>([2], reloaded.FilterStateFor("Logcat")!.CrashKinds!.ToArray());
            Assert.Equal("ECU1", reloaded.FilterStateFor("Dlt")!.Ecu);
            Assert.True(reloaded.FilterStateFor("Dlt")!.PidExclude);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>改动其他设置项不得清除过滤快照（spec 修改过滤状态后切换主题反向口径）。</summary>
    [Fact]
    public void OtherSettingsChangesKeepFilterState()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetFilterState("Logcat", new FilterSnapshotSettings { Message = "start", MarkedOnly = true });

            service.SetLanguage("en");
            service.SetTheme("dark");
            service.AddRecentFile(@"C:\logs\b.log");
            service.SetLogFontSize(11);

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal("start", reloaded.FilterStateFor("Logcat")!.Message);
            Assert.True(reloaded.FilterStateFor("Logcat")!.MarkedOnly);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
