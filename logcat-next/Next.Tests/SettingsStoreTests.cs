using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>设置层（tasks 2.1 / 2.2）：版本、容错读、原子写、失败降级、互不覆盖。</summary>
[Collection("startup-log")]
public class SettingsStoreTests
{
    static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void RoundTripsKnownKeys()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var store = new JsonNextSettingsStore(path);

        store.Save(new NextSettings { Lang = "en", Theme = "dark" });
        var loaded = store.Load();

        Assert.NotNull(loaded);
        Assert.Equal("en", loaded!.Lang);
        Assert.Equal("dark", loaded.Theme);
    }

    [Fact]
    public void SaveWritesSchemaVersionAndPascalCaseKeys()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        new JsonNextSettingsStore(path).Save(new NextSettings { Lang = "zh-CN", Theme = "light" });

        var text = File.ReadAllText(path);
        Assert.Contains("\"SchemaVersion\": 1", text);
        Assert.Contains("\"Lang\":", text);
        Assert.Contains("\"Theme\":", text);
    }

    [Fact]
    public void CorruptFileYieldsDefaults()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, "{ not json");

        Assert.Null(new JsonNextSettingsStore(path).Load());
    }

    [Fact]
    public void UnknownVersionYieldsDefaults()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, """{ "SchemaVersion": 2, "Lang": "en" }""");

        Assert.Null(new JsonNextSettingsStore(path).Load());
    }

    [Fact]
    public void MissingVersionYieldsDefaults()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, """{ "Lang": "en", "Theme": "dark" }""");

        Assert.Null(new JsonNextSettingsStore(path).Load());
    }

    [Fact]
    public void IgnoresUnknownKeys()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, """{ "SchemaVersion": 1, "Lang": "en", "FutureKey": 42 }""");

        var loaded = new JsonNextSettingsStore(path).Load();
        Assert.Equal("en", loaded?.Lang);
    }

    /// <summary>中断残留的半成品不应被读取：只有完整替换后的文件才算数。</summary>
    [Fact]
    public void InterruptedWriteLeavesPreviousFile()
    {
        var dir = TempDirectory();
        var path = Path.Combine(dir, "next-settings.json");
        var store = new JsonNextSettingsStore(path);
        store.Save(new NextSettings { Lang = "zh-CN", Theme = "light" });
        // 唯一临时文件名口径（design D9）：任一进程残留的 .tmp.* 都不参与读取
        File.WriteAllText(path + ".tmp.1234.broken", "{ broken");

        var loaded = store.Load();
        Assert.Equal("zh-CN", loaded?.Lang);
        Assert.Equal("light", loaded?.Theme);
    }

    [Fact]
    public void SaveFailureDoesNotThrow()
    {
        var dir = TempDirectory();
        var fileAsParent = Path.Combine(dir, "blocked");
        File.WriteAllText(fileAsParent, "x");
        var store = new JsonNextSettingsStore(Path.Combine(fileAsParent, "next-settings.json"));

        store.Save(new NextSettings { Lang = "en" });
    }

    [Fact]
    public void SaveFailureWritesLog()
    {
        var dir = TempDirectory();
        var logPath = Path.Combine(dir, "next-startup.log");
        var fileAsParent = Path.Combine(dir, "blocked");
        File.WriteAllText(fileAsParent, "x");
        try
        {
            StartupLog.Initialize(logPath);
            new JsonNextSettingsStore(Path.Combine(fileAsParent, "next-settings.json"))
                .Save(new NextSettings { Lang = "en" });

            Assert.Contains("设置保存失败", File.ReadAllText(logPath));
        }
        finally
        {
            StartupLog.Initialize(null);
        }
    }

    [Fact]
    public void ThemeAndLanguagePersistIndependently()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var store = new JsonNextSettingsStore(path);
        store.Save(new NextSettings { Lang = "zh-CN", Theme = "dark" });

        var service = new NextSettingsService(store);
        service.SetTheme("light");
        service.SetLanguage("en");

        var reloaded = new JsonNextSettingsStore(path).Load();
        Assert.Equal("en", reloaded?.Lang);
        Assert.Equal("light", reloaded?.Theme);
    }

    [Fact]
    public void SessionOnlyStoreKeepsValuesInMemory()
    {
        var service = new NextSettingsService(new InMemorySettingsStore());
        service.SetLanguage("en");
        service.SetTheme("dark");

        Assert.Equal("en", service.Lang);
        Assert.Equal("dark", service.Theme);
    }

    // ── 最近文件键（spec next/recent-files / next/app-storage）──

    [Fact]
    public void SavesAndLoadsRecentFiles()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var store = new JsonNextSettingsStore(path);
        string[] recent = [@"C:\logs\a.log", @"\\server\share\b.log"];

        store.Save(new NextSettings { Lang = "en", Theme = "dark", RecentFiles = [.. recent] });
        var loaded = store.Load();

        Assert.Equal<IEnumerable<string>>(recent, loaded!.RecentFiles!);
    }

    [Fact]
    public void MissingRecentFilesKeyYieldsEmpty()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark" }""");

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.NotNull(loaded);
        Assert.Empty(loaded!.RecentFiles!);
    }

    [Fact]
    public void TruncatesOverlongRecentFilesOnLoad()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var entries = string.Join(",", Enumerable.Range(0, 12).Select(i => $"\"C:\\\\logs\\\\{i}.log\""));
        File.WriteAllText(path, $$"""{ "SchemaVersion": 1, "RecentFiles": [{{entries}}] }""");

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.Equal(10, loaded!.RecentFiles!.Count);
        Assert.Equal(@"C:\logs\0.log", loaded.RecentFiles[0]);
        Assert.Equal(@"C:\logs\9.log", loaded.RecentFiles[9]);
    }

    [Fact]
    public void SaveDropsUnknownKeys()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path,
            """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark", "FutureKey": 42 }""");
        var store = new JsonNextSettingsStore(path);

        store.Save(store.Load()!);

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("FutureKey", text);
        Assert.Contains("\"Lang\"", text);
    }

    // ── 列宽键（spec next/app-storage 列宽设置的容错读取）──

    /// <summary>旧版全局列宽键是只读迁移源：Load 可读，Save 后旧键不再出现在文件中。</summary>
    [Fact]
    public void LoadReadsLegacyColumnWidthsButSaveDropsKey()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path,
            """{ "SchemaVersion": 1, "Lang": "en", "ColumnWidths": [70, 130, 70, 70, 30, 200] }""");
        var store = new JsonNextSettingsStore(path);

        var loaded = store.Load()!;
        Assert.Equal(new double[] { 70, 130, 70, 70, 30, 200 }, loaded.ColumnWidths!);

        store.Save(loaded);

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("\"ColumnWidths\":", text);
        Assert.Contains("\"Lang\"", text);
    }

    [Fact]
    public void SavePreservesLanguageThemeRecentFiles()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var store = new JsonNextSettingsStore(path);

        store.Save(new NextSettings
        {
            Lang = "zh-CN",
            Theme = "dark",
            RecentFiles = [@"C:\logs\a.log"],
            ColumnWidthsByFormat = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal)
            {
                ["Logcat"] = new Dictionary<string, double>
                {
                    ["row"] = 62, ["time"] = 128, ["pid"] = 68, ["tid"] = 68, ["level"] = 30, ["tag"] = 200,
                },
            },
        });
        var loaded = store.Load();

        Assert.Equal("zh-CN", loaded!.Lang);
        Assert.Equal("dark", loaded.Theme);
        Assert.Equal<IEnumerable<string>>([@"C:\logs\a.log"], loaded.RecentFiles!);
        var widths = loaded.ColumnWidthsByFormat!["Logcat"];
        Assert.Equal(62, widths["row"]);
        Assert.Equal(200, widths["tag"]);
        Assert.Equal(6, widths.Count);
    }

    [Fact]
    public void MissingColumnWidthsYieldsDefaults()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark" }""");

        var service = new NextSettingsService(new JsonNextSettingsStore(path));

        Assert.Equal(ColumnLayout.LogcatDefault().Widths,
            service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
        Assert.Equal("en", service.Lang);
        Assert.Null(service.Value.ColumnWidths);
    }

    [Fact]
    public void WrongColumnWidthCountYieldsDefaults()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, """{ "SchemaVersion": 1, "Lang": "en", "ColumnWidths": [62, 128, 68] }""");

        var service = new NextSettingsService(new JsonNextSettingsStore(path));

        Assert.Equal(ColumnLayout.LogcatDefault().Widths,
            service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
        Assert.Equal("en", service.Lang);
    }

    [Fact]
    public void NonPositiveColumnWidthYieldsDefaults()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path,
            """{ "SchemaVersion": 1, "Lang": "en", "ColumnWidths": [62, 128, 68, 68, 30, 0] }""");

        var service = new NextSettingsService(new JsonNextSettingsStore(path));

        Assert.Equal(ColumnLayout.LogcatDefault().Widths,
            service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
        Assert.Equal("en", service.Lang);
    }

    [Fact]
    public void ColumnWidthsTypeMismatchKeepsOtherSettings()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path,
            """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark", "ColumnWidths": ["62", 128, 68, 68, 30, 200] }""");

        var service = new NextSettingsService(new JsonNextSettingsStore(path));

        Assert.Equal(ColumnLayout.LogcatDefault().Widths,
            service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
        Assert.Equal("en", service.Lang);
        Assert.Equal("dark", service.Theme);
    }

    /// <summary>低于最小值但为正值的旧版记录迁移后截到该列最小值（spec app-storage 容错读取）。</summary>
    [Fact]
    public void SettingsClampsBelowMinWidths()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path,
            """{ "SchemaVersion": 1, "ColumnWidths": [1, 1, 1, 1, 1, 1] }""");

        var service = new NextSettingsService(new JsonNextSettingsStore(path));
        var layout = service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns);

        Assert.Equal(ColumnLayout.RowColumnMinWidth, layout.Widths[0]);
        Assert.Equal(80, layout.Widths[1]);
        Assert.Equal(60, layout.Widths[5]);
    }

    [Fact]
    public void SetColumnWidthsPersists()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var service = new NextSettingsService(new JsonNextSettingsStore(path));

        service.SetColumnWidths("Logcat", new Dictionary<string, double>
        {
            ["row"] = 80, ["time"] = 140, ["pid"] = 70, ["tid"] = 70, ["level"] = 30, ["tag"] = 220,
        });

        var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
        Assert.Equal(new double[] { 80, 140, 70, 70, 30, 220 },
            reloaded.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
    }

    // ── 文件代理键（spec next/app-storage 本轮设置键面 / next/file-proxy）──

    [Fact]
    public void SavesAndLoadsFileProxySettings()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var store = new JsonNextSettingsStore(path);

        store.Save(new NextSettings
        {
            Lang = "en",
            FileProxy = new FileProxySettings
            {
                Mode = "on",
                PipeName = "logcat-fileproxy",
                LaunchFile = @"C:\tools\proxy.exe",
                LaunchArgs = "--serve {pipe}",
                LaunchTimeoutMs = 5000,
            },
        });
        var loaded = store.Load();

        Assert.Equal("on", loaded!.FileProxy!.Mode);
        Assert.Equal("logcat-fileproxy", loaded.FileProxy.PipeName);
        Assert.Equal(@"C:\tools\proxy.exe", loaded.FileProxy.LaunchFile);
        Assert.Equal("--serve {pipe}", loaded.FileProxy.LaunchArgs);
        Assert.Equal(5000, loaded.FileProxy.LaunchTimeoutMs);
        Assert.Equal("en", loaded.Lang);
    }

    [Fact]
    public void CorruptFileProxySectionFallsBackToNullAndKeepsOtherSettings()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path,
            """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark", "FileProxy": "broken" }""");
        var loaded = new JsonNextSettingsStore(path).Load();
        Assert.Null(loaded!.FileProxy);
        Assert.Equal("en", loaded.Lang);
        Assert.Equal("dark", loaded.Theme);

        var typed = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(typed,
            """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark", "FileProxy": { "Mode": 1, "PipeName": [], "LaunchTimeoutMs": "x" } }""");
        var loadedTyped = new JsonNextSettingsStore(typed).Load();
        Assert.Null(loadedTyped!.FileProxy);
        Assert.Equal("en", loadedTyped.Lang);
        Assert.Equal("dark", loadedTyped.Theme);
    }

    [Fact]
    public void SetFileProxyKeepsOtherSettings()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var service = new NextSettingsService(new JsonNextSettingsStore(path));
        service.SetLanguage("en");
        service.SetTheme("dark");
        service.AddRecentFile(@"C:\logs\a.log");
        service.SetColumnWidths("Logcat", new Dictionary<string, double>
        {
            ["row"] = 70, ["time"] = 128, ["pid"] = 68, ["tid"] = 68, ["level"] = 30, ["tag"] = 200,
        });

        service.SetFileProxy(new FileProxySettings
        {
            Mode = "auto",
            PipeName = "logcat-fileproxy",
            LaunchFile = "",
            LaunchTimeoutMs = 3000,
        });

        var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
        Assert.Equal("auto", reloaded.FileProxy!.Mode);
        Assert.Equal("", reloaded.FileProxy.LaunchFile);
        Assert.Equal("en", reloaded.Lang);
        Assert.Equal("dark", reloaded.Theme);
        Assert.Equal<IEnumerable<string>>([@"C:\logs\a.log"], reloaded.RecentFiles);
        Assert.Equal(new double[] { 70, 128, 68, 68, 30, 200 },
            reloaded.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths);
    }

    [Fact]
    public void FirstAdjustmentWritesByFormatRecord()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        var service = new NextSettingsService(new JsonNextSettingsStore(path));

        service.SetTheme("dark");
        Assert.DoesNotContain("ColumnWidths", File.ReadAllText(path));

        service.SetColumnWidths("Logcat", new Dictionary<string, double>
        {
            ["row"] = 70, ["time"] = 130, ["pid"] = 70, ["tid"] = 70, ["level"] = 30, ["tag"] = 200,
        });
        Assert.Contains("ColumnWidthsByFormat", File.ReadAllText(path));
        // 旧版全局列宽键不再回写（只读迁移源，本 change D2）
        Assert.DoesNotContain("\"ColumnWidths\":", File.ReadAllText(path));
    }
}
