using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>装载进度纯逻辑与状态栏文案（tasks 2.1 / 2.2 / 3.2 / 3.3）。</summary>
public class LoadProgressTests
{
    static readonly Dictionary<string, string> Zh = new()
    {
        ["Status.Loading"] = "正在加载 {0}…",
        ["Status.LoadingProgress"] = "正在加载 {0}…（{1} {2}%）",
        ["Status.LoadingStage"] = "正在加载 {0}…（{1}）",
        ["Status.LoadingProxyGrowing"] = "正在加载 {0}…（经文件代理读取，已接收 {1}，源文件持续增长）",
        ["Stage.Opening"] = "打开中",
        ["Stage.Spooling"] = "转存中",
        ["Stage.Indexing"] = "索引中",
        ["Stage.Capturing"] = "采集中",
        ["Stage.Draining"] = "收尾中",
        ["Stage.Unknown"] = "处理中",
    };

    static readonly Dictionary<string, string> En = new()
    {
        ["Status.Loading"] = "Loading {0}…",
        ["Status.LoadingProgress"] = "Loading {0}… ({1} {2}%)",
        ["Status.LoadingStage"] = "Loading {0}… ({1})",
        ["Status.LoadingProxyGrowing"] = "Loading {0}… (reading via file proxy, {1} received, source is growing)",
        ["Stage.Opening"] = "Opening",
        ["Stage.Spooling"] = "Transferring",
        ["Stage.Indexing"] = "Indexing",
        ["Stage.Capturing"] = "Capturing",
        ["Stage.Draining"] = "Finishing",
        ["Stage.Unknown"] = "Working",
    };

