using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// 设置文件新增键缺失与损坏的容错（本 change 任务 2.7/D8）：新键缺失按缺省、读损坏只丢该键、
/// SchemaVersion 不升（仍为 1）。
/// </summary>
public class SettingsLegacyMissingKeysTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-legacy-settings-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    static NextSettingsService Read(string json, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return new NextSettingsService(new JsonNextSettingsStore(path));
    }

    [Fact]
    public void MissingNewKeysUseDefaults()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""
                { "SchemaVersion": 1, "Lang": "zh-CN", "Theme": "dark" }
                """, path);

            Assert.False(service.HasHiddenColumns("Dlt"));
            Assert.Empty(service.HiddenColumnsFor("Dlt"));
            Assert.Equal("zh-CN", service.Lang);
            Assert.Equal("dark", service.Theme);
            foreach (var type in DltMessageTypes.All)
            {
                Assert.True(service.IsDltTypeEnabled(type));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>单个键损坏只丢该键，其他设置（语言 / 主题 / 列宽 / 显隐 / 类型）照常读取。</summary>
    [Fact]
    public void CorruptedKeyOnlyDropsThatKey()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""
                {
                  "SchemaVersion": 1,
                  "Lang": "en",
                  "Theme": "light",
                  "ColumnWidthsByFormat": { "Logcat": { "row": 90, "time": 130 } },
                  "HiddenColumnsByFormat": "broken",
                  "DltTypes": { "Log": false }
                }
                """, path);

            Assert.Equal("en", service.Lang);
            Assert.Equal("light", service.Theme);
            Assert.Equal(90, service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns).Widths[0]);
            Assert.False(service.HasHiddenColumns("Dlt"));
            Assert.False(service.IsDltTypeEnabled(DltMessageType.Log));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>单套显隐记录损坏只丢该套（数组内非文本条目忽略）。</summary>
    [Fact]
    public void CorruptedFormatVisibilityEntryIsDropped()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""
                {
                  "SchemaVersion": 1,
                  "HiddenColumnsByFormat": {
                    "Dlt": ["level", 3, "", "session"],
                    "Logcat": "broken"
                  }
                }
                """, path);

            Assert.Equal(["level", "session"], service.HiddenColumnsFor("Dlt"));
            Assert.False(service.HasHiddenColumns("Logcat"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>保存后 SchemaVersion 仍为 1（spec 不升版本）。</summary>
    [Fact]
    public void SchemaVersionStaysOne()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""{ "SchemaVersion": 1 }""", path);
            service.SetDltType(DltMessageType.Log, false);

            service = new NextSettingsService(new JsonNextSettingsStore(path));

            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(1, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
