using Next.App;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 结果集导出（tasks 4.2/4.3/4.4/5.1）：门控矩阵（不依赖标记与选择）、对话框/保存取消
/// 不产生导出、旧引擎能力降级请求面、默认文件名规则、与 runner 的调用面契约。
/// 引擎级导出行为见 ResultSetExportInteropTests；本文件除全流程用例外均无需引擎。
/// </summary>
public class MainViewModelResultSetExportTests
{
    static MainViewModel Vm() => new(MarkTestSupport.Loc());

    /// <summary>挂载已装载文档并给打开路径（CanExportResultSet 的文档就绪口径）。</summary>
    static MainViewModel ReadyVm(string openedPath = "sample.log", Func<string, IQueryPageSource>? openQuery = null)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), openQuery: openQuery);
        vm.SetPathsForTest(null, openedPath);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 100);
        return vm;
    }

    static ExportOptionsResult TextOptions() => new(LogcoreExportFormat.Text, Gzip: false, Columns: null);

    // ── 门控矩阵（spec 导出入口与门控） ──

    [Fact]
    public void NoDocument_Disabled()
    {
        var vm = Vm();
        Assert.False(vm.CanExportResultSet);
    }

    [Fact]
    public void DocumentReady_Enabled_RegardlessOfMarksOrSelection()
    {
        var vm = ReadyVm();
        Assert.False(vm.CanExportMarked);
        Assert.False(vm.CanExportSelection);
        Assert.True(vm.CanExportResultSet);
        vm.SetSelectionState(true);
        Assert.True(vm.CanExportResultSet);
    }

    [Fact]
    public void CaptureGreysResultSet()
    {
        var vm = ReadyVm();
        vm.SetCaptureStateForTest(CaptureState.Starting);
        Assert.False(vm.CanExportResultSet);
        vm.SetCaptureStateForTest(CaptureState.Idle);
        Assert.True(vm.CanExportResultSet);
    }

    [Fact]
    public async Task ExportingGreysResultSetFilterAndOpen_TerminalRestores()
    {
        var vm = ReadyVm();
        var gate = new TaskCompletionSource();
        vm.ResultSetRunner = new FakeRunner(holdOn: gate.Task, result: Completed(3, "out.txt"));
        var run = vm.RunResultSetExportAsync(
            new ResultSetExportInvocation(FakeQuery(), "out.txt", Overwrite: true, new LogcoreExportOptions()));
        Assert.True(vm.ExportActive);
        Assert.False(vm.CanExportResultSet);
        Assert.False(vm.CanExportMarked);
        Assert.False(vm.CanExportSelection);
        Assert.False(vm.OpenEnabled);
        Assert.False(vm.FilterEnabled);
        Assert.False(vm.TextFilterEnabled);
        Assert.False(vm.MarkedOnlyEnabled);

        gate.SetResult();
        await run;
        Assert.False(vm.ExportActive);
        Assert.True(vm.CanExportResultSet);
        Assert.True(vm.OpenEnabled);
    }

    // ── 对话框与保存取消（spec：取消不产生文件） ──

    [Fact]
    public async Task OptionsCancel_ProducesNothing()
    {
        var vm = ReadyVm();
        var runner = new FakeRunner(holdOn: null, result: Completed(1, "ignored.txt"));
        vm.ResultSetRunner = runner;
        await vm.ExportResultSetAsync(null!, _ => Task.FromResult<ExportOptionsResult?>(null));
        Assert.False(vm.ExportActive);
        Assert.Null(runner.LastInvocation);
    }

    [Fact]
    public async Task SaveCancel_ProducesNothing()
    {
        var vm = ReadyVm();
        var runner = new FakeRunner(holdOn: null, result: Completed(1, "ignored.txt"));
        vm.ResultSetRunner = runner;
        vm.ExportTargetOverride = _ => null;
        await vm.ExportResultSetAsync(null!, _ => Task.FromResult<ExportOptionsResult?>(TextOptions()));
        Assert.False(vm.ExportActive);
        Assert.Null(runner.LastInvocation);
    }

    [Fact]
    public async Task GateBlocked_DoesNotReachOptions()
    {
        var vm = Vm();  // 无文档：入口置灰
        var reached = false;
        await vm.ExportResultSetAsync(null!, _ =>
        {
            reached = true;
            return Task.FromResult<ExportOptionsResult?>(TextOptions());
        });
        Assert.False(reached);
    }

    // ── 旧引擎降级（spec：缺 exportFormats 能力只提供 Text） ──

    [Fact]
    public async Task OldEngine_RequestHasNoFormatsAndNoColumns()
    {
        var vm = ReadyVm(openQuery: _ => FakeQuery());
        vm.SupportsExportFormatsOverride = false;
        ExportOptionsRequest? captured = null;
        var runner = new FakeRunner(holdOn: null, result: Completed(1, "out.txt"));
        vm.ResultSetRunner = runner;
        vm.ExportTargetOverride = _ => "out.txt";
        await vm.ExportResultSetAsync(null!, request =>
        {
            captured = request;
            return Task.FromResult<ExportOptionsResult?>(
                new ExportOptionsResult(LogcoreExportFormat.Text, Gzip: false, Columns: null));
        });
        Assert.NotNull(captured);
        Assert.False(captured!.SupportsFormats);
        Assert.Empty(captured.Columns);
        Assert.NotNull(runner.LastInvocation);
        Assert.Equal(LogcoreExportFormat.Text, runner.LastInvocation!.Options.Format);
    }

    [Fact]
    public void UnsupportedEngine_FallbackAbilityUnknown_ReadsAsFalse()
    {
        var vm = ReadyVm();
        // 能力未知（如引擎缺失）与不支持同等对待：只提供 Text（design D8）
        vm.SupportsExportFormatsOverride = false;
        Assert.False(vm.SupportsExportFormats);
        vm.SupportsExportFormatsOverride = true;
        Assert.True(vm.SupportsExportFormats);
    }

    // ── 与 runner 的调用面契约 ──

    [Fact]
    public async Task FullFlow_PassesQueryOptionsAndTargetToRunner()
    {
        var vm = ReadyVm(openQuery: _ => FakeQuery());
        var runner = new FakeRunner(holdOn: null, result: Completed(5, "out.csv.gz"));
        vm.ResultSetRunner = runner;
        vm.ExportTargetOverride = _ => "out.csv.gz";
        var options = new ExportOptionsResult(
            LogcoreExportFormat.Csv, Gzip: true, Columns: ["tag", "time"]);
        await vm.ExportResultSetAsync(null!, _ => Task.FromResult<ExportOptionsResult?>(options));

        var invocation = runner.LastInvocation;
        Assert.NotNull(invocation);
        Assert.Equal("out.csv.gz", invocation!.TargetPath);
        Assert.True(invocation.Overwrite);
        Assert.Equal(LogcoreExportFormat.Csv, invocation.Options.Format);
        Assert.Equal(["tag", "time"], invocation.Options.Columns);
        Assert.True(invocation.Options.Gzip);
        Assert.False(vm.ExportActive);
        Assert.Contains("已导出", vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelDuringExport_RestoresGatesAndReportsCancelled()
    {
        var vm = ReadyVm();
        var runner = new FakeRunner(
            holdOn: null, result: new ResultSetExportResult(
                ResultSetExportOutcome.Cancelled, 2, 2, "out.txt", []));
        vm.ResultSetRunner = runner;
        var run = vm.RunResultSetExportAsync(
            new ResultSetExportInvocation(FakeQuery(), "out.txt", Overwrite: true, new LogcoreExportOptions()));
        vm.CancelExport();
        await run;
        Assert.False(vm.ExportActive);
        Assert.Contains("已取消导出", vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailureWithFieldReasonKey_UsesLocalizedText()
    {
        var vm = ReadyVm();
        var runner = new FakeRunner(
            holdOn: null, result: new ResultSetExportResult(
                ResultSetExportOutcome.Failed, 0, 0, "out.txt", [],
                ReasonKey: ResultSetExportReasonKeys.FromField("columns")));
        vm.ResultSetRunner = runner;
        await vm.RunResultSetExportAsync(
            new ResultSetExportInvocation(FakeQuery(), "out.txt", Overwrite: true, new LogcoreExportOptions()));
        Assert.Equal(ResultSetExportReasonKeys.Prefix + "columns", ResultSetExportReasonKeys.FromField("columns"));
        Assert.Contains("导出失败", vm.StatusText, StringComparison.Ordinal);
    }

    // ── 默认文件名规则（design D4：_result/_filtered + 扩展名 + .gz） ──

    [Fact]
    public void SuggestedName_RecordsResultSuffixAndExtensions()
    {
        var text = new ExportOptionsResult(LogcoreExportFormat.Text, Gzip: false, Columns: null);
        Assert.Equal("sample_result.txt", ResultSetExportName.Suggest(@"C:\logs\sample.log", filtered: false, text));

        var csv = new ExportOptionsResult(LogcoreExportFormat.Csv, Gzip: false, Columns: ["tag"]);
        Assert.Equal("sample_filtered.csv", ResultSetExportName.Suggest(@"C:\logs\sample.log", filtered: true, csv));

        var jsonGz = new ExportOptionsResult(LogcoreExportFormat.Json, Gzip: true, Columns: null);
        Assert.Equal("sample_result.json.gz", ResultSetExportName.Suggest(@"C:\logs\sample.log", filtered: false, jsonGz));

        Assert.Equal("logcat_result.txt", ResultSetExportName.Suggest(null, filtered: false, text));
    }

    // ── InvalidArg 字段 → 原因键映射（design D8） ──

    [Theory]
    [InlineData("path", "Export.InvalidArg.path")]
    [InlineData("format", "Export.InvalidArg.format")]
    [InlineData("columns", "Export.InvalidArg.columns")]
    [InlineData("gzip", "Export.InvalidArg.gzip")]
    public void InvalidArgFields_MapToReasonKeys(string field, string expected)
    {
        Assert.Equal(expected, ResultSetExportReasonKeys.FromField(field));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("query")]
    [InlineData("request")]
    public void UnregisteredFields_FallBackToGenericError(string? field)
    {
        Assert.Null(ResultSetExportReasonKeys.FromField(field));
    }

    static ResultSetExportResult Completed(ulong rows, string target) =>
        new(ResultSetExportOutcome.Completed, rows, rows, target, []);

    /// <summary>假查询源：runner 接口测试不触碰原生句柄；RowCount 供进度初值使用。</summary>
    sealed class FakeQuerySource : IQueryPageSource
    {
        public ulong RowCount => 100;

        public long? Resolve(long docRow) => null;

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

    static FakeQuerySource FakeQuery() => new();

    /// <summary>假 runner：可挂起以驱动导出中门控；记录调用面参数。</summary>
    sealed class FakeRunner(Task? holdOn, ResultSetExportResult result) : IResultSetExportRunner
    {
        public ResultSetExportInvocation? LastInvocation { get; private set; }

        public async Task<ResultSetExportResult> RunAsync(
            ResultSetExportInvocation invocation,
            Action<long, long> onProgress,
            CancellationToken ct)
        {
            LastInvocation = invocation;
            if (holdOn is { } gate)
            {
                await gate;
                ct.ThrowIfCancellationRequested();
            }
            return result;
        }
    }
}
