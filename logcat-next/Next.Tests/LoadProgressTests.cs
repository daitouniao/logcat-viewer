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
