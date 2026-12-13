using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// 旧列宽数组映射（本 change 任务 2.2/D8）：按位置存放的旧记录按其格式既有列序映射为列标识，
/// 长度不符视为不可用（回落默认宽），未知格式的旧数组不迁移。
/// </summary>
public class ColumnWidthLegacyArrayMappingTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-legacy-widths-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    static NextSettingsService Read(string json, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return new NextSettingsService(new JsonNextSettingsStore(path));
    }

    /// <summary>DLT 旧十一列数组按旧列序映射：session / mcnt / noar / level 的宽度仍落在同名列上。</summary>
    [Fact]
    public void DltLegacyArrayMapsByIdSequence()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""
                {
                  "SchemaVersion": 1,
                  "ColumnWidthsByFormat": {
                    "Dlt": [80, 130, 70, 66, 60, 60, 84, 96, 72, 72, 34]
                  }
                }
                """, path);

            var layout = service.LayoutFor("Dlt", ColumnLayout.DltColumnPool[..^1]);

            Assert.Equal(80, layout.Widths[layout.IndexOf("row")]);
            Assert.Equal(130, layout.Widths[layout.IndexOf("time")]);
            Assert.Equal(66, layout.Widths[layout.IndexOf("session")]);
            Assert.Equal(34, layout.Widths[layout.IndexOf("level")]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>长度不符的旧数组作废，整列集回落默认宽（spec 迁移场景）。</summary>
    [Fact]
    public void WrongLengthLegacyArrayFallsBackToDefaults()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""
                {
                  "SchemaVersion": 1,
                  "ColumnWidthsByFormat": { "Dlt": [80, 130, 70] }
                }
                """, path);

            var layout = service.LayoutFor("Dlt", ColumnLayout.DltDataColumns);

            Assert.Equal(ColumnLayout.DltDataColumns, layout.ColumnIds.Skip(1));
            Assert.Equal(78, layout.Widths[0]);   // 默认序号列宽
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>未知格式没有旧列序：该套数组记录不迁移，按默认宽呈现。</summary>
    [Fact]
    public void UnknownFormatLegacyArrayIsDropped()
    {
        var path = TempSettingsPath();
        try
        {
            var service = Read("""
                {
                  "SchemaVersion": 1,
                  "ColumnWidthsByFormat": { "Future": [10, 20, 30] }
                }
                """, path);

            var layout = service.LayoutFor("Future", ["time"]);

            Assert.All(layout.Widths, width => Assert.True(width > 0));
            Assert.Equal(new ColumnLayout(["time"]).Widths, layout.Widths);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>迁移口径与设置层暴露的旧列序一致（logcat / DLT 两套）。</summary>
    [Fact]
    public void LegacyOrdersAreExposed()
    {
        Assert.Equal(
            ["row", "time", "pid", "tid", "level", "tag"],
            JsonNextSettingsStore.LegacyWidthOrder("Logcat"));
        Assert.Equal(
            ["row", "time", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level"],
            JsonNextSettingsStore.LegacyWidthOrder("Dlt"));
        Assert.Null(JsonNextSettingsStore.LegacyWidthOrder("Future"));
    }
}
