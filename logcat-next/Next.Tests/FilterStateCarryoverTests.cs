using Avalonia.Threading;
using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 过滤状态在装载、重载、采集与重启间的保持（本 change 任务 4.x/D3）：
/// 装载完成按目标格式恢复快照、格式隔离与列集裁剪、采集 / 兜底 / 清空重开复用同一入口、
/// 显式清除清空快照、快照损坏按未设置过滤处理。
/// </summary>
[Collection("app-storage")]
public class FilterStateCarryoverTests
{
    static string WriteLog(string root, params string[] messages)
    {
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < messages.Length; i++)
        {
            builder.Append(
                $"11-24 10:00:{i:D2}.000  1  1 I Tag : {messages[i]}\n");
        }
        var path = Path.Combine(root, $"carry-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    /// <summary>每例独立持久化根，并装配 AppStorage（设置读写与装载流程共用）。</summary>
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public StorageRoots Roots { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-carry-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            Roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(Roots, NextSettingsService.Create(Roots));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    static async Task PumpUntil(Task task, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs(null);
        Assert.True(task.IsCompletedSuccessfully, "任务未在时限内完成");
        await task;
    }

    static async Task PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            if (condition())
            {
                return;
            }
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs(null);
        Assert.True(condition(), "条件未在时限内满足");
    }

    static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    // ── 假查询源（列集 / 采集路径的恢复入口断言用）──

    sealed class Query : IQueryPageSource
    {
        public ulong RowCount => 3;

        public long? Resolve(long docRow) => 0;

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

    static MainViewModel FakeViewModel() =>
        new(MarkTestSupport.Loc(), _ => new Query());

    static LogcoreDescriptor Descriptor(string format, params string[] ids) => new()
    {
        Format = format,
        Columns = ids.Select(id => new LogcoreColumnDef(id, $"column.{id}", 100)).ToArray(),
    };

    static readonly LogcoreDescriptor LogcatDescriptor = Descriptor(
        "Logcat", "time", "level", "pid", "tid", "tag", "message");

    static readonly LogcoreDescriptor DltDescriptor = Descriptor(
        "Dlt", "time", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level");

    static void AttachFakeDocument(MainViewModel vm, LogcoreDescriptor descriptor)
    {
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100,
            new MarkTestSupport.FakeMarkStore());
        vm.ApplyColumnSetForTest(descriptor);
    }

    // ── 4.1 装载完成恢复 ──

    [Fact]
    public async Task FilterState_RestoredAfterLoadingAnotherFile()
    {
        using var scope = new TempScope();
        var vm = new MainViewModel(MarkTestSupport.Loc());
        var first = WriteLog(scope.Root, "timeout here", "other line");
        var second = WriteLog(scope.Root, "timeout again", "nothing");

        await PumpUntil(vm.LoadFileAsync(first), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        vm.FilterText = "timeout";
        await PumpUntil(vm.ApplyFilterAsync(0), LoadTimeout);
        Assert.True(vm.IsFilterActive);
        Assert.Equal("timeout", AppStorage.Current!.FilterStateFor("Logcat")!.Message);   // 生效即写入快照

        await PumpUntil(vm.LoadFileAsync(second), LoadTimeout);
        await PumpUntil(() => vm.IsFilterActive && vm.FilterText == "timeout", LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);

        Assert.True(vm.IsFilterActive);
        Assert.Equal(1UL, vm.Filter.HitCount);
        Assert.Equal(1UL, vm.ViewRowCount);
    }

    // ── 4.2 格式隔离与裁剪 ──

    [Fact]
    public async Task FilterState_PerFormatSnapshotsAreIsolated()
    {
        using var scope = new TempScope();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings { Message = "start" });
        AppStorage.Current.SetFilterState("Dlt", new FilterSnapshotSettings { Ecu = "ECU1" });
        var vm = FakeViewModel();

        // DLT 文档只恢复 DLT 快照：不呈现 logcat 的正文条件
        AttachFakeDocument(vm, DltDescriptor);
        await vm.RestoreFilterForFormatForTest("Dlt");

        Assert.True(vm.IsFilterActive);
        Assert.Equal("ECU1", vm.EcuText);
        Assert.Equal("", vm.FilterText);

        // 切回 logcat 文档：恢复其正文条件，不呈现 DLT 的 ECU 条件
        AttachFakeDocument(vm, LogcatDescriptor);
        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.IsFilterActive);
        Assert.Equal("start", vm.FilterText);
        Assert.Equal("", vm.EcuText);
    }

    [Fact]
    public async Task FilterState_DimensionPrunedByColumnSet()
    {
        using var scope = new TempScope();
        AppStorage.Current!.SetHiddenColumns("Dlt", ["tag", "pid", "level"]);
        // DLT 快照含该列集不可用的维度：恢复后输入保留但不参与判定（spec 目标列集裁剪不可用维度）
        AppStorage.Current.SetFilterState("Dlt", new FilterSnapshotSettings
        {
            Message = "start",
            Tag = "Activity",
            Pid = "100",
            LevelMask = FilterConditions.MaskForCode(5),
        });
        var vm = FakeViewModel();
        AttachFakeDocument(vm, DltDescriptor);

        await vm.RestoreFilterForFormatForTest("Dlt");

        Assert.True(vm.IsFilterActive);
        Assert.Equal("start", vm.FilterText);
        var payload = vm.Filter.ScopePayload!;
        Assert.DoesNotContain("tags", payload);
        Assert.DoesNotContain("pids", payload);
        Assert.DoesNotContain("levels", payload);
        Assert.Contains("msg", payload);
    }

    // ── 4.3 采集路径与兜底 ──

    [Fact]
    public async Task FilterState_RestoredOnCaptureStart()
    {
        using var scope = new TempScope();
        var vm = FakeViewModel();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings
        {
            Message = "start",
            LevelMask = FilterConditions.MaskForCode(3),
        });
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100,
            new MarkTestSupport.FakeMarkStore());
        vm.ApplyColumnSetForTest(LogcatDescriptor);
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.IsFilterActive);
        Assert.True(vm.Filter.LiveMode);
        Assert.Equal("start", vm.FilterText);
        Assert.Equal(FilterConditions.MaskForCode(3), vm.LevelMask);
    }

    [Fact]
    public async Task FilterState_RestoredAfterFallbackCopy()
    {
        using var scope = new TempScope();
        var vm = FakeViewModel();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings { Message = "start" });
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100,
            new MarkTestSupport.FakeMarkStore());
        vm.ApplyColumnSetForTest(LogcatDescriptor);
        vm.SetCaptureStateForTest(CaptureState.Failed);   // 兜底副本作为文件视图

        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.IsFilterActive);
        Assert.False(vm.Filter.LiveMode);
        Assert.Equal("start", vm.FilterText);
    }

    [Fact]
    public async Task FilterRestoredAfterF5Reload()
    {
        using var scope = new TempScope();
        var vm = new MainViewModel(MarkTestSupport.Loc());
        var path = WriteLog(scope.Root, "timeout here", "other line");
        await PumpUntil(vm.LoadFileAsync(path), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        vm.FilterText = "timeout";
        await PumpUntil(vm.ApplyFilterAsync(0), LoadTimeout);

        await PumpUntil(vm.ReloadCurrentFileAsync(), LoadTimeout);
        await PumpUntil(() => vm.IsFilterActive && vm.FilterText == "timeout", LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);

        Assert.True(vm.IsFilterActive);
        Assert.Equal(1UL, vm.Filter.HitCount);
    }

    [Fact]
    public async Task FilterState_RestoredAfterClearAndRecapture()
    {
        using var scope = new TempScope();
        var vm = FakeViewModel();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings { Message = "start" });
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100,
            new MarkTestSupport.FakeMarkStore());
        vm.ApplyColumnSetForTest(LogcatDescriptor);
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        // 清空日志重开：视图就绪后复用同一恢复入口
        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.IsFilterActive);
        Assert.Equal("start", vm.FilterText);
    }

    // ── 4.5 重启、清除与损坏降级 ──

    [Fact]
    public async Task FilterState_RestoredAcrossRestart()
    {
        using var scope = new TempScope();
        var first = new MainViewModel(MarkTestSupport.Loc());
        var pathA = WriteLog(scope.Root, "timeout here", "other line");
        await PumpUntil(first.LoadFileAsync(pathA), LoadTimeout);
        await PumpUntil(first.FilterRestoreTaskForTest, LoadTimeout);
        first.FilterText = "timeout";
        await PumpUntil(first.ApplyFilterAsync(0), LoadTimeout);
        Assert.True(first.IsFilterActive);

        // 模拟重启：同一持久化根重新装配设置服务
        AppStorage.Initialize(scope.Roots, NextSettingsService.Create(scope.Roots));
        var restarted = new MainViewModel(MarkTestSupport.Loc());
        var pathB = WriteLog(scope.Root, "timeout again", "nothing");
        await PumpUntil(restarted.LoadFileAsync(pathB), LoadTimeout);
        await PumpUntil(() => restarted.IsFilterActive && restarted.FilterText == "timeout", LoadTimeout);
        await PumpUntil(restarted.FilterRestoreTaskForTest, LoadTimeout);

        Assert.True(restarted.IsFilterActive);
        Assert.Equal(1UL, restarted.Filter.HitCount);
    }

    [Fact]
    public async Task FilterState_ExplicitClearDropsSnapshot()
    {
        using var scope = new TempScope();
        var vm = new MainViewModel(MarkTestSupport.Loc());
        var first = WriteLog(scope.Root, "timeout here", "other line");
        await PumpUntil(vm.LoadFileAsync(first), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        vm.FilterText = "timeout";
        await PumpUntil(vm.ApplyFilterAsync(0), LoadTimeout);
        Assert.True(vm.IsFilterActive);

        vm.FilterText = "";
        vm.ClearFilter(null);
        Assert.False(vm.IsFilterActive);
        Assert.Null(AppStorage.Current!.FilterStateFor("Logcat"));

        var second = WriteLog(scope.Root, "timeout again", "nothing");
        await PumpUntil(vm.LoadFileAsync(second), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        await PumpUntil(() => !vm.IsLoading, LoadTimeout);

        Assert.False(vm.IsFilterActive);
        Assert.Equal("", vm.FilterText);
    }

    [Fact]
    public async Task FilterState_CorruptSnapshotFallsBackToUnfiltered()
    {
        using var scope = new TempScope();
        File.WriteAllText(scope.Roots.SettingsPath!, """
            {
              "SchemaVersion": 1,
              "Lang": "zh-CN",
              "FilterByFormat": { "Logcat": [1, 2, 3] }
            }
            """);
        AppStorage.Initialize(scope.Roots, NextSettingsService.Create(scope.Roots));
        var vm = new MainViewModel(MarkTestSupport.Loc());
        var path = WriteLog(scope.Root, "timeout here", "other line");

        await PumpUntil(vm.LoadFileAsync(path), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        await PumpUntil(() => !vm.IsLoading, LoadTimeout);

        Assert.True(vm.HasRows);
        Assert.False(vm.IsFilterActive);
        Assert.Equal("", vm.FilterText);
        Assert.False(vm.Filter.HasError);
    }
}
