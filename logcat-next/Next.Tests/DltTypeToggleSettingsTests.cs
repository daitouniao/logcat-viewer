using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// DLT 消息类型四勾选持久化（本 change 任务 2.7/D9）：缺省全开、单项切换落盘、
/// 腐蚀值按勾选处理、logcat 源不读取。
/// </summary>
public class DltTypeToggleSettingsTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-dlt-types-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    [Fact]
    public void MissingKeyMeansAllTypesOn()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            foreach (var type in DltMessageTypes.All)
            {
                Assert.True(service.IsDltTypeEnabled(type), type.ToString());
            }
            Assert.Empty(DltMessageTypes.UncheckedNames(service.DltTypes));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TogglePersistsPerType()
    {
        var path = TempSettingsPath();
        try
        {
            var service = new NextSettingsService(new JsonNextSettingsStore(path));
            service.SetDltType(DltMessageType.AppTrace, false);
            service.SetDltType(DltMessageType.Control, false);

            var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.True(reloaded.IsDltTypeEnabled(DltMessageType.Log));
            Assert.False(reloaded.IsDltTypeEnabled(DltMessageType.AppTrace));
            Assert.True(reloaded.IsDltTypeEnabled(DltMessageType.NwTrace));
            Assert.False(reloaded.IsDltTypeEnabled(DltMessageType.Control));
            Assert.Equal(
                ["app-trace", "control"],
                DltMessageTypes.UncheckedNames(reloaded.DltTypes));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>单个字段非布尔按勾选处理，整节非对象按四类全勾选处理（spec 容错读取）。</summary>
    [Fact]
    public void CorruptedValueFallsBackToChecked()
    {
        var path = TempSettingsPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """
                {
                  "SchemaVersion": 1,
                  "DltTypes": { "Log": "no", "AppTrace": false }
                }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

            Assert.True(service.IsDltTypeEnabled(DltMessageType.Log));
            Assert.False(service.IsDltTypeEnabled(DltMessageType.AppTrace));
            Assert.True(service.IsDltTypeEnabled(DltMessageType.NwTrace));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NonObjectSectionMeansAllTypesOn()
    {
        var path = TempSettingsPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """
                { "SchemaVersion": 1, "DltTypes": "off" }
                """);
            var service = new NextSettingsService(new JsonNextSettingsStore(path));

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
}
