using Xunit;
using Next.App.Localization;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 解码警告呈现（本 change 任务 4.2）：装载完成文案后按已知码追加计数提示、无警告不提示、
/// 未知码忽略、语言切换随状态栏重建（键存快照不存译文）。
/// </summary>
public class DecodeWarningsViewTests
{
    static readonly Dictionary<string, string> Zh = new()
    {
        ["Status.Ready"] = "就绪",
        ["Status.Loaded"] = "已加载 {0:N0} 行",
        ["Status.Empty"] = "文件为空",
        ["Warn.DltRecordSkipped"] = "已跳过 {0:N0} 条无法解码的损坏记录",
        ["Warn.DltTruncated"] = "{0:N0} 条记录被截断",
    };

    static readonly Dictionary<string, string> En = new()
    {
        ["Status.Ready"] = "Ready",
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.Empty"] = "File is empty",
        ["Warn.DltRecordSkipped"] = "Skipped {0:N0} undecodable damaged record(s)",
        ["Warn.DltTruncated"] = "{0:N0} record(s) truncated",
    };

    static LocalizationService MakeLoc()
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
    public void LoadedWithWarningsAppendsCounts()
    {
        var vm = new MainViewModel(MakeLoc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 42 }, 42);
        vm.SetDecodeWarningsForTest(new LogcoreWarning("DLT_RECORD_SKIPPED", 3));

        Assert.Contains("已加载 42 行", vm.StatusText);
        Assert.Contains("已跳过 3 条无法解码的损坏记录", vm.StatusText);
    }

    [Fact]
    public void MultipleWarningKindsAreListedSeparately()
    {
        var vm = new MainViewModel(MakeLoc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10);
        vm.SetDecodeWarningsForTest(
            new LogcoreWarning("DLT_RECORD_SKIPPED", 2),
            new LogcoreWarning("DLT_TRUNCATED", 1));

        Assert.Contains("已跳过 2 条无法解码的损坏记录", vm.StatusText);
        Assert.Contains("1 条记录被截断", vm.StatusText);
    }

    [Fact]
    public void NoWarningsKeepsPlainLoadedText()
    {
        var vm = new MainViewModel(MakeLoc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10);

        Assert.Equal("已加载 10 行", vm.StatusText);
    }

    [Fact]
    public void UnknownWarningCodeIsIgnored()
    {
        var vm = new MainViewModel(MakeLoc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10);
        vm.SetDecodeWarningsForTest(new LogcoreWarning("SOME_FUTURE_CODE", 7));

        Assert.Equal("已加载 10 行", vm.StatusText);
    }

    /// <summary>
    /// 细分跳过码（DLT_SKIP_* 只追加族，dlt-decode-diagnostics）按未知码回退：
    /// 不阻塞呈现；用户可见计数由聚合码承载，细分码不重复展示。
    /// </summary>
    [Fact]
    public void FineGrainedSkipCodeIsIgnoredGracefully()
    {
        var vm = new MainViewModel(MakeLoc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10);
        vm.SetDecodeWarningsForTest(
            new LogcoreWarning("DLT_RECORD_SKIPPED", 2),
            new LogcoreWarning("DLT_SKIP_PARAM_TYLE", 2));

        Assert.Contains("已跳过 2 条无法解码的损坏记录", vm.StatusText);
        Assert.DoesNotContain("DLT_SKIP", vm.StatusText);
    }

    /// <summary>警告与错误不互相覆盖：后续错误提示按既有通道呈现，警告段只挂在装载完成文案。</summary>
    [Fact]
    public void LaterErrorReplacesWarningText()
    {
        var vm = new MainViewModel(MakeLoc());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 10 }, 10);
        vm.SetDecodeWarningsForTest(new LogcoreWarning("DLT_RECORD_SKIPPED", 2));
        vm.ShowOpenDisabledWhileCapturing();

        Assert.DoesNotContain("损坏记录", vm.StatusText);
    }

    /// <summary>警告提示按当前语言重建（键存快照，切换后随 StatusText 重建）。</summary>
    [Fact]
    public void WarningTextFollowsLanguageSwitch()
    {
        var loc = MakeLoc();
        var vm = new MainViewModel(loc);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 5 }, 5);
        vm.SetDecodeWarningsForTest(new LogcoreWarning("DLT_RECORD_SKIPPED", 2));

        loc.SetLanguage("en", save: false);
        vm.RefreshStatusOnLanguageChanged();

        Assert.Contains("Loaded 5 rows", vm.StatusText);
        Assert.Contains("Skipped 2 undecodable damaged record(s)", vm.StatusText);
    }
}
