using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 统计弹窗视图模型（tasks 3.1 / 3.2 / 3.4）：维度切换重取、截断提示、缺失项独立呈现、
/// 空态与失败占位、latest-wins 丢弃过期结果、口径标注、崩溃清单与类别筛选。
/// </summary>
public class StatsPanelVmTests
{
    /// <summary>可控取数假实现：每次 Fetch 登记调用并在对应门释放时返回。</summary>
    sealed class FakeFetchService : IStatsFetchService
    {
        readonly List<TaskCompletionSource<StatsSnapshot>> _gates = [];
        readonly SemaphoreSlim _callsSignal = new(0);

        public List<(StatsScope Scope, string Dimension, int[] Kinds)> Calls { get; } = [];
        public int Disposed { get; private set; }
        public Exception? ThrowOnGate { get; set; }

        public TaskCompletionSource<StatsSnapshot> NextGate()
        {
            var tcs = new TaskCompletionSource<StatsSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            _gates.Add(tcs);
            return tcs;
        }

        public async Task WaitForCallsAsync(int count)
        {
            while (Calls.Count < count)
            {
                await _callsSignal.WaitAsync();
            }
        }

        public StatsSnapshot Fetch(
            StatsScope scope, string dimension, IReadOnlyCollection<int> crashKinds, int topN, int crashLimit)
        {
            Calls.Add((scope, dimension, [.. crashKinds]));
            _callsSignal.Release();
            var index = Calls.Count - 1;
            var snapshot = WaitForGate(index).Task.GetAwaiter().GetResult();
            if (ThrowOnGate is not null)
            {
                throw ThrowOnGate;
            }
            return snapshot;
        }

        /// <summary>门按调用序号登记；等待登记避免触发型刷新与测试建门的注册竞态。</summary>
        TaskCompletionSource<StatsSnapshot> WaitForGate(int index)
        {
            while (_gates.Count <= index)
            {
                Thread.Sleep(10);
            }
            return _gates[index];
        }

        public void Dispose() => Disposed++;
    }

    static StatsSnapshot Snapshot(
        string? value = "Alpha",
        ulong count = 3,
        bool truncated = false,
        ulong totalDistinct = 1,
        CrashItem? crash = null,
        ulong crashTotal = 0)
    {
        var items = value is null
            ? new List<AggregateItem> { new(true, null, count) }
            : new List<AggregateItem> { new(false, value, count) };
        var crashes = crash is null
            ? new StatsCrashList([], crashTotal, false)
            : new StatsCrashList([crash], crashTotal, false);
        return new StatsSnapshot(
            new StatsDistribution(items, totalDistinct, truncated),
            crashes);
    }

    static (StatsPanelViewModel Vm, FakeFetchService Service, List<string> Status) Make(
        Func<string?>? scopePayload = null)
    {
        var service = new FakeFetchService();
        var status = new List<string>();
        var vm = new StatsPanelViewModel(
            MarkTestSupport.Loc(),
            service,
            scopePayload ?? (() => null),
            (key, args) => status.Add(args.Length == 0 ? key : string.Format(key, args)));
        return (vm, service, status);
    }

    [Fact]
    public async Task StatsPanel_Dimension_Switch_Reloads()
    {
        var (vm, service, _) = Make();
        var gate = service.NextGate();
        gate.SetResult(Snapshot(value: "Alpha"));
        await vm.RefreshAsync();
        Assert.Single(service.Calls);
        Assert.Equal("level", service.Calls[0].Dimension);

        var gate2 = service.NextGate();
        gate2.SetResult(Snapshot(value: "TagA"));
        vm.Dimension = StatsDimension.Tag;
        await vm.LastRefresh;
        Assert.Equal(2, service.Calls.Count);
        Assert.Equal("tag", service.Calls[1].Dimension);
        Assert.Equal("TagA", vm.DistributionItems[0].Label);
    }

    [Fact]
    public async Task StatsPanel_Level_Letter_Mapping()
    {
        var (vm, service, _) = Make();
        var gate = service.NextGate();
        gate.SetResult(Snapshot(value: "4"));
        await vm.RefreshAsync();
        Assert.Equal("W", vm.DistributionItems[0].Label);
    }

