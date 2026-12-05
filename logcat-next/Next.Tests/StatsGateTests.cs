using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 统计入口门控与口径版本（tasks 3.3 / 3.4 / 3.5）：入口仅文件视图可用；口径版本在
/// 过滤生效 / 清除与装载完成时递增；崩溃条目定位的全量 / 过滤视图路径；双语文案键在位。
/// </summary>
public class StatsGateTests
{
    sealed class FakeQuery : IQueryPageSource, IDisposable
    {
        public ulong RowCount { get; init; } = 1;

        public long? ResolveResult { get; init; }

        public long? Resolve(long docRow) => ResolveResult;

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;

        public void Dispose() { }
    }

    static MainViewModel MakeViewModel(Func<string, IQueryPageSource>? openQuery = null) =>
        new(MarkTestSupport.Loc(), openQuery);

    [Fact]
    public void StatsEntry_Gating()
    {
        var vm = MakeViewModel();
        Assert.False(vm.StatsEnabled);   // 未装载文档

        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100);
        Assert.True(vm.StatsEnabled);    // 文件视图可用

        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.False(vm.StatsEnabled);   // 采集运行中禁用（引擎拒绝采集查询）

        vm.SetCaptureStateForTest(CaptureState.Stopping);
        Assert.False(vm.StatsEnabled);   // 停止收尾禁用

        vm.SetCaptureStateForTest(CaptureState.Promoted);
        Assert.True(vm.StatsEnabled);    // 提升后的文件视图可用

        vm.SetCaptureStateForTest(CaptureState.Idle);
        Assert.True(vm.StatsEnabled);
    }

    /// <summary>过滤生效 / 清除翻转时口径版本递增、载荷切换；输入原文变化不触发。</summary>
    [Fact]
    public async Task StatsScope_Version_OnFilterApplied_And_Cleared()
    {
        var vm = MakeViewModel(_ => new FakeQuery());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100);
        var version = vm.StatsScopeVersion;

        vm.FilterText = "hit";   // 输入原文：未生效，不触发
        Assert.Equal(version, vm.StatsScopeVersion);
        Assert.Null(vm.StatsScopePayload);

        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));
        Assert.Equal(version + 1, vm.StatsScopeVersion);
        Assert.NotNull(vm.StatsScopePayload);
        Assert.Contains("msg", vm.StatsScopePayload!);

        Assert.Equal(FilterAction.Cleared, vm.ClearFilter(0));
        Assert.Equal(version + 2, vm.StatsScopeVersion);
        Assert.Null(vm.StatsScopePayload);
    }

    [Fact]
    public void CrashLocate_FullView_SelectsAndScrolls()
    {
        var vm = MakeViewModel();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100);
        Assert.Equal(30, vm.ResolveCrashTarget(30));   // 全量视图：视图行号即文档行号
        Assert.Null(vm.ResolveCrashTarget(100));       // 越界不可定位
        Assert.Null(vm.ResolveCrashTarget(-1));
    }

    /// <summary>过滤视图：文档行经查询解析为最近命中行（FilterPageProvider.ResolveDocRow）。</summary>
    [Fact]
    public async Task CrashLocate_FilterView_ResolvesNearest()
    {
        var vm = MakeViewModel(_ => new FakeQuery { ResolveResult = 30, RowCount = 3 });
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100);
        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);

        Assert.Equal(30, vm.ResolveCrashTarget(10));
    }

    [Fact]
    public void CrashLocate_Unresolvable_ShowsStatus()
    {
        var vm = MakeViewModel();
        Assert.Null(vm.ResolveCrashTarget(0));   // 无文档

        vm.ShowStatsTargetNotInScope();
        Assert.Contains("该行不在当前结果集中", vm.StatusText);
    }

    /// <summary>换文件装载完成触发口径版本（弹窗打开时按新文件全量刷新，design D9）。</summary>
    [Fact]
    public void StatsScope_Version_OnDocumentAttached()
    {
        var vm = MakeViewModel();
        var version = vm.StatsScopeVersion;
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 50 }, 50);
        Assert.Equal(version + 1, vm.StatsScopeVersion);
    }

    /// <summary>统计文案键双语在位（§一.4 口径：双语各断言，防单边漏键）。</summary>
    [Fact]
    public void StatsKeysExistInBothLanguages()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        var zh = LocalizationService.LoadStrings(dir, "Strings.zh-CN.json");
        var en = LocalizationService.LoadStrings(dir, "Strings.en.json");
        var keys = new[]
        {
            "Menu.StatsCrash", "Stats.WindowTitle", "Stats.Scope.Caption", "Stats.ScopeFull",
            "Stats.ScopeFiltered", "Stats.Dim.Level", "Stats.Dim.Tag", "Stats.Dim.Pid",
            "Stats.Dim.Minute", "Stats.DistributionTitle", "Stats.CrashTitle",
            "Stats.Filter.Caption", "Stats.InFlight", "Stats.FetchFailedPlaceholder",
            "Stats.FetchFailed", "Stats.Empty", "Stats.DistTotal", "Stats.DistTruncated",
            "Stats.CrashTotal", "Stats.CrashTruncated", "Stats.KindUnknownCode",
            "Stats.TargetNotInScope",
        };
        Assert.NotEmpty(zh);
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺键 {key}");
            Assert.False(string.IsNullOrWhiteSpace(zh[key]), $"zh 空译文 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺键 {key}");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"en 空译文 {key}");
        }
    }
}
