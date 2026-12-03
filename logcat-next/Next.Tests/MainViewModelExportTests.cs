using System.Text;
using Next.App;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 导出门控矩阵与状态机（spec 导出入口与门控）。采集态经 SetCaptureStateForTest 驱动，
/// 装载态经 ApplyProgress 模拟，导出态经 RunExportAsync 阻塞源驱动。
/// </summary>
public class MainViewModelExportGateTests
{
    static MainViewModel Vm() => new(MarkTestSupport.Loc());

    static void AttachMarked(MainViewModel vm, MarkTestSupport.FakeMarkStore? store = null)
    {
        store ??= new MarkTestSupport.FakeMarkStore();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 100, store);
    }

    [Fact]
    public void NoMarksOrSelection_GreyedOut()
    {
        var vm = Vm();
        AttachMarked(vm);
        Assert.False(vm.CanExportMarked);
        Assert.False(vm.CanExportSelection);
        Assert.True(vm.OpenEnabled);
    }

    [Fact]
    public void MarksEnableExport_SelectionStateDrivesSelectionGate()
    {
        var vm = Vm();
        AttachMarked(vm);
        vm.ToggleMark(3);
        Assert.True(vm.CanExportMarked);
        Assert.False(vm.CanExportSelection);
        vm.SetSelectionState(true);
        Assert.True(vm.CanExportSelection);
        vm.SetSelectionState(false);
        Assert.False(vm.CanExportSelection);
    }

    [Fact]
    public void LoadingGreysBothExports_StatusClearRestores()
    {
        var vm = Vm();
        AttachMarked(vm);
        vm.ToggleMark(3);
        Assert.True(vm.CanExportMarked);

        var generation = vm.BeginLoad("big.log");
        vm.ApplyProgress(generation, "big.log", new LogcoreProgress("Indexing", 50, 100));
        Assert.True(vm.IsLoading);
        Assert.False(vm.CanExportMarked);
        Assert.False(vm.CanExportSelection);

        vm.ToggleMark(4); // 状态文案（SetStatus）清掉装载进度 → 门控恢复
        Assert.False(vm.IsLoading);
        Assert.True(vm.CanExportMarked);
    }

    [Fact]
    public void CaptureGreysBothExports_IdleRestores()
    {
        var vm = Vm();
        AttachMarked(vm);
        vm.ToggleMark(3);
        vm.SetSelectionState(true);

        vm.SetCaptureStateForTest(CaptureState.Starting);
        Assert.True(vm.CaptureActive);
        Assert.False(vm.CanExportMarked);
        Assert.False(vm.CanExportSelection);

        vm.SetCaptureStateForTest(CaptureState.Idle);
        Assert.True(vm.CanExportMarked);
        Assert.True(vm.CanExportSelection);
    }

    [Fact]
    public async Task ExportingGreysExportsOpenAndFilter_TerminalRestores()
    {
        var vm = Vm();
        AttachMarked(vm);
        vm.ToggleMark(3);
        vm.SetSelectionState(true);
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "gate.log");
        try
        {
            var gate = new TaskCompletionSource();
            var source = new GateSource(gate.Task);
            var run = vm.RunExportAsync(
                new RowSetExporter(new FileExportGateway()),
                [new ExportRowRange(0, 2)],
                source, target, 2, null);

            Assert.True(vm.ExportActive);
            Assert.False(vm.CanExportMarked);
            Assert.False(vm.CanExportSelection);
            Assert.False(vm.OpenEnabled);
            Assert.False(vm.FilterEnabled);
            Assert.False(vm.TextFilterEnabled);
            Assert.False(vm.MarkedOnlyEnabled);

            gate.TrySetResult();
            await run;

            Assert.False(vm.ExportActive);
            Assert.True(vm.CanExportMarked);
            Assert.True(vm.OpenEnabled);
            Assert.True(vm.FilterEnabled);
            Assert.True(vm.TextFilterEnabled);
            Assert.True(vm.MarkedOnlyEnabled);
            Assert.StartsWith("已导出", vm.StatusText);
            Assert.Null(vm.ExportProgressSnapshot);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CancelDuringRun_ReportsCancelledAndCleansUp()
    {
        var vm = Vm();
        AttachMarked(vm);
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "cancel.log");
        try
        {
            // 三段区间 → 三个检查点；第二段延迟给取消留出窗口
            var run = vm.RunExportAsync(
                new RowSetExporter(new FileExportGateway()),
                [new ExportRowRange(0, 2), new ExportRowRange(2, 2), new ExportRowRange(4, 2)],
                new SlowRowsSource(delayPerChunk: 40), target, 6, null);

            // 等待导出真正起跑后取消
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (vm.ExportProgressSnapshot is null || vm.ExportProgressSnapshot.Value.Written < 2)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException("导出未起跑");
                }
                await Task.Delay(5);
            }
            vm.CancelExport();
            await run;

            Assert.False(vm.ExportActive);
            Assert.StartsWith("已取消导出", vm.StatusText);
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(target + ".exporting"));
            Assert.True(vm.OpenEnabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    sealed class GateSource(Task gate) : IExportRowSource
    {
        public async Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            await gate;
            var rows = new LogcorePageRow[count];
            for (var i = 0; i < count; i++)
            {
                rows[i] = new LogcorePageRow { Raw = [(byte)'x'] };
            }
            return rows;
        }
    }

    sealed class SlowRowsSource(int delayPerChunk) : IExportRowSource
    {
        public async Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            await Task.Delay(delayPerChunk);
            var rows = new LogcorePageRow[count];
            for (var i = 0; i < count; i++)
            {
                rows[i] = new LogcorePageRow { Raw = Encoding.UTF8.GetBytes($"r{start + i}") };
            }
            return rows;
        }
    }
}