    /// <summary>截断：提示截断前去重取值项数与展示项数。</summary>
    [Fact]
    public async Task StatsPanel_Truncation_ShowsTotalDistinct()
    {
        var (vm, service, _) = Make();
        var gate = service.NextGate();
        gate.SetResult(Snapshot(value: "A", totalDistinct: 7, truncated: true));
        await vm.RefreshAsync();
        Assert.Equal("已截断：共 7 个不同取值，仅展示计数最高的前 1 项", vm.DistTotalText);
    }

    [Fact]
    public async Task StatsPanel_Missing_Meta_ShownAsUnknown()
    {
        var (vm, service, _) = Make();
        var gate = service.NextGate();
        gate.SetResult(Snapshot(value: null, count: 2));
        await vm.RefreshAsync();
        Assert.True(vm.DistributionItems[0].IsMissing);
        Assert.Equal("未知", vm.DistributionItems[0].Label);
    }

    /// <summary>空结果集与失败：空态不报错；失败呈占位并落状态栏，再次触发重试。</summary>
    [Fact]
    public async Task StatsPanel_Empty_And_Failure_States()
    {
        var (vm, service, status) = Make();
        var gate = service.NextGate();
        gate.SetResult(new StatsSnapshot(
            new StatsDistribution([], 0, false), new StatsCrashList([], 0, false)));
        await vm.RefreshAsync();
        Assert.False(vm.HasDistribution);
        Assert.False(vm.HasCrashes);
        Assert.False(vm.FetchFailed);

        var failGate = service.NextGate();
        failGate.SetResult(Snapshot());
        service.ThrowOnGate = new InvalidOperationException("boom");
        await vm.RefreshAsync();
        Assert.True(vm.FetchFailed);
        Assert.False(vm.HasDistribution);
        Assert.Contains("Stats.FetchFailed", status);

        service.ThrowOnGate = null;
        var retryGate = service.NextGate();
        retryGate.SetResult(Snapshot(value: "5"));
        await vm.RefreshAsync();
        Assert.False(vm.FetchFailed);
        Assert.Equal("E", vm.DistributionItems[0].Label);
    }

    /// <summary>latest-wins：旧口径取数完成时被代数守卫丢弃，不覆盖新口径结果。</summary>
    [Fact]
    public async Task StatsPanel_InFlight_NonBlocking_LatestWins()
    {
        var (vm, service, _) = Make();
        var staleGate = service.NextGate();
        var t1 = vm.RefreshAsync();
        await service.WaitForCallsAsync(1);
        Assert.True(vm.IsFetching);

        // 新口径触发第二次取数并先完成（值取级别编码，呈现按字母映射）
        var freshGate = service.NextGate();
        freshGate.SetResult(Snapshot(value: "3"));
        var t2 = vm.RefreshAsync();
        await service.WaitForCallsAsync(2);
        await t2;
        Assert.False(vm.IsFetching);
        Assert.Equal("I", vm.DistributionItems[0].Label);

        // 旧取数此时才完成：结果被丢弃
        staleGate.SetResult(Snapshot(value: "4"));
        await t1;
        Assert.Equal("I", vm.DistributionItems[0].Label);
    }

    /// <summary>口径标注：载荷 null = 全量文档；非 null = 当前过滤结果。</summary>
    [Fact]
    public async Task StatsPanel_ScopeLabel_FollowsView()
    {
        string? payload = null;
        var (vm, service, _) = Make(() => payload);
        var gate = service.NextGate();
        gate.SetResult(Snapshot());
        await vm.RefreshAsync();
        Assert.True(vm.ScopeFull);
        Assert.Equal("全量文档", vm.ScopeText);

        payload = """{"msg":{}}""";
        vm.OnScopeChanged();
        var gate2 = service.NextGate();
        gate2.SetResult(Snapshot());
        await vm.LastRefresh;
        Assert.False(vm.ScopeFull);
        Assert.Equal("当前过滤结果", vm.ScopeText);
    }