    static LocalizationService MakeLocalization()
    {
        var loc = new LocalizationService(Zh, En, new NullSettings(), () => "zh-CN");
        loc.Initialize(new NextSettings());
        return loc;
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    [Fact]
    public void StageMapsToLocalizationKey()
    {
        Assert.Equal("Stage.Opening", LoadProgressView.From(new LogcoreProgress("Opening", 0, null)).StageKey);
        Assert.Equal("Stage.Spooling", LoadProgressView.From(new LogcoreProgress("Spooling", 0, 10)).StageKey);
        Assert.Equal("Stage.Indexing", LoadProgressView.From(new LogcoreProgress("Indexing", 5, 10)).StageKey);
        Assert.Equal("Stage.Decoding", LoadProgressView.From(new LogcoreProgress("Decoding", 3, 10)).StageKey);
        Assert.Equal("Stage.Capturing", LoadProgressView.From(new LogcoreProgress("Capturing", 0, null)).StageKey);
        Assert.Equal("Stage.Draining", LoadProgressView.From(new LogcoreProgress("Draining", 0, 3)).StageKey);
    }

    [Fact]
    public void UnknownStageFallsBackToGenericKey() =>
        Assert.Equal("Stage.Unknown", LoadProgressView.From(new LogcoreProgress("Mystery", 0, null)).StageKey);

    [Fact]
    public void PercentIsNullWhenTotalMissing() =>
        Assert.Null(LoadProgressView.From(new LogcoreProgress("Opening", 0, null)).Percent);

    [Fact]
    public void PercentIsNullWhenTotalZero() =>
        Assert.Null(LoadProgressView.From(new LogcoreProgress("Indexing", 0, 0)).Percent);

    [Fact]
    public void PercentClampsAtHundred()
    {
        Assert.Equal(100, LoadProgressView.From(new LogcoreProgress("Indexing", 100, 100)).Percent);
        Assert.Equal(100, LoadProgressView.From(new LogcoreProgress("Indexing", 150, 100)).Percent);
    }

    [Fact]
    public void PercentFloorsToInteger() =>
        Assert.Equal(33, LoadProgressView.From(new LogcoreProgress("Indexing", 1, 3)).Percent);

    // ── 代理拉取映射（spec next/load-progress / next/file-proxy 拉取进度呈现）──

    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 25)]
    [InlineData(100, 50)]
    public void ProxySpoolingMapsToFirstHalf(ulong value, int expected)
    {
        Assert.Equal(expected, LoadProgressView.From(new LogcoreProgress("Spooling", value, 100), proxy: true).Percent);
    }

    [Theory]
    [InlineData("Indexing", 0, 50)]
    [InlineData("Indexing", 100, 100)]
    [InlineData("Decoding", 50, 75)]
    [InlineData("Draining", 100, 100)]
    public void ProxyPostSpoolStagesMapToSecondHalf(string stage, ulong value, int expected)
    {
        Assert.Equal(expected, LoadProgressView.From(new LogcoreProgress(stage, value, 100), proxy: true).Percent);
    }

    [Fact]
    public void ProxyPostSpoolUnknownTotalStartsAtFifty() =>
        Assert.Equal(50, LoadProgressView.From(new LogcoreProgress("Indexing", 0, null), proxy: true).Percent);

    [Fact]
    public void ProxyChaseHoldsUpperBoundAndCarriesBytes()
    {
        var view = LoadProgressView.From(new LogcoreProgress("Spooling", 150, 100), proxy: true);
        Assert.Equal(50, view.Percent);
        Assert.Equal(150, view.ReceivedBytes);
        Assert.True(view.Growing);
    }

    [Fact]
    public void ThrottleKeepsRefreshingChaseBytes()
    {
        var throttle = new LoadProgressThrottle(proxy: true);
        Assert.True(throttle.TryNext(new LogcoreProgress("Spooling", 150, 100), out var first));
        Assert.True(throttle.TryNext(new LogcoreProgress("Spooling", 160, 100), out var second));
        Assert.Equal(150, first.ReceivedBytes);
        Assert.Equal(160, second.ReceivedBytes);
    }

    [Fact]
    public void VmProxyChaseShowsReceivedBytesInsteadOfPercent()
    {
        var vm = new MainViewModel(MakeLocalization());
        var generation = vm.BeginLoad("grow.log", proxy: true);
        vm.ApplyProgress(generation, "grow.log", new LogcoreProgress("Spooling", 1_572_864, 1_048_576));
        Assert.Contains("持续增长", vm.StatusText);
        Assert.Contains("1.5 MB", vm.StatusText);
        Assert.DoesNotContain("100%", vm.StatusText);
    }

    [Fact]
    public void VmProxyPostSpoolDoesNotFallBackToZero()
    {
        var vm = new MainViewModel(MakeLocalization());
        var generation = vm.BeginLoad("proxy.log", proxy: true);
        vm.ApplyProgress(generation, "proxy.log", new LogcoreProgress("Spooling", 100, 100));
        Assert.Contains("50%", vm.StatusText);
        vm.ApplyProgress(generation, "proxy.log", new LogcoreProgress("Indexing", 0, 100));
        Assert.Contains("50%", vm.StatusText);
        Assert.DoesNotContain(" 0%", vm.StatusText);
    }

    [Fact]
    public void VmProxyDecodeStageDoesNotFallBackToZero()
    {
        var vm = new MainViewModel(MakeLocalization());
        var generation = vm.BeginLoad("proxy.log", proxy: true);
        vm.ApplyProgress(generation, "proxy.log", new LogcoreProgress("Indexing", 100, 100));
        Assert.Contains("100%", vm.StatusText);
        vm.ApplyProgress(generation, "proxy.log", new LogcoreProgress("Decoding", 0, 100));
        Assert.Contains("50%", vm.StatusText);
    }

    [Fact]
    public void ThrottleReportsFirstSnapshot()
    {
        var throttle = new LoadProgressThrottle();
        Assert.True(throttle.TryNext(new LogcoreProgress("Opening", 0, null), out _));
    }

    [Fact]
    public void ThrottleSkipsSameStageAndPercent()
    {
        var throttle = new LoadProgressThrottle();
        Assert.True(throttle.TryNext(new LogcoreProgress("Indexing", 10, 100), out _));
        Assert.False(throttle.TryNext(new LogcoreProgress("Indexing", 10, 100), out _));
    }

    [Fact]
    public void ThrottleReportsOnStageChange()
    {
        var throttle = new LoadProgressThrottle();
        Assert.True(throttle.TryNext(new LogcoreProgress("Opening", 0, null), out _));
        Assert.True(throttle.TryNext(new LogcoreProgress("Indexing", 0, 100), out _));
    }

    [Fact]
    public void ThrottleReportsOnPercentChange()
    {
        var throttle = new LoadProgressThrottle();
        Assert.True(throttle.TryNext(new LogcoreProgress("Indexing", 10, 100), out _));
        Assert.True(throttle.TryNext(new LogcoreProgress("Indexing", 11, 100), out _));
    }

    [Fact]
    public void VmShowsProgressWithPercent()
    {
        var vm = new MainViewModel(MakeLocalization());
        var generation = vm.BeginLoad("big.log");
        vm.ApplyProgress(generation, "big.log", new LogcoreProgress("Indexing", 50, 100));
        Assert.Contains("索引中", vm.StatusText);
        Assert.Contains("50%", vm.StatusText);
    }

    [Fact]
    public void VmShowsStageWhenTotalMissing()
    {
        var vm = new MainViewModel(MakeLocalization());
        var generation = vm.BeginLoad("big.log");
        vm.ApplyProgress(generation, "big.log", new LogcoreProgress("Opening", 0, null));
        Assert.Contains("打开中", vm.StatusText);
        Assert.DoesNotContain("%", vm.StatusText);
    }

    [Fact]
    public void VmClearsProgressOnLoadStart()
    {
        var vm = new MainViewModel(MakeLocalization());
        var first = vm.BeginLoad("a.log");
        vm.ApplyProgress(first, "a.log", new LogcoreProgress("Indexing", 50, 100));
        vm.BeginLoad("b.log");
        Assert.DoesNotContain("%", vm.StatusText);
        Assert.Contains("正在加载", vm.StatusText);
    }

    [Fact]
    public void VmReformatsProgressAfterLanguageSwitch()
    {
        var loc = MakeLocalization();
        var vm = new MainViewModel(loc);
        var generation = vm.BeginLoad("big.log");
        vm.ApplyProgress(generation, "big.log", new LogcoreProgress("Indexing", 50, 100));
        loc.SetLanguage("en", save: false);
        vm.RefreshStatusOnLanguageChanged();
        Assert.Contains("Indexing", vm.StatusText);
        Assert.Contains("50%", vm.StatusText);
    }

    [Fact]
    public void LateProgressDoesNotOverrideNewLoad()
    {
        var vm = new MainViewModel(MakeLocalization());
        var old = vm.BeginLoad("old.log");
        var current = vm.BeginLoad("new.log");
        vm.ApplyProgress(old, "old.log", new LogcoreProgress("Indexing", 90, 100));
        Assert.DoesNotContain("%", vm.StatusText);
        vm.ApplyProgress(current, "new.log", new LogcoreProgress("Indexing", 10, 100));
        Assert.Contains("10%", vm.StatusText);
    }
}
