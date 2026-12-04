using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 采集期间可用性（tasks 4.3/5.5/6.1/6.3/6.5）：过滤可用、标记与另存为禁用、
/// 打开禁用、清空禁用与最近文件不写入。
/// </summary>
public class CaptureAvailabilityTests
{
    static MainViewModel MakeViewModel()
    {
        var vm = new MainViewModel(MarkTestSupport.Loc());
        vm.AttachDocumentForTest(
            new MarkTestSupport.StubView { TotalRows = 100 }, 100, new MarkTestSupport.FakeMarkStore());
        return vm;
    }

    [Fact]
    public void CaptureEnablesFilterButNotMarkedOnly()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        Assert.True(vm.FilterEnabled);
        Assert.True(vm.TextFilterEnabled);
        Assert.False(vm.MarkedOnlyEnabled);
        Assert.True(vm.HasRows);
    }

    [Fact]
    public void PromotedRestoresFilter()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.SetCaptureStateForTest(CaptureState.Promoted);

        Assert.True(vm.FilterEnabled);
        Assert.True(vm.TextFilterEnabled);
    }

    [Fact]
    public void CaptureDisablesMarksAndSaveAs()
    {
        var vm = MakeViewModel();
        vm.SetPathsForTest(@"C:\tmp\capture.log", null);
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        Assert.False(vm.MarksEnabled);
        Assert.False(vm.MarkedOnlyEnabled);
        Assert.False(vm.CanSaveAs);
        Assert.False(vm.OpenEnabled);
        Assert.False(vm.DeviceSelectionEnabled);
    }

    [Fact]
    public void PromotedRestoresMarksAndSaveAs()
    {
        var vm = MakeViewModel();
        vm.SetPathsForTest(@"C:\tmp\capture.log", null);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.SetCaptureStateForTest(CaptureState.Promoted);

        Assert.True(vm.MarksEnabled);
        Assert.True(vm.MarkedOnlyEnabled);
        Assert.True(vm.CanSaveAs);
        Assert.True(vm.OpenEnabled);
    }

    [Fact]
    public void ClearLog_DisabledWhileCapturing()
    {
        var vm = MakeViewModel();
        vm.SelectedDevice = new AdbDevice("S1", "Pixel", true);
        Assert.True(vm.CanClearLog);

        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.False(vm.CanClearLog);
        Assert.False(vm.CanStartCapture);
        Assert.True(vm.CanStopCapture);
    }

    [Fact]
    public async Task OpenDisabledWhileCapturing()
    {
        using var scope = new TempScope();
        var path = Path.Combine(scope.Root, "a.log");
        await File.WriteAllTextAsync(path, "11-24 10:00:00.000  1  1 DTag : message");
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        await vm.LoadFileAsync(path);

        Assert.True(AppStorage.Settings.RecentFiles.Count == 0, "采集期间不打开文件，也不写最近文件");
        Assert.Equal(CaptureState.Capturing, vm.CaptureState);
    }

    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-cap-avail-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); }
            catch (IOException) { }
        }
    }
}