    // ── 崩溃清单 ──

    [Fact]
    public async Task CrashList_Columns_And_Total()
    {
        var (vm, service, _) = Make();
        var crash = new CrashItem(42, 2, "java.lang.IllegalStateException", "com.demo", 123, 456);
        var gate = service.NextGate();
        gate.SetResult(Snapshot(crash: crash, crashTotal: 2));
        await vm.RefreshAsync();
        var row = vm.CrashItems.Single();
        Assert.Equal(42, row.Row);
        Assert.Equal("ANR", row.Kind);
        Assert.Equal("java.lang.IllegalStateException", row.ExceptionType);
        Assert.Equal("com.demo", row.PackageName);
        Assert.Equal("123", row.Pid);
        Assert.Equal("456", row.Tid);
        Assert.Equal("共 2 起崩溃", vm.CrashTotalText);
        Assert.True(vm.HasCrashes);
    }

    /// <summary>缺失字段留空呈现，不视为错误。</summary>
    [Fact]
    public async Task CrashList_Missing_Fields_Blank()
    {
        var (vm, service, _) = Make();
        var crash = new CrashItem(7, 0, null, null, null, null);
        var gate = service.NextGate();
        gate.SetResult(Snapshot(crash: crash, crashTotal: 1));
        await vm.RefreshAsync();
        var row = vm.CrashItems.Single();
        Assert.Equal("", row.ExceptionType);
        Assert.Equal("", row.PackageName);
        Assert.Equal("", row.Pid);
        Assert.Equal("Java 崩溃", row.Kind);
    }

    [Fact]
    public async Task CrashList_KindFilter_MultiSelect()
    {
        var (vm, service, _) = Make();
        var gate = service.NextGate();
        gate.SetResult(Snapshot());
        await vm.RefreshAsync();

        var gate2 = service.NextGate();
        gate2.SetResult(Snapshot());
        vm.SetKindSelected(2, true);
        await vm.LastRefresh;
        Assert.Equal([2], service.Calls[1].Kinds);

        var gate3 = service.NextGate();
        gate3.SetResult(Snapshot());
        vm.SetKindSelected(0, true);
        await vm.LastRefresh;
        Assert.Equal([0, 2], service.Calls[2].Kinds);

        var gate4 = service.NextGate();
        gate4.SetResult(Snapshot());
        vm.SetKindSelected(2, false);
        await vm.LastRefresh;
        Assert.Equal([0], service.Calls[3].Kinds);
    }

    /// <summary>未知编码按未知类别呈现原始编码；截断时总数为截断前数量。</summary>
    [Fact]
    public async Task CrashList_UnknownKind_ShowsRawCode_And_Truncation()
    {
        var (vm, service, _) = Make();
        var crash = new CrashItem(9, 9, null, null, null, null);
        var crashes = new StatsCrashList([crash], 5, true);
        var gate = service.NextGate();
        gate.SetResult(new StatsSnapshot(
            new StatsDistribution([], 0, false), crashes));
        await vm.RefreshAsync();
        Assert.Equal("未知崩溃（编码 9）", vm.CrashItems.Single().Kind);
        Assert.Equal("已截断：共 5 起崩溃，仅展示按文档行号升序的前 1 起", vm.CrashTotalText);
    }

    /// <summary>未知编码不可作为筛选参数：调用不改状态、不触发取数（引擎按参数错误拒绝）。</summary>
    [Fact]
    public async Task CrashList_UnknownKind_NotFilterable()
    {
        var (vm, service, _) = Make();
        var gate = service.NextGate();
        gate.SetResult(Snapshot());
        await vm.RefreshAsync();
        Assert.Equal(4, vm.KindOptions.Count);

        vm.SetKindSelected(9, true);
        vm.SetKindSelected(-1, true);
        await Task.Yield();
        Assert.Equal(1, service.Calls.Count);
        Assert.All(vm.KindOptions, o => Assert.False(o.IsSelected));
    }
}
