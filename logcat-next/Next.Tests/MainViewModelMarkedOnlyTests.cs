using System.Text.Json;
using Next.App.Localization;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 「仅看标记」视图模型接线（tasks 4.6）：开启 / 关闭、与关键词组合、查询中禁用、
/// 清除联动与语言切换后的文案。
/// </summary>
public class MainViewModelMarkedOnlyTests
{
    sealed class Query : IQueryPageSource, IDisposable
    {
        public ulong RowCount => 2;

        public long? Resolve(long docRow) => 0;

        public LogcorePage GetPage(long start, int count) => new(
            [new LogcorePageRow { Ord = 0 }, new LogcorePageRow { Ord = 5 }], 0);

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;

        public void Dispose() { }
    }

    sealed class Opener
    {
        public ManualResetEventSlim? Gate { get; set; }

        public List<string> Payloads { get; } = [];

        public IQueryPageSource Open(string json)
        {
            Payloads.Add(json);
            Gate?.Wait(TimeSpan.FromSeconds(5));
            return new Query();
        }
    }

    static (MainViewModel Vm, LocalizationService Loc, Opener Opener) MakeViewModel()
    {
        var opener = new Opener();
        var loc = MarkTestSupport.Loc();
        var vm = new MainViewModel(loc, opener.Open);
        var store = new MarkTestSupport.FakeMarkStore();
        store.Marked.Add(2);
        store.Marked.Add(9);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 1000 }, 1000, store);
        return (vm, loc, opener);
    }

    [Fact]
    public async Task EnablingWithEmptyInputFiltersMarkedOnly()
    {
        var (vm, _, opener) = MakeViewModel();

        var action = await vm.SetMarkedOnlyAsync(true, anchorDocRow: 0);

        Assert.Equal(FilterAction.Applied, action);
        Assert.True(vm.MarkedOnly);
        Assert.True(vm.IsFilterActive);
        using var doc = JsonDocument.Parse(Assert.Single(opener.Payloads));
        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
    }

    [Fact]
    public async Task DisablingWithEmptyInputRestoresFullView()
    {
        var (vm, _, _) = MakeViewModel();
        await vm.SetMarkedOnlyAsync(true, 0);

        var action = await vm.SetMarkedOnlyAsync(false, 0);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(vm.MarkedOnly);
        Assert.False(vm.IsFilterActive);
        Assert.Contains("已加载", vm.StatusText);
    }

    [Fact]
    public async Task CombinesWithKeywords()
    {
        var (vm, _, opener) = MakeViewModel();
        vm.FilterText = "hit";

        await vm.SetMarkedOnlyAsync(true, 0);

        using var doc = JsonDocument.Parse(opener.Payloads[^1]);
        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
        Assert.True(doc.RootElement.TryGetProperty("msg", out _));
    }

    [Fact]
    public async Task QueryInProgressRejectsSwitch()
    {
        var (vm, _, opener) = MakeViewModel();
        vm.FilterText = "hit";
        using var gate = new ManualResetEventSlim(false);
        opener.Gate = gate;

        var pending = vm.ApplyFilterAsync(0);
        Assert.True(vm.IsFiltering);
        Assert.False(vm.FilterEnabled);

        var action = await vm.SetMarkedOnlyAsync(true, 0);

        Assert.Equal(FilterAction.Busy, action);
        Assert.False(vm.MarkedOnly);

        gate.Set();
        Assert.Equal(FilterAction.Applied, await pending);
    }

    [Fact]
    public async Task ClearClosesSwitchAndRestoresStatus()
    {
        var (vm, _, _) = MakeViewModel();
        await vm.SetMarkedOnlyAsync(true, 0);

        var action = vm.ClearFilter(null);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(vm.MarkedOnly);
        Assert.False(vm.IsFilterActive);
        Assert.Contains("已加载", vm.StatusText);
    }

    [Fact]
    public async Task LanguageSwitchRebuildsToggleLabel()
    {
        var (vm, loc, _) = MakeViewModel();
        await vm.SetMarkedOnlyAsync(true, 0);

        loc.SetLanguage("en", save: false);
        vm.RefreshStatusOnLanguageChanged();

        Assert.Equal("Marked only (2)", vm.MarkedOnlyText);
        Assert.Equal("[2]", vm.MarkedOnlyCheckText);
    }
}
