using System.Text.RegularExpressions;
using Next.App;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;
using Next.App.Localization;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// i18n 泄漏修正（change next-i18n-leak-fix）：新键双语在位、装载失败码映射、
/// catch-all 通道不透传异常消息、导出原因键化、查询句柄不可用专属文案。
/// 双语各「生成 + 断言」一遍（AGENTS §一.4 口径）。
/// </summary>
public class I18nLeakFixTests
{
    static (IReadOnlyDictionary<string, string> Zh, IReadOnlyDictionary<string, string> En) RealStrings()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        return (
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"));
    }

    static MainViewModel Vm(LocalizationService loc, Func<string, ICaptureSession>? openCaptureSession = null) =>
        new(loc, openCaptureSession: openCaptureSession);

    static LocalizationService RealLoc(string lang)
    {
        var (zh, en) = RealStrings();
        var loc = new LocalizationService(zh, en, new NullSettings(), () => "zh-CN");
        loc.Initialize(new NextSettings());
        loc.SetLanguage(lang, save: false);
        return loc;
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;
        public void SetLanguage(string langCode) { }
    }

    // ── 双语键在位 ──

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en")]
    public void LeakFixKeysExistInBothLanguages(string lang)
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh);
        string[] keys =
        [
            "Status.CaptureSessionUnavailable", "Status.CaptureFailedGeneric", "Status.CaptureStopFailed",
            "Export.NoSourceLoaded", "Export.Reason.IncompleteFetch", "Stats.QueryHandleUnsupported",
            "Error.Load.NotFound", "Error.Load.UnsupportedFormat", "Error.Load.IoError",
            "Error.Load.ProxyNotConnected", "Error.Load.ProxyLaunchFailed", "Error.Load.ProxyLaunchTimeout",
            "Error.Load.ProxyDisconnect", "Error.Load.ProxyProtocolMismatch",
        ];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
        }
        var loc = RealLoc(lang);
        foreach (var key in keys)
        {
            Assert.NotEqual(key, loc[key]); // 缺译会回退键本身，等值即失败
        }
    }

    [Fact]
    public void LoadFailedGenericTemplateHasNoPlaceholders()
    {
        var (zh, en) = RealStrings();
        Assert.DoesNotContain("{", zh["Error.LoadFailed"]);
        Assert.DoesNotContain("{", en["Error.LoadFailed"]);
    }

    // ── 装载失败码映射 ──

    [Theory]
    [InlineData(LogcoreErrorCodes.NotFound, "Error.Load.NotFound")]
    [InlineData(LogcoreErrorCodes.UnsupportedFormat, "Error.Load.UnsupportedFormat")]
    [InlineData(LogcoreErrorCodes.IoError, "Error.Load.IoError")]
    [InlineData(LogcoreErrorCodes.ProxyNotConnected, "Error.Load.ProxyNotConnected")]
    [InlineData(LogcoreErrorCodes.ProxyLaunchFailed, "Error.Load.ProxyLaunchFailed")]
    [InlineData(LogcoreErrorCodes.ProxyLaunchTimeout, "Error.Load.ProxyLaunchTimeout")]
    [InlineData(LogcoreErrorCodes.ProxyDisconnect, "Error.Load.ProxyDisconnect")]
    [InlineData(LogcoreErrorCodes.ProxyProtocolMismatch, "Error.Load.ProxyProtocolMismatch")]
    [InlineData(LogcoreErrorCodes.InvalidArg, "Error.LoadFailed")]
    [InlineData(LogcoreErrorCodes.Panic, "Error.LoadFailed")]
    public void LoadFailureMapsKnownCodes(int code, string expected) =>
        Assert.Equal(expected, MainViewModel.LoadFailureStatusKey(code));

    [Theory]
    [InlineData(LogcoreErrorCodes.ProxyNotConnected, true)]
    [InlineData(LogcoreErrorCodes.ProxyLaunchFailed, true)]
    [InlineData(LogcoreErrorCodes.ProxyLaunchTimeout, true)]
    [InlineData(LogcoreErrorCodes.ProxyDisconnect, true)]
    [InlineData(LogcoreErrorCodes.ProxyProtocolMismatch, true)]
    [InlineData(LogcoreErrorCodes.NotFound, false)]
    [InlineData(LogcoreErrorCodes.IoError, false)]
    public void ProxyFailureCodesClassified(int code, bool expected) =>
        Assert.Equal(expected, MainViewModel.IsProxyFailureCode(code));

    // ── 组件缺失：呈现面只带探测路径 ──

    [Fact]
    public void LogcoreUnavailableCarriesProbePathAndReason()
    {
        var ex = new LogcoreUnavailableException("找不到 logcore 原生库：a.dll", "a.dll", LogcoreMissingReason.NotFound);
        Assert.Equal("a.dll", ex.ProbePath);
        Assert.Equal(LogcoreMissingReason.NotFound, ex.Reason);
    }

    // ── 查询句柄不可用：导出与统计的专属文案 ──

    [Fact]
    public async Task ExportWithoutSource_ShowsDedicatedMessage_NotRawException()
    {
        var vm = Vm(RealLoc("zh-CN"));
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 10, new MarkTestSupport.FakeMarkStore());
        vm.ToggleMark(3); // 打开导出门控

        await vm.ExportMarkedAsync(null!);

        Assert.Equal(RealLoc("zh-CN")["Export.NoSourceLoaded"], vm.StatusText);
        Assert.DoesNotContain("no log source loaded", vm.StatusText);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en")]
    public async Task ExportWithoutSource_LocalizedInBothLanguages(string lang)
    {
        var loc = RealLoc(lang);
        var vm = Vm(loc);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 10, new MarkTestSupport.FakeMarkStore());
        vm.ToggleMark(3);

        await vm.ExportMarkedAsync(null!);

        Assert.Equal(loc["Export.NoSourceLoaded"], vm.StatusText);
    }

    // ── 采集启动 catch-all：未知异常走通用文案，消息进日志不进状态栏 ──

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en")]
    public async Task CaptureStartUnknownFailure_ShowsGenericMessage(string lang)
    {
        var loc = RealLoc(lang);
        var vm = Vm(loc, _ => throw new InvalidOperationException("采集已在进行中"));
        vm.SelectedDevice = new AdbDevice("serial-1", "Device 1", true);

        await vm.StartCaptureAsync();

        Assert.Equal(loc["Status.CaptureFailedGeneric"], vm.StatusText);
        Assert.DoesNotContain("采集已在进行中", vm.StatusText); // 原始消息不直达状态栏
        Assert.DoesNotContain("InvalidOperationException", vm.StatusText);
    }

    // ── 导出失败原因键化 ──

    [Fact]
    public void IncompleteFetchReasonKeyIsExposed()
    {
        var (zh, en) = RealStrings();
        Assert.False(string.IsNullOrWhiteSpace(zh["Export.Reason.IncompleteFetch"]));
        Assert.False(string.IsNullOrWhiteSpace(en["Export.Reason.IncompleteFetch"]));
        // 原因是模板片段：不带占位符
        Assert.DoesNotContain("{", zh["Export.Reason.IncompleteFetch"]);
        Assert.DoesNotContain("{", en["Export.Reason.IncompleteFetch"]);
    }

    [Fact]
    public void IncompleteFetchFailsWithReasonKey()
    {
        // 行区间取行不完整：探针源返回行数不足，整体失败并携带原因键（不再携带中文文案）
        var result = RunIncompleteFetch();
        Assert.Equal(RowExportOutcome.Failed, result.Outcome);
        Assert.Equal(ExportReasonKeys.IncompleteFetch, result.ReasonKey);
        Assert.DoesNotContain("取数失败", result.ReasonKey);
    }

    static RowExportResult RunIncompleteFetch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "i18n-leak-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exporter = new RowSetExporter(new FileExportGateway());
            return exporter.ExportAsync(
                [new ExportRowRange(0, 3)],
                new ShortSource(),
                Path.Combine(dir, "out.log"),
                onProgress: null).GetAwaiter().GetResult();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    /// <summary>请求 3 行只给 1 行的探针源：触发取数不完整。</summary>
    sealed class ShortSource : IExportRowSource
    {
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) =>
            Task.FromResult<LogcorePageRow[]?>(count > 1 ? [new LogcorePageRow { Ord = (uint)start }] : null);
    }
}
