using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// 列宽按源格式分套持久化（本 change 任务 2.2）：旧版全局记录只读迁移、按格式读写互不覆盖、
/// 损坏套丢弃不影响其他格式、保存不再回写旧键（spec app-storage 容错读取）。
/// </summary>
public class ColumnWidthFormatKeysTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-settings-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    static void WriteSettingsFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void LegacyGlobalWidthsMigrateToLogcat()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "Lang": "zh-CN",
                  "ColumnWidths": [72, 128, 68, 68, 30, 200]
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            var layout = service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns);

            Assert.Equal(72, layout.Widths[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PerFormatRecordsAreIndependent()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "ColumnWidthsByFormat": {
                    "Logcat": [90, 130, 70, 70, 40, 210],
                    "Dlt": [80, 120, 190, 260]
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            var logcat = service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns);
            var dlt = service.LayoutFor("Dlt", ["time", "level", "tag"]);

            Assert.Equal(90, logcat.Widths[0]);
            Assert.Equal(80, dlt.Widths[0]);
            Assert.Equal(120, dlt.Widths[dlt.IndexOf("time")]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>一种格式记录损坏只丢弃该套，其余格式照常恢复（spec：互不影响）。</summary>
    [Fact]
    public void CorruptedFormatRecordDoesNotAffectOthers()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "ColumnWidthsByFormat": {
                    "Logcat": [90, 130, 70, 70, 40, 210],
                    "Dlt": "broken"
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            var logcat = service.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns);
            var dlt = service.LayoutFor("Dlt", ["time", "level", "tag"]);

            Assert.Equal(90, logcat.Widths[0]);
            Assert.Equal(78, dlt.Widths[0]);   // DLT 套损坏 → 默认宽度
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>保存写入按格式分套记录，旧版全局键不再回写（spec app-storage 迁移场景）。</summary>
    [Fact]
    public void SaveWritesByFormatAndDropsLegacyKey()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "ColumnWidths": [72, 128, 68, 68, 30, 200]
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetColumnWidths("Dlt", [80, 120, 190, 260]);

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));

            // 保存后旧键不再出现（"ColumnWidthsByFormat" 不匹配带冒号的旧键写法）
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("\"ColumnWidths\":", text);
            Assert.Contains("\"ColumnWidthsByFormat\"", text);
            var dlt = reloaded.LayoutFor("Dlt", ["time", "level", "tag"]);
            Assert.Equal(80, dlt.Widths[0]);
            // 迁移出的 Logcat 套仍在
            var logcat = reloaded.LayoutFor("Logcat", ColumnLayout.LogcatDataColumns);
            Assert.Equal(72, logcat.Widths[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>列集变化的格式（数量不符记录）回退默认，不影响语言主题等其他设置。</summary>
    [Fact]
    public void MismatchedCountFallsBackToDefaults()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "Lang": "zh-CN",
                  "Theme": "dark",
                  "ColumnWidthsByFormat": {
                    "Dlt": [80, 120, 190, 260, 999]
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            var dlt = service.LayoutFor("Dlt", ["time", "level", "tag"]);

            Assert.Equal(78, dlt.Widths[0]);
            Assert.Equal("zh-CN", service.Lang);
            Assert.Equal("dark", service.Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnknownFormatUsesProvidedColumns()
    {
        var service = new NextSettingsService(new InMemorySettingsStore());

        var layout = service.LayoutFor("Future", ["time", "custom"]);

        Assert.Equal(4, layout.ColumnCount);   // row + time + custom
        Assert.Equal(-1, layout.IndexOf("pid"));
    }
}
