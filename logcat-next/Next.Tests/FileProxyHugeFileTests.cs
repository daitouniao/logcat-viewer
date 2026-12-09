using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Xunit;

namespace Next.Tests;

/// <summary>超大文件确认门控（tasks 3.5）：确认 / 取消 / 低于阈值不弹。</summary>
public class FileProxyHugeFileTests
{
    static MainViewModel Vm()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        var loc = new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new FixedSettings(),
            () => "zh-CN");
        return new MainViewModel(loc);
    }

    [Fact]
    public async Task BelowThresholdDoesNotPrompt()
    {
        var vm = Vm();
        var called = 0;
        vm.ConfirmHugeFile = _ => { called++; return Task.FromResult(true); };
        Assert.True(await vm.ShouldProceedWithHugeFileAsync(
            "ProxySpool", FileProxyConfig.HugeFileThreshold - 1));
        Assert.Equal(0, called);
    }

    [Fact]
    public async Task NonProxyRouteDoesNotPromptEvenWhenHuge()
    {
        var vm = Vm();
        var called = 0;
        vm.ConfirmHugeFile = _ => { called++; return Task.FromResult(true); };
        Assert.True(await vm.ShouldProceedWithHugeFileAsync(
            "LocalDirect", FileProxyConfig.HugeFileThreshold));
        Assert.Equal(0, called);
    }

    [Fact]
    public async Task ConfirmedHugeFileProceedsAndPassesSize()
    {
        var vm = Vm();
        long? seen = null;
        vm.ConfirmHugeFile = size =>
        {
            seen = size;
            return Task.FromResult(true);
        };
        Assert.True(await vm.ShouldProceedWithHugeFileAsync(
            "ProxySpool", FileProxyConfig.HugeFileThreshold));
        Assert.Equal(FileProxyConfig.HugeFileThreshold, seen);
    }

    [Fact]
    public async Task CancelledHugeFileStopsLoad()
    {
        var vm = Vm();
        vm.ConfirmHugeFile = _ => Task.FromResult(false);
        Assert.False(await vm.ShouldProceedWithHugeFileAsync(
            "ProxySpool", FileProxyConfig.HugeFileThreshold + 1));
    }

    sealed class FixedSettings : ISettingsService
    {
        public string? Lang { get; private set; }
        public void SetLanguage(string langCode) => Lang = langCode;
    }
}