/// <summary>导出执行路径：markedOnly 查询、区间快照落盘、终态文案与句柄释放。</summary>
public class MainViewModelExportFlowTests
{
    [Fact]
    public async Task ExportMarked_OpensMarkedOnlyQuery_WritesRows_ReleasesQuery()
    {
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "marked.log");
        try
        {
            var query = new FakeMarkedQuery([3, 8, 15]);
            var vm = new MainViewModel(MarkTestSupport.Loc(), _ => query);
            var store = new MarkTestSupport.FakeMarkStore();
            vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 100, store);
            vm.ToggleMark(3);
            vm.ToggleMark(8);
            vm.ToggleMark(15);
            vm.ExportTargetOverride = _ => target;

            await vm.ExportMarkedAsync(null!);

            Assert.Equal("doc-3\ndoc-8\ndoc-15\n", File.ReadAllText(target));
            Assert.StartsWith("已导出", vm.StatusText);
            Assert.Contains(target, vm.StatusText);
            Assert.True(query.Disposed);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ExportMarked_QueryFailureReportsWithoutStateChange()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), _ => throw new LogcoreException(LogcoreErrorCodes.Failed, new Dictionary<string, System.Text.Json.JsonElement>()));
        var store = new MarkTestSupport.FakeMarkStore();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 100, store);
        vm.ToggleMark(3);

        await vm.ExportMarkedAsync(null!);

        Assert.StartsWith("导出失败：开启标记查询失败", vm.StatusText);
        Assert.False(vm.ExportActive);
    }

    [Fact]
    public async Task ExportSelection_WritesSnapshotRanges_Wysiwyg()
    {
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "selected.log");
        try
        {
            var vm = new MainViewModel(MarkTestSupport.Loc());
            vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 100);
            vm.SetSelectionState(true);
            vm.ExportTargetOverride = _ => target;
            var view = new RowsView("v0", "v1", "v2", "v3", "v4", "v5", "v6");
            // 触发时刻的区间快照（与 Ctrl+C 同源）
            var snapshot = new List<ExportRowRange> { new(0, 2), new(5, 2) };

            await vm.ExportSelectionAsync(null!, snapshot, view);

            Assert.Equal("v0\nv1\nv5\nv6\n", File.ReadAllText(target));
            Assert.StartsWith("已导出", vm.StatusText);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ExportSelection_CancelledDialogKeepsSilence()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 100);
        vm.SetSelectionState(true);
        vm.ExportTargetOverride = _ => null; // 用户取消保存对话框

        await vm.ExportSelectionAsync(null!, [new ExportRowRange(0, 1)], new RowsView("v0"));

        Assert.Equal("已加载 100 行", vm.StatusText); // 无导出提示，状态栏保持装载文案
        Assert.False(vm.ExportActive);
    }

    [Fact]
    public void SuggestedExportName_UsesSourceBaseAndRangeSuffix()
    {
        Assert.Equal("app_marked", MainViewModel.SuggestedExportName(@"C:\logs\app.log", marked: true));
        Assert.Equal("app_selected", MainViewModel.SuggestedExportName(@"C:\logs\app.log", marked: false));
        Assert.Equal("logcat_marked", MainViewModel.SuggestedExportName(null, marked: true));
    }

    [Fact]
    public async Task ExportMarked_OpenQueryFailsLeavesNoSideEffect()
    {
        // 无文档时 CanExportMarked 为 false：入口本应置灰，静默返回
        var vm = new MainViewModel(MarkTestSupport.Loc());
        await vm.ExportMarkedAsync(null!);
        Assert.False(vm.ExportActive);
    }

    sealed class FakeMarkedQuery(long[] markedDocRows) : IQueryPageSource, IDisposable
    {
        public bool Disposed { get; private set; }

        public ulong RowCount => (ulong)markedDocRows.Length;

        public long? Resolve(long docRow) =>
            markedDocRows.FirstOrDefault(d => d >= docRow) is { } found ? found : null;

        public LogcorePage GetPage(long start, int count)
        {
            var rows = markedDocRows
                .Where(d => d >= start)
                .Take(count)
                .Select(d => new LogcorePageRow { Ord = (uint)d, Raw = Encoding.UTF8.GetBytes($"doc-{d}") })
                .ToArray();
            return new LogcorePage(rows, rows.Length > 0 ? rows[0].Ord : 0);
        }

        public LogcorePage GetPageBackward(long end, int count) => throw new NotSupportedException();

        public void Dispose() => Disposed = true;
    }

    sealed class RowsView(params string[] lines) : IViewRowSource
    {
        public event Action? Changed { add { } remove { } }
        public ulong TotalRows => (ulong)lines.Length;
        public bool HasFailedPages => false;
        public LogcorePageRow? TryGetRow(long index) =>
            index >= 0 && index < lines.Length ? new LogcorePageRow { Raw = Encoding.UTF8.GetBytes(lines[index]) } : null;
        public LogcorePageRow? TryGetCachedRow(long index) => TryGetRow(index);
        public void Prefetch(long start, int count) { }
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            if (start < 0 || count <= 0 || start + count > lines.Length)
            {
                return Task.FromResult<LogcorePageRow[]?>(null);
            }
            var rows = new LogcorePageRow[count];
            for (var i = 0; i < count; i++)
            {
                rows[i] = new LogcorePageRow { Raw = Encoding.UTF8.GetBytes(lines[start + i]) };
            }
            return Task.FromResult<LogcorePageRow[]?>(rows);
        }
    }
}
