using Xunit;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// 过滤快照键面与字段级容错（本 change 任务 2.1/D1）：整节非对象作废、单格式条目损坏只丢该条、
/// 单字段类型不符只丢该字段、未知维度忽略、全空条目按未设置过滤、保存只写已识别键。
/// </summary>
public class FilterSnapshotSettingsTests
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
    public void MissingFilterKeyYieldsNoSnapshot()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """{ "SchemaVersion": 1, "Lang": "zh-CN", "Theme": "dark" }""");
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Null(service.FilterStateFor("Logcat"));
            Assert.Null(service.FilterStateFor("Dlt"));
            Assert.Equal("zh-CN", service.Lang);
            Assert.Equal("dark", service.Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NonObjectSectionYieldsNoSnapshotAndKeepsOtherSettings()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path,
                """{ "SchemaVersion": 1, "Lang": "en", "Theme": "light", "FilterByFormat": "broken" }""");
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Null(service.FilterStateFor("Logcat"));
            Assert.Equal("en", service.Lang);
            Assert.Equal("light", service.Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CorruptFormatEntryDropsOnlyThatEntry()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "FilterByFormat": {
                    "Logcat": { "Message": "timeout" },
                    "Dlt": "broken"
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal("timeout", service.FilterStateFor("Logcat")!.Message);
            Assert.Null(service.FilterStateFor("Dlt"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnknownDimensionsAreIgnored()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "FilterByFormat": {
                    "Logcat": { "Message": "timeout", "FutureDimension": "x" }
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal("timeout", service.FilterStateFor("Logcat")!.Message);

            service.SetLanguage("en");
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("FutureDimension", text);
            Assert.Contains("\"FilterByFormat\"", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InvalidFieldOnlyDropsThatField()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "FilterByFormat": {
                    "Logcat": {
                      "Message": 42,
                      "Pid": "100 200",
                      "LevelMask": "high",
                      "CrashKinds": "java",
                      "MarkedOnly": "yes"
                    }
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            var snapshot = service.FilterStateFor("Logcat")!;

            Assert.Null(snapshot.Message);
            Assert.Equal("100 200", snapshot.Pid);
            Assert.Equal(0, snapshot.LevelMask);
            Assert.Null(snapshot.CrashKinds);
            Assert.False(snapshot.MarkedOnly);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CrashKindsOutOfRangeAreDropped()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path,
                """{ "SchemaVersion": 1, "FilterByFormat": { "Logcat": { "CrashKinds": [2, 9, 0] } } }""");
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Equal<int[]>([0, 2], service.FilterStateFor("Logcat")!.CrashKinds!.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>全空条目等价于未设置过滤：读取后不再保留该格式键（spec 快照缺失按未设置处理）。</summary>
    [Fact]
    public void AllDefaultEntryIsTreatedAsUnset()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "FilterByFormat": {
                    "Logcat": {
                      "Message": "",
                      "LevelMask": 0,
                      "CrashKinds": [],
                      "MessageOptions": { "AllValues": false, "CaseSensitive": false, "Exclude": false },
                      "MarkedOnly": false
                    }
                  }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.Null(service.FilterStateFor("Logcat"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SnapshotFieldsRoundTrip()
    {
        var path = TempSettingsPath();
        try
        {
            var store = new JsonNextSettingsStore(path);
            store.Save(new NextSettings
            {
                Lang = "en",
                FilterByFormat = new Dictionary<string, FilterSnapshotSettings>(StringComparer.Ordinal)
                {
                    ["Logcat"] = new FilterSnapshotSettings
                    {
                        Message = " timeout ",
                        Pid = "100 200",
                        Tid = "300",
                        Tag = "Activity",
                        Minute = "30",
                        TimeFrom = "12-06 10:00:00",
                        TimeTo = "12-06 10:05:00",
                        LevelMask = 0b101,
                        CrashKinds = [0, 2],
                        MessageOptions = new FilterTextOptionsSettings { CaseSensitive = true, Exclude = true },
                        TagOptions = new FilterTextOptionsSettings { AllValues = true },
                        PidExclude = true,
                        TidExclude = true,
                        MarkedOnly = true,
                    },
                    ["Dlt"] = new FilterSnapshotSettings { Ecu = "ECU1" },
                },
            });

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
            var logcat = reloaded.FilterStateFor("Logcat")!;
            Assert.Equal(" timeout ", logcat.Message);
            Assert.Equal("100 200", logcat.Pid);
            Assert.Equal("300", logcat.Tid);
            Assert.Equal("Activity", logcat.Tag);
            Assert.Equal("30", logcat.Minute);
            Assert.Equal("12-06 10:00:00", logcat.TimeFrom);
            Assert.Equal("12-06 10:05:00", logcat.TimeTo);
            Assert.Equal(0b101, logcat.LevelMask);
            Assert.Equal<int[]>([0, 2], logcat.CrashKinds!.ToArray());
            Assert.True(logcat.MessageOptions!.CaseSensitive);
            Assert.True(logcat.MessageOptions.Exclude);
            Assert.False(logcat.MessageOptions.AllValues);
            Assert.True(logcat.TagOptions!.AllValues);
            Assert.True(logcat.PidExclude);
            Assert.True(logcat.TidExclude);
            Assert.True(logcat.MarkedOnly);
            Assert.Equal("ECU1", reloaded.FilterStateFor("Dlt")!.Ecu);
            Assert.Equal(1, JsonNextSettingsStore.CurrentSchemaVersion);
            Assert.Contains("\"SchemaVersion\": 1", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>保存只写已识别键：未知的节内维度与未知的顶层键都不回写。</summary>
    [Fact]
    public void SaveWritesOnlyKnownKeys()
    {
        var path = TempSettingsPath();
        try
        {
            WriteSettingsFile(path, """
                {
                  "SchemaVersion": 1,
                  "Lang": "en",
                  "FutureKey": 42,
                  "FilterByFormat": {
                    "Logcat": { "Message": "start", "FutureDimension": "x" }
                  }
                }
                """);
            var store = new JsonNextSettingsStore(path);
            store.Save(store.Load()!);

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("FutureKey", text);
            Assert.DoesNotContain("FutureDimension", text);
            Assert.Contains("\"Message\":", text);
            Assert.Contains("\"Lang\"", text);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
