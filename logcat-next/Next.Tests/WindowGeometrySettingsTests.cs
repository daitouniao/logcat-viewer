using System.Text.Json;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>窗口几何设置键的容错读取、原子写入与并发保存（spec next/desktop-integration / design D1/D9）。</summary>
public class WindowGeometrySettingsTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-geometry-settings-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    [Fact]
    public void MissingGeometryYieldsNullAndKeepsOtherSettings()
    {
        var path = TempSettingsPath();
        try
        {
            File.WriteAllText(path, """{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark" }""");
            var loaded = new JsonNextSettingsStore(path).Load();

            Assert.Null(loaded!.WindowGeometry);
            Assert.Equal("en", loaded.Lang);
            Assert.Equal("dark", loaded.Theme);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RoundTripsGeometryIncludingNegativeCoordinatesAndMaximized()
    {
        var path = TempSettingsPath();
        try
        {
            var store = new JsonNextSettingsStore(path);
            store.Save(new NextSettings
            {
                WindowGeometry = new WindowGeometrySettings
                {
                    X = -640.5, Y = 24, Width = 900, Height = 650, Maximized = true,
                },
            });

            var loaded = store.Load()!.WindowGeometry!;
            Assert.Equal(-640.5, loaded.X);
            Assert.Equal(24, loaded.Y);
            Assert.Equal(900, loaded.Width);
            Assert.Equal(650, loaded.Height);
            Assert.True(loaded.Maximized);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("\"broken\"")]
    [InlineData("""{ "X": 10, "Y": 10, "Width": 800, "Height": 600 }""")]
    [InlineData("""{ "X": 10, "Y": 10, "Width": 0, "Height": 600, "Maximized": false }""")]
    [InlineData("""{ "X": 10, "Y": 10, "Width": 800, "Height": -1, "Maximized": false }""")]
    [InlineData("""{ "X": "10", "Y": 10, "Width": 800, "Height": 600, "Maximized": false }""")]
    [InlineData("""{ "X": 10, "Y": 10, "Width": 800, "Height": 600, "Maximized": "true" }""")]
    public void CorruptGeometrySectionIsDroppedWithoutAffectingOtherKeys(string section)
    {
        var path = TempSettingsPath();
        try
        {
            File.WriteAllText(path, $$"""{ "SchemaVersion": 1, "Lang": "en", "Theme": "light", "WindowGeometry": {{section}} }""");
            var loaded = new JsonNextSettingsStore(path).Load();

            Assert.Null(loaded!.WindowGeometry);
            Assert.Equal("en", loaded.Lang);
            Assert.Equal("light", loaded.Theme);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SaveDropsUnknownKeysAndKeepsSchemaVersionOne()
    {
        var path = TempSettingsPath();
        try
        {
            File.WriteAllText(path,
                """{ "SchemaVersion": 1, "Lang": "en", "FutureKey": 42 }""");
            var store = new JsonNextSettingsStore(path);
            var loaded = store.Load()!;
            loaded.WindowGeometry = new WindowGeometrySettings { X = 8, Y = 8, Width = 1200, Height = 720 };
            store.Save(loaded);

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("FutureKey", text);
            Assert.Contains("WindowGeometry", text);
            using var doc = JsonDocument.Parse(text);
            Assert.Equal(1, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ConcurrentSavesNeverLeaveHalfWrittenSettingsFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"next-concurrent-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "next-settings.json");
        try
        {
            var stores = Enumerable.Range(0, 4)
                .Select(_ => new JsonNextSettingsStore(path))
                .ToArray();
            Parallel.For(0, 80, i =>
            {
                stores[i % stores.Length].Save(new NextSettings
                {
                    Lang = i % 2 == 0 ? "zh-CN" : "en",
                    WindowGeometry = new WindowGeometrySettings
                    {
                        X = i, Y = i, Width = 800 + i, Height = 600 + i, Maximized = i % 3 == 0,
                    },
                });
            });

            var text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(text);
            Assert.Equal(1, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
            Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("WindowGeometry").ValueKind);
            Assert.Empty(Directory.GetFiles(dir, "next-settings.json.tmp.*"));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(dir))
            {
                File.Delete(file);
            }
            Directory.Delete(dir);
        }
    }
}
