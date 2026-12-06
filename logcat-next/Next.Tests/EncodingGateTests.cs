using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 能力门控与状态栏编码段（tasks 3.2/3.4，design D5/D7）：
/// 编码入口三态门控、Auto 与既有打开同门控、装载完成态追加编码段、双语键在位。
/// </summary>
public class EncodingGateTests
{
    static MainViewModel MakeViewModel(Func<EngineCapabilities>? capabilities = null)
    {
        var vm = new MainViewModel(
            AssetLoc(),
            capabilitiesProvider: capabilities);
        vm.AttachDocumentForTest(
            new MarkTestSupport.StubView { TotalRows = 10 }, 10, new MarkTestSupport.FakeMarkStore());
        return vm;
    }

    static LocalizationService AssetLoc()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        return new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new EncodingGateSettings(),
            () => LocalizationService.ZhCn);
    }

    sealed class EncodingGateSettings : ISettingsService
    {
        public string? Lang { get; private set; }
        public void SetLanguage(string langCode) => Lang = langCode;
    }

    [Fact]
    public void EncodingEntryDisabledWhenUnsupported()
    {
        var vm = MakeViewModel(() => new EngineCapabilities(
            CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, null, null));
        Assert.True(vm.OpenEnabled);
        Assert.False(vm.OpenWithEncodingEnabled);
    }

    [Fact]
    public void EncodingEntryDisabledWhenUnknown()
    {
        var vm = MakeViewModel(() => EngineCapabilities.Unknown);
        Assert.False(vm.OpenWithEncodingEnabled);
    }

    [Fact]
    public void EncodingEntryEnabledWhenSupported()
    {
        var vm = MakeViewModel(() => new EngineCapabilities(
            CapabilitySupport.Supported, CapabilitySupport.Supported, null, null));
        Assert.True(vm.OpenWithEncodingEnabled);
    }

    [Fact]
    public void ContextReaderNullWhenUnsupported()
    {
        var vm = MakeViewModel(() => new EngineCapabilities(
            CapabilitySupport.Supported, CapabilitySupport.Unsupported, null, null));
        Assert.Null(vm.CreateRecordContext());
    }

    [Fact]
    public void ContextReaderNullWhenUnknown()
    {
        var vm = MakeViewModel(() => EngineCapabilities.Unknown);
        Assert.Null(vm.CreateRecordContext());
    }

    [Fact]
    public void ContextReaderNullWithoutSource()
    {
        var vm = MakeViewModel(() => new EngineCapabilities(
            CapabilitySupport.Supported, CapabilitySupport.Supported, null, null));
        Assert.Null(vm.CreateRecordContext());
    }

    [Fact]
    public void StatusTextAppendsEncodingAfterLoaded()
    {
        var vm = MakeViewModel(() => new EngineCapabilities(
            CapabilitySupport.Supported, CapabilitySupport.Supported, null, null));
        vm.SetStatusForTest("Status.Loaded", 10ul);
        var before = vm.StatusText;
        vm.SetDescriptorEncodingForTest("Gbk");
        Assert.NotEqual(before, vm.StatusText);
        Assert.Contains("GBK", vm.StatusText);
        Assert.StartsWith(before, vm.StatusText);
    }

    [Fact]
    public void StatusTextHasNoEncodingForOtherStatus()
    {
        var vm = MakeViewModel(() => new EngineCapabilities(
            CapabilitySupport.Supported, CapabilitySupport.Supported, null, null));
        vm.SetDescriptorEncodingForTest("Gbk");
        vm.SetStatusForTest("Status.Ready");
        Assert.DoesNotContain("GBK", vm.StatusText);
    }

    [Fact]
    public void StatusTextSuffixFollowsLanguageSwitch()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        var zh = new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new EncodingGateSettings(),
            () => LocalizationService.ZhCn);
        var en = new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new EncodingGateSettings(),
            () => "en");
        Assert.Contains("GBK", EncodingLabels.StatusSuffix("Gbk", zh));
        Assert.Contains("GBK", EncodingLabels.StatusSuffix("Gbk", en));
        // 两语言文案均非键名回显（键存在于资源文件）
        Assert.DoesNotContain("Encoding.Gbk", EncodingLabels.StatusSuffix("Gbk", zh));
        Assert.DoesNotContain("Encoding.Gbk", EncodingLabels.StatusSuffix("Gbk", en));
    }

    [Fact]
    public void EncodingKeysPresentInBothLanguages()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Strings");
        var zh = File.ReadAllText(Path.Combine(root, "Strings.zh-CN.json"));
        var en = File.ReadAllText(Path.Combine(root, "Strings.en.json"));
        foreach (var key in new[]
                 {
                     "Menu.OpenWithEncoding", "Encoding.Auto", "Encoding.Utf8", "Encoding.Gbk",
                     "Encoding.Utf16Le", "Encoding.Utf16Be", "Status.EncodingUnsupported",
                     "Detail.Context.Title", "Detail.Context.LineNumber", "Detail.Context.Text",
                     "Detail.Context.Unavailable",
                 })
        {
            Assert.Contains($"\"{key}\"", zh);
            Assert.Contains($"\"{key}\"", en);
        }
    }
}
