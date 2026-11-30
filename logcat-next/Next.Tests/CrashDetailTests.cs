using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>详情窗口崩溃信息区（design D5/D6）：字段、占位、非崩溃隐藏、语言切换与退订。</summary>
public class CrashDetailTests
{
    static LocalizationService MakeService()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        return new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new FixedSettingsService(),
            () => LocalizationService.ZhCn);
    }

    sealed class FixedSettingsService : ISettingsService
    {
        public string? Lang { get; private set; }
        public void SetLanguage(string langCode) => Lang = langCode;
    }

    /// <summary>崩溃行输出类别、异常类型与包名三项。</summary>
    [Fact]
    public void BuildsThreeFieldsForCrash()
    {
        var section = new CrashDetailSection(
            new CrashDetailInfo(0, "java.lang.RuntimeException", "com.example.app"),
            MakeService());

        Assert.True(section.IsVisible);
        Assert.Equal("Java 崩溃", section.KindLabel);
        Assert.Equal("java.lang.RuntimeException", section.ExceptionText);
        Assert.Equal("com.example.app", section.PackageText);
    }

    /// <summary>异常类型与包名缺失时显示本地化占位，类别仍显示。</summary>
    [Fact]
    public void UnavailableFieldsUsePlaceholder()
    {
        var section = new CrashDetailSection(new CrashDetailInfo(3, null, " "), MakeService());

        Assert.Equal("Tombstone", section.KindLabel);
        Assert.Equal("不可用", section.ExceptionText);
        Assert.Equal("不可用", section.PackageText);
    }

    /// <summary>非崩溃不产生信息区。</summary>
    [Fact]
    public void NonCrashProducesNoSection()
    {
        var section = new CrashDetailSection(null, MakeService());

        Assert.False(section.IsVisible);
        Assert.Equal("", section.KindLabel);
    }

    /// <summary>语言切换后类别名与标签按新语言刷新。</summary>
    [Fact]
    public void LanguageSwitchRefreshesLabels()
    {
        var localization = MakeService();
        var section = new CrashDetailSection(new CrashDetailInfo(2, "e", "p"), localization);
        var changed = 0;
        section.Changed += () => changed++;
        section.Subscribe();

        localization.SetLanguage(LocalizationService.En, save: false);

        Assert.Equal(1, changed);
        Assert.Equal("ANR", section.KindLabel);
        Assert.Equal("Crash kind", section.KindCaption);
        Assert.Equal("Exception", section.ExceptionCaption);
        Assert.Equal("Package", section.PackageCaption);
        Assert.Equal("Unavailable", new CrashDetailSection(new CrashDetailInfo(2, null, null), localization).ExceptionText);
    }

    /// <summary>关闭窗口退订后不再收到语言变更通知。</summary>
    [Fact]
    public void CloseUnsubscribesLocalization()
    {
        var localization = MakeService();
        var section = new CrashDetailSection(new CrashDetailInfo(0, null, null), localization);
        var changed = 0;
        section.Changed += () => changed++;
        section.Subscribe();

        section.Dispose();
        localization.SetLanguage(LocalizationService.En, save: false);

        Assert.Equal(0, changed);
        // 退订只停止通知；直接取文案仍按当前语言返回
        Assert.Equal("Java crash", section.KindLabel);
    }
}
