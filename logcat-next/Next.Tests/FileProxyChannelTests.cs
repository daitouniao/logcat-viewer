using Next.App.Localization;
using Next.App.Storage;
using Next.App.ViewModels;
using Xunit;

namespace Next.Tests;

/// <summary>渠道状态区状态机与双语（tasks 3.3）。</summary>
public class FileProxyChannelTests
{
    static LocalizationService AssetLoc(string culture)
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        return new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new FixedSettings(),
            () => culture);
    }

    [Fact]
    public void ChannelTextMapsThreeStatesAndEmptyPlaceholder()
    {
        var loc = AssetLoc("zh-CN");
        var vm = new MainViewModel(loc);

        Assert.Equal("", vm.ChannelText);
        vm.SetDescriptorChannelForTest("Local");
        Assert.Equal("直接读", vm.ChannelText);
        vm.SetDescriptorChannelForTest("FileProxy");
        Assert.Equal("文件代理读", vm.ChannelText);
        vm.SetDescriptorChannelForTest("AdbCapture");
        Assert.Equal("设备采集", vm.ChannelText);
        vm.SetDescriptorChannelForTest(null);
        Assert.Equal("", vm.ChannelText);
        vm.SetDescriptorChannelForTest("UnknownWire");
        Assert.Equal("", vm.ChannelText);
    }

    [Fact]
    public void ChannelTextRefreshesOnLanguageChange()
    {
        var loc = AssetLoc("zh-CN");
        var vm = new MainViewModel(loc);
        vm.SetDescriptorChannelForTest("FileProxy");
        Assert.Equal("文件代理读", vm.ChannelText);

        loc.SetLanguage(LocalizationService.En, save: false);
        vm.RefreshStatusOnLanguageChanged();
        Assert.Equal("File proxy", vm.ChannelText);
    }

    sealed class FixedSettings : ISettingsService
    {
        public string? Lang { get; private set; }

        public void SetLanguage(string langCode) => Lang = langCode;
    }
}
