using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 采集期时间区间（本 change 任务 5.x/D4）：入口随文档可用性放行、条件照常下推到采集查询、
/// 采集开始后按快照保留；增量批次由引擎按同一区间判定（引擎侧用例见 core live_filter_time_range_*）。
/// </summary>
[Collection("app-storage")]
public class CaptureTimeRangeTests
{
    sealed class Query : IQueryPageSource
    {
        public ulong RowCount => 2;

        public long? Resolve(long docRow) => 0;

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

    sealed class Opener
    {
        public List<string> Payloads { get; } = [];

        public IQueryPageSource Open(string payload)
        {
            lock (Payloads)
            {
                Payloads.Add(payload);
            }
            return new Query();
        }
    }

    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-timerange-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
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

    static MainViewModel MakeCapturingViewModel(Opener opener)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), opener.Open);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100,
            new MarkTestSupport.FakeMarkStore());
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        return vm;
    }

    /// <summary>采集中时间区间可用并随判定下推（入口不再因采集态禁用）。</summary>
    [Fact]
    public async Task CaptureTimeRange_AppliedWhileCapturing()
    {
        using var scope = new TempScope();
        var opener = new Opener();
        var vm = MakeCapturingViewModel(opener);

        Assert.True(vm.FilterEnabled);
        Assert.True(vm.TextFilterEnabled);
        vm.TimeFromText = "12-06 10:00:00";
        vm.TimeToText = "12-06 10:05:00";
        var action = await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Applied, action);
        Assert.True(vm.IsFilterActive);
        Assert.True(vm.Filter.LiveMode);
        Assert.Contains("timeRange", opener.Payloads[^1]);
        Assert.Contains("10:00:00", opener.Payloads[^1]);
    }

    /// <summary>采集增量沿用同一区间：每次实时查询的载荷都携带该条件。</summary>
    [Fact]
    public async Task NewPublishedRowsJudgedByTimeRange()
    {
        using var scope = new TempScope();
        var opener = new Opener();
        var vm = MakeCapturingViewModel(opener);
        vm.TimeFromText = "12-06 10:00:00";
        await vm.ApplyFilterAsync(0);

        // 增量到达后重新判定：新查询的载荷仍带同一区间，区间外的行由引擎判定不命中
        vm.FilterText = "hit";
        await vm.ApplyFilterAsync((long)vm.TotalRows);

        Assert.Equal(2, opener.Payloads.Count);
        Assert.All(opener.Payloads, payload => Assert.Contains("timeRange", payload));
    }

    /// <summary>采集开始后按快照保留时间区间条件（MUST NOT 被隐式清除）。</summary>
    [Fact]
    public async Task CaptureStartKeepsTimeRange()
    {
        using var scope = new TempScope();
        var opener = new Opener();
        AppStorage.Current!.SetFilterState("Logcat", new FilterSnapshotSettings
        {
            TimeFrom = "12-06 10:00:00",
            TimeTo = "12-06 10:05:00",
        });
        var vm = MakeCapturingViewModel(opener);

        await vm.RestoreFilterForFormatForTest("Logcat");

        Assert.True(vm.IsFilterActive);
        Assert.Equal("12-06 10:00:00", vm.TimeFromText);
        Assert.Equal("12-06 10:05:00", vm.TimeToText);
        Assert.Contains("timeRange", opener.Payloads[^1]);
    }
}
