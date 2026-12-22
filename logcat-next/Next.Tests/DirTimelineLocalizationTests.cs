using Next.App.Localization;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 目录时间轴面板文案（dir-timeline tasks 3.3）：中文 / 英文各生成并断言一遍，
/// 面板字符串必须全部取自语言目录，退回硬编码中文即失败。
/// </summary>
public class DirTimelineLocalizationTests
{
    [Fact]
    public void PanelStrings_Zh()
    {
        var service = MakeService();
        LangScope.InZh(service, () =>
        {
            var vm = Panel(service);

            Assert.Equal("目录时间轴", vm.WindowTitle);
            Assert.Equal("目录", vm.DirectoryCaption);
            Assert.Equal("正在扫描…", vm.ScanningText);
            Assert.Equal("时间不可用", vm.RangeUnavailableText);
            Assert.Equal("不可读，已跳过", vm.Errors[0].ReasonText);
            Assert.Equal("分卷压缩不受支持，已跳过", vm.Errors[1].ReasonText);
            Assert.Equal("目录时间轴…", service["Menu.DirTimeline"]);
        });
    }

    [Fact]
    public void PanelStrings_En()
    {
        var service = MakeService();
        LangScope.InEn(service, () =>
        {
            var vm = Panel(service);

            Assert.Equal("Directory Timeline", vm.WindowTitle);
            Assert.Equal("Directory", vm.DirectoryCaption);
            Assert.Equal("Scanning…", vm.ScanningText);
            Assert.Equal("Time unavailable", vm.RangeUnavailableText);
            Assert.Equal("Unreadable, skipped", vm.Errors[0].ReasonText);
            Assert.Equal("Split archive not supported, skipped", vm.Errors[1].ReasonText);
            Assert.Equal("Directory Timeline…", service["Menu.DirTimeline"]);
        });
    }

    /// <summary>面板（含错误区原因）就用各自语言生成：错误项经脚本化扫描投递。</summary>
    static DirTimelineViewModel Panel(LocalizationService service)
    {
        var vm = new DirTimelineViewModel(service, "dir", _ => new ErrorScan());
        vm.Opened();
        vm.Tick();
        return vm;
    }

    static LocalizationService MakeService() => new(
        LocalizationService.LoadStrings(AppContext.BaseDirectory, "Strings.zh-CN.json"),
        LocalizationService.LoadStrings(AppContext.BaseDirectory, "Strings.en.json"),
        new FakeSettings(),
        () => LocalizationService.ZhCn);

    sealed class FakeSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    /// <summary>只投一类错误事件（不可读子目录 + 分卷拒收），供原因文案断言。</summary>
    sealed class ErrorScan : IDirScanSession
    {
        bool _polled;

        public IReadOnlyList<LogcoreDirEvent> PollEvents()
        {
            if (_polled)
            {
                return [];
            }
            _polled = true;
            return
            [
                new LogcoreDirEvent { Type = "itemError", Path = "sub", Code = LogcoreErrorCodes.IoError },
                new LogcoreDirEvent { Type = "itemError", Path = "bundle.7z.001", Code = LogcoreErrorCodes.SplitArchive },
            ];
        }

        public void Cancel() { }

        public void Dispose() { }
    }
}
