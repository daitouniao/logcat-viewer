using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 列显隐设置（本 change 任务 2.6/D7）：按源格式记录被隐藏列集合，缺失取描述符缺省可见列，
/// 引擎新增列默认可见，读损坏只丢该键；DLT 消息类型四勾选设置（任务 2.7）。
/// </summary>
public class ColumnVisibilitySettingsTests
{
    static string TempSettingsPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-visibility-{Guid.NewGuid():N}.json");
        File.Delete(path);
        return path;
    }

    static NextSettingsService NewService(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new NextSettingsService(new JsonNextSettingsStore(path));
    }

    [Fact]
    public void MissingRecordMeansNoHiddenColumns()
    {
        var path = TempSettingsPath();
        try
        {
            var service = NewService(path);

            Assert.False(service.HasHiddenColumns("Dlt"));
            Assert.Empty(service.HiddenColumnsFor("Dlt"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HiddenColumnsRoundTripPerFormat()
    {
        var path = TempSettingsPath();
        try
        {
            var service = NewService(path);
            service.SetHiddenColumns("Dlt", ["session", "mcnt", "noar", "level"]);

            var reloaded = NewService(path);

            Assert.True(reloaded.HasHiddenColumns("Dlt"));
            Assert.Equal(
                ["session", "mcnt", "noar", "level"],
                reloaded.HiddenColumnsFor("Dlt"));
            Assert.False(reloaded.HasHiddenColumns("Logcat"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HiddenColumnRecordsAreDeduplicated()
    {
        var path = TempSettingsPath();
        try
        {
            var service = NewService(path);

            service.SetHiddenColumns("Dlt", ["level", "level", "session"]);

            Assert.Equal(["level", "session"], service.HiddenColumnsFor("Dlt"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>描述符缺省可见列驱动可见集：缺省不可见的列不进布局（本 change D7）。</summary>
    [Fact]
    public void DefaultVisibleFlagsDriveVisibleColumns()
    {
        var vm = new Next.App.ViewModels.MainViewModel(MarkTestSupport.Loc());
        var descriptor = new LogcoreDescriptor
        {
            Format = "Dlt",
            Columns =
            [
                new LogcoreColumnDef("time", "column.time", 128, true),
                new LogcoreColumnDef("session", "column.session", 70, false),
                new LogcoreColumnDef("message", "column.payload", 0, true),
            ],
        };

        vm.ApplyColumnSetForTest(descriptor);

        Assert.Equal(["time"], vm.DataColumnIdsForTest);
        Assert.True(vm.ColumnVisibilitySupported);
        Assert.True(vm.MessageColumnVisible);
        Assert.Equal("column.payload", vm.ColumnLabelKey("message"));
    }

    /// <summary>logcat 源不提供列选择（spec：表头右键不出菜单）。</summary>
    [Fact]
    public void LogcatSourceHasNoColumnVisibility()
    {
        var vm = new Next.App.ViewModels.MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(new LogcoreDescriptor
        {
            Format = "Logcat",
            Columns =
            [
                new LogcoreColumnDef("time", "column.time", 128, true),
                new LogcoreColumnDef("message", "column.message", 0, true),
            ],
        });

        Assert.False(vm.ColumnVisibilitySupported);
    }

    /// <summary>缺省隐藏的列在无设置记录时也不进布局，且正文列可隐藏。</summary>
    [Fact]
    public void MessageColumnCanBeHiddenByDescriptor()
    {
        var vm = new Next.App.ViewModels.MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(new LogcoreDescriptor
        {
            Format = "Dlt",
            Columns =
            [
                new LogcoreColumnDef("time", "column.time", 128, true),
                new LogcoreColumnDef("message", "column.payload", 0, false),
            ],
        });

        Assert.False(vm.MessageColumnVisible);
    }
}
