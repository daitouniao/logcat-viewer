using System.Text.Json;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>日志字号档位的持久化与容错（spec next/desktop-integration）。</summary>
public class LogFontSizeSettingsTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-font-size-settings-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    [Fact]
    public void MissingFontSizeUsesDefaultTen()
    {
        var path = TempSettingsPath();
        try
        {
            File.WriteAllText(path, """{ "SchemaVersion": 1, "Lang": "zh-CN" }""");
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal(10, service.LogFontSize);
            Assert.Equal("zh-CN", service.Lang);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(14)]
    public void RoundTripsAllowedSizes(int size)
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetLogFontSize(size);

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
            Assert.Equal(size, reloaded.LogFontSize);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(1, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("99")]
    [InlineData("0")]
    [InlineData("\"12\"")]
    [InlineData("13.5")]
    [InlineData("null")]
    public void InvalidFontSizeFallsBackToTenAndKeepsOtherSettings(string raw)
    {
        var path = TempSettingsPath();
        try
        {
            File.WriteAllText(path,
                $$"""{ "SchemaVersion": 1, "Lang": "en", "Theme": "dark", "LogFontSize": {{raw}} }""");
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal(10, service.LogFontSize);
            Assert.Equal("en", service.Lang);
            Assert.Equal("dark", service.Theme);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SetLogFontSizeIgnoresDisallowedValues()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetLogFontSize(12);
            service.SetLogFontSize(99);
            service.SetLogFontSize(13);

            Assert.Equal(12, service.LogFontSize);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(12, doc.RootElement.GetProperty("LogFontSize").GetInt32());
        }
        finally { File.Delete(path); }
    }
}
