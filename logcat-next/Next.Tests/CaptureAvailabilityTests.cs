using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 采集期间可用性（tasks 4.3/5.5/6.1/6.3/6.5）：过滤可用、标记与另存为禁用、
/// 打开禁用、清空禁用与最近文件不写入。
/// </summary>
[Collection("app-storage")]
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
    public void CaptureEnablesFilterAndMarkedOnly()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        Assert.True(vm.FilterEnabled);
        Assert.True(vm.TextFilterEnabled);
        Assert.True(vm.MarkedOnlyEnabled);   // 采集期由宿主叠加求交，开关可用（本 change D5）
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
    public void CaptureEnablesMarksAndMarkedOnlyButDisablesSaveAs()
    {
        var vm = MakeViewModel();
        vm.SetPathsForTest(@"C:\tmp\capture.log", null);
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        Assert.True(vm.MarksEnabled);
        Assert.True(vm.MarkedOnlyEnabled);
        Assert.False(vm.CanSaveAs);
        Assert.False(vm.OpenEnabled);
        Assert.False(vm.DeviceSelectionEnabled);
    }

    [Fact]
    public void Capture_Mark_Toggle_Available()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        Assert.True(vm.ToggleMark(3));
        Assert.Equal(1UL, vm.MarkCount);
        Assert.False(vm.ToggleMark(3));
        Assert.Equal(0UL, vm.MarkCount);
    }

    [Fact]
    public void Capture_MarkedOnly_Available()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.True(vm.MarksEnabled);
        Assert.True(vm.MarkedOnlyEnabled);

        vm.SetCaptureStateForTest(CaptureState.Stopping);
        Assert.True(vm.MarksEnabled);
        Assert.True(vm.MarkedOnlyEnabled);   // 仅导出中禁用
    }

    [Fact]
    public void Capture_Mark_Visual_FromBits()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.ToggleMark(3);

        Assert.NotNull(vm.MarkView);
        Assert.True(vm.MarkView!.IsMarked(3, false));
        Assert.False(vm.MarkView.IsMarked(4, false));
    }

    [Fact]
    public async Task Capture_Mark_Navigation_FullView_Only()
    {
        var store = new MarkTestSupport.FakeMarkStore { NextResult = 30 };
        var vm = new MainViewModel(MarkTestSupport.Loc(), _ => new Query());
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100, store);
        vm.SetCaptureStateForTest(CaptureState.Capturing);

        Assert.Equal(30, vm.NavigateMark(forward: true, anchor: 10));

        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);
        Assert.Null(vm.NavigateMark(forward: true, anchor: 10));
        Assert.Equal("过滤视图中不可用", vm.StatusText);
    }

    [Fact]
    public void Capture_Marks_Retained_After_Promote()
    {
        var vm = MakeViewModel();
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.ToggleMark(3);
        vm.ToggleMark(8);
        Assert.Equal(2UL, vm.MarkCount);

        vm.SetCaptureStateForTest(CaptureState.Promoted);
        Assert.Equal(2UL, vm.MarkCount);
        Assert.True(vm.MarkView!.IsMarked(3, false));
        Assert.True(vm.MarkView.IsMarked(8, false));
        Assert.True(vm.MarkedOnlyEnabled);
    }

    sealed class Query : IQueryPageSource, IDisposable
    {
        public ulong RowCount => 1;

        public long? Resolve(long docRow) => 0;

        public Next.Interop.LogcorePage GetPage(long start, int count) =>
            new([new Next.Interop.LogcorePageRow { Ord = 0 }], 0);

        public Next.Interop.LogcorePage GetPageBackward(long end, int count) =>
            Next.Interop.LogcorePage.Empty;

        public void Dispose() { }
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
    public void ClearLog_EnabledWhileCapturing()
    {
        var vm = MakeViewModel();
        vm.SelectedDevice = new AdbDevice("S1", "Pixel", true);
        Assert.True(vm.CanClearLog);

        vm.SetCaptureStateForTest(CaptureState.Capturing);
        Assert.True(vm.CanClearLog);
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
