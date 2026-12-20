using Avalonia.Threading;
using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 打开流程等待启动维护（tasks 4.2，design D4/D8）：维护未完成则装载停在等待点，
/// 维护已完成则不产生额外等待。
/// </summary>
[Collection("app-storage")]
public class MainViewModelLifecycleTests
{
    [Fact]
    public async Task LoadWaitsForMaintenanceBeforePlan()
    {
        using var scope = new TempScope();
        var gate = new ManualResetEventSlim(false);
        var lifecycle = new AppLifecycle(
            _ =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                return new MaintainResult("Ok", 0, 0, 0, 0, 0, 0, 0);
            },
            () => { },
            (_, _, _) => { });
        lifecycle.Start("{}");

        var vm = new MainViewModel(MakeLocalization(), lifecycle: lifecycle);
        var load = vm.LoadFileAsync(WriteEmptyLog(scope.Root));

        // 维护未结束：装载停在等待点，界面状态未进入装载，源获取尚未开始
        await PumpFor(TimeSpan.FromMilliseconds(200));
        Assert.False(load.IsCompleted);
        Assert.Null(vm.Provider);
        Assert.Equal("READY", vm.StatusText);

        gate.Set();
        await PumpUntil(load, TimeSpan.FromSeconds(10));

        Assert.True(load.IsCompletedSuccessfully);
        Assert.Null(vm.Provider);
        Assert.StartsWith("EMPTY", vm.StatusText);
        Assert.Contains("UTF-8", vm.StatusText);   // 状态栏编码段随装载回执（design D7）
    }

    [Fact]
    public async Task LoadNotDelayedAfterMaintenance()
    {
        using var scope = new TempScope();
        var lifecycle = new AppLifecycle(
            _ => new MaintainResult("Ok", 0, 0, 0, 0, 0, 0, 0),
            () => { },
            (_, _, _) => { });
        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();

        var vm = new MainViewModel(MakeLocalization(), lifecycle: lifecycle);
        var load = vm.LoadFileAsync(WriteEmptyLog(scope.Root));

        await PumpUntil(load, TimeSpan.FromSeconds(10));

        Assert.True(load.IsCompletedSuccessfully);
        Assert.StartsWith("EMPTY", vm.StatusText);
        Assert.Contains("UTF-8", vm.StatusText);   // 状态栏编码段随装载回执（design D7）
    }

    static LocalizationService MakeLocalization()
    {
        var zh = new Dictionary<string, string>
        {
            ["Status.Ready"] = "READY",
            ["Status.Loading"] = "LOADING {0}",
            ["Status.Empty"] = "EMPTY",
            ["Status.Loaded"] = "LOADED {0}",
            ["Encoding.Utf8"] = "UTF-8",
            ["Error.LogcoreMissing"] = "MISSING {0}",
            ["Error.LoadFailed"] = "LOADFAILED {0} {1}",
            ["Error.OpenFailed"] = "OPENFAILED {0}",
        };
        return new LocalizationService(zh, zh, new NullSettings(), () => "zh-CN");
    }

    static string WriteEmptyLog(string root)
    {
        var path = Path.Combine(root, $"empty-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, string.Empty);
        return path;
    }

    static async Task PumpFor(TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            await Task.Delay(20);
        }
    }

    static async Task PumpUntil(Task task, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs(null);
            await Task.Delay(20);
        }
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    /// <summary>每例独立持久化根，并装配 AppStorage（装载流程读取 Roots/Settings）。</summary>
    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-lifecycle-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
