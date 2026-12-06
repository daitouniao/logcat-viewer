using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 列集随源格式落定（本 change 任务 2.1）：描述符列集驱动 vm 状态、缺列集回退 logcat、
/// 格式切换不残留；采集源恒 logcat（spec 列集随源格式）。
/// </summary>
public class ColumnSetAdoptionTests
{
    static LogcoreDescriptor Descriptor(string format, params string[] ids) => new()
    {
        Format = format,
        Columns = ids
            .Select(id => new LogcoreColumnDef(id, $"column.{id}", 100))
            .ToArray(),
    };

    [Fact]
    public void DltDescriptorAdoptsFourDataColumns()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        var applied = new List<(string Format, IReadOnlyList<string> Columns)>();
        vm.ColumnSetApplied += (format, columns) => applied.Add((format, columns));

        vm.ApplyColumnSetForTest(Descriptor("Dlt", "time", "level", "tag", "message"));

        Assert.Equal("Dlt", vm.SourceFormatForTest);
        Assert.Equal(["time", "level", "tag"], vm.DataColumnIdsForTest);
        Assert.Single(applied);
        Assert.Equal("Dlt", applied[0].Format);
    }

    /// <summary>DLT 描述符按引擎声明序落定十一列，不套用 logcat 界面序（spec 列集与列序随源格式）。</summary>
    [Fact]
    public void DltDescriptorPreservesDeclaredColumnOrder()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(Descriptor(
            "Dlt", "time", "ecu", "session", "mcnt", "noar", "type", "subtype",
            "apid", "ctid", "level", "message"));

        Assert.Equal(
            ["time", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level"],
            vm.DataColumnIdsForTest);
    }

    /// <summary>logcat 描述符落定 5 个数据列；呈现序按宿主既有界面（Time PID TID Lv Tag），非引擎契约序。</summary>
    [Fact]
    public void LogcatDescriptorKeepsFiveDataColumns()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(Descriptor(
            "Logcat", "time", "level", "pid", "tid", "tag", "message"));

        Assert.Equal("Logcat", vm.SourceFormatForTest);
        Assert.Equal(["time", "pid", "tid", "level", "tag"], vm.DataColumnIdsForTest);
    }

    /// <summary>描述符缺列集（解析降级为空）时回退 logcat 默认列集，不出现空列布局。</summary>
    [Fact]
    public void MissingColumnsFallBackToLogcat()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(Descriptor("Dlt", "time", "level", "tag", "message"));

        vm.ApplyColumnSetForTest(new LogcoreDescriptor { Format = "Dlt" });

        Assert.Equal("Logcat", vm.SourceFormatForTest);
        Assert.Equal(ColumnLayout.LogcatDataColumns, vm.DataColumnIdsForTest);
    }

    /// <summary>DLT 之后再回到采集视图：采集源恒 logcat，列集不残留 DLT 形态。</summary>
    [Fact]
    public void CaptureResetRestoresLogcatColumns()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(Descriptor("Dlt", "time", "level", "tag", "message"));

        vm.ResetForCaptureForTest();

        Assert.Equal("Logcat", vm.SourceFormatForTest);
        Assert.Equal(ColumnLayout.LogcatDataColumns, vm.DataColumnIdsForTest);
    }

    /// <summary>未知数据列 id 保留透传：布局层按兜底参数处理，宿主不丢列。</summary>
    [Fact]
    public void UnknownColumnIdsPassThrough()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.ApplyColumnSetForTest(Descriptor("Dlt", "time", "custom", "message"));

        Assert.Equal(["time", "custom"], vm.DataColumnIdsForTest);
    }
}
