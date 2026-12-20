using Xunit;
using Next.App.Localization;
using Next.App.Storage;
using Next.App.ViewModels;

namespace Next.Tests;

/// <summary>
/// 存储降级明示（tasks 2.2，spec next/app-storage 根路径与降级的明示）：
/// 仅会话内降级时状态栏明示被置位、文案含本地化类别与原因摘要；正常持久化时槽位隐藏。
/// 双语各生成断言一遍；AppStorage 为静态装配，用例自行 Initialize 并在收尾复位。
/// </summary>
[Collection("app-storage")]
public class StorageNoticeTests : IDisposable
{
    static readonly Dictionary<string, string> Zh = new()
    {
        ["Storage.SessionOnlyNotice"] = "应用所在目录不可写，本次运行为会话内模式（{0}）",
        ["Storage.FallbackReason.Unauthorized"] = "权限拒绝",
        ["Storage.FallbackReason.IoError"] = "写入失败",
        ["Storage.FallbackReason.Other"] = "探测失败",
    };

    static readonly Dictionary<string, string> En = new()
    {
        ["Storage.SessionOnlyNotice"] = "App directory is not writable; running in session-only mode ({0})",
        ["Storage.FallbackReason.Unauthorized"] = "access denied",
        ["Storage.FallbackReason.IoError"] = "write failed",
        ["Storage.FallbackReason.Other"] = "probe failed",
    };

    readonly string _root = Path.Combine(Path.GetTempPath(), $"next-notice-{Guid.NewGuid():N}");

    public StorageNoticeTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            // 复位静态降级态，防污染同进程内其他用例（未装配过则跳过）
            AppStorage.Initialize(AppStorage.Roots, AppStorage.Settings, null);
        }
        catch (InvalidOperationException)
        {
        }
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    MainViewModel InitializeWith(DirectoryProbeResult? fallback, string lang = "zh-CN")
    {
        var roots = new StorageRoots(_root, Path.Combine(_root, "temp"));
        AppStorage.Initialize(roots, NextSettingsService.Create(roots), fallback);
        var loc = new LocalizationService(Zh, En, new NullSettings(), () => lang);
        loc.Initialize(new NextSettings());
        var vm = new MainViewModel(loc);
        Vm = vm;
        Loc = loc;
        return vm;
    }

    MainViewModel? Vm { get; set; }

    LocalizationService? Loc { get; set; }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    [Fact]
    public void HiddenWhenPersistenceNormal()
    {
        var vm = InitializeWith(null);

        Assert.False(vm.HasStorageNotice);
        Assert.Null(vm.StorageNoticeText);
    }

    [Fact]
    public void NoticeShowsLocalizedCategoryAndDetail()
    {
        var vm = InitializeWith(DirectoryProbeResult.Fail(DirectoryProbeFailure.Unauthorized, "denied by acl"));

        Assert.True(vm.HasStorageNotice);
        Assert.Equal("应用所在目录不可写，本次运行为会话内模式（权限拒绝（denied by acl））", vm.StorageNoticeText);
    }

    [Fact]
    public void NoticeCategoriesAreDistinguishable()
    {
        var vm = InitializeWith(DirectoryProbeResult.Fail(DirectoryProbeFailure.IoError, "disk full"));

        Assert.Contains("写入失败", vm.StorageNoticeText);
        Assert.Contains("disk full", vm.StorageNoticeText);
        Assert.DoesNotContain("权限拒绝", vm.StorageNoticeText);

        vm = InitializeWith(DirectoryProbeResult.Fail(DirectoryProbeFailure.Other, "weird"));

        Assert.Contains("探测失败", vm.StorageNoticeText);
        Assert.DoesNotContain("写入失败", vm.StorageNoticeText);
    }

    [Fact]
    public void NoticeOmitsDetailWhenAbsent()
    {
        var vm = InitializeWith(DirectoryProbeResult.Fail(DirectoryProbeFailure.Unauthorized, null));

        Assert.Equal("应用所在目录不可写，本次运行为会话内模式（权限拒绝）", vm.StorageNoticeText);
    }

    [Fact]
    public void NoticeRebuildsOnLanguageSwitch()
    {
        var vm = InitializeWith(DirectoryProbeResult.Fail(DirectoryProbeFailure.IoError, "io"), lang: "zh-CN");

        Assert.Contains("写入失败", vm.StorageNoticeText);

        Loc!.SetLanguage(LocalizationService.En, save: false);
        vm.RefreshStatusOnLanguageChanged();

        Assert.StartsWith("App directory is not writable", vm.StorageNoticeText);
        Assert.Contains("write failed", vm.StorageNoticeText);
    }
}
