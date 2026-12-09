using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Xunit;

namespace Next.Tests;

/// <summary>代理文档外部变更监测豁免（tasks 3.8 / spec next/file-change-reload）。</summary>
public class FileProxyMonitorTests
{
    static MainViewModel Vm(Action onCreated)
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        var loc = new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new FixedSettings(),
            () => "zh-CN");
        return new MainViewModel(loc, createFileMonitor: path =>
        {
            onCreated();
            return new FileChangeMonitor(path);
        });
    }

    [Fact]
    public void ProxyDocumentDoesNotStartMonitor()
    {
        var created = 0;
        var vm = Vm(() => created++);
        try
        {
            vm.SetDescriptorChannelForTest("FileProxy");
            vm.StartFileMonitorIfLocalForTest(@"C:\logs\remote.log");
            Assert.Equal(0, created);
            Assert.Null(vm.FileMonitorForTest);
        }
        finally
        {
            vm.FileMonitorForTest?.Dispose();
        }
    }

    [Fact]
    public void LocalDocumentStartsMonitor()
    {
        var created = 0;
        var vm = Vm(() => created++);
        try
        {
            vm.SetDescriptorChannelForTest("Local");
            vm.StartFileMonitorIfLocalForTest(@"C:\logs\local.log");
            Assert.Equal(1, created);
            Assert.NotNull(vm.FileMonitorForTest);
        }
        finally
        {
            vm.FileMonitorForTest?.Dispose();
        }
    }

    [Fact]
    public void SwitchingToProxyStopsExistingMonitor()
    {
        var created = 0;
        var vm = Vm(() => created++);
        try
        {
            vm.SetDescriptorChannelForTest("Local");
            vm.StartFileMonitorIfLocalForTest(@"C:\logs\local.log");
            Assert.NotNull(vm.FileMonitorForTest);

            vm.SetDescriptorChannelForTest("FileProxy");
            vm.StartFileMonitorIfLocalForTest(@"C:\logs\remote.log");
            Assert.Null(vm.FileMonitorForTest);
            Assert.Equal(1, created);
        }
        finally
        {
            vm.FileMonitorForTest?.Dispose();
        }
    }

    [Fact]
    public void ProxyDocumentStillAllowsManualReload()
    {
        var vm = Vm(() => { });
        vm.SetPathsForTest(null, @"C:\logs\remote.log");
        vm.SetDescriptorChannelForTest("FileProxy");
        Assert.True(vm.CanReloadFile);
    }

    sealed class FixedSettings : ISettingsService
    {
        public string? Lang { get; private set; }
        public void SetLanguage(string langCode) => Lang = langCode;
    }
}
