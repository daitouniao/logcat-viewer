using Next.App.Localization;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 目录时间轴列表面板（dir-timeline tasks 3.2）：清单先现、范围渐进补齐、按起始时间排序、
/// 相对路径平铺、容器展开至 entry、不可读项标注。
/// </summary>
public class DirTimelinePanelTests
{
    [Fact]
    public void ListFirstThenRangesFill()
    {
        var scan = new ScriptedScan();
        var vm = new DirTimelineViewModel(Loc(), "dir", _ => scan);

        // 清单先出现：分类完成即入列，此时只有一条时间范围可用
        scan.Queue(
            FileEvent("a.log", "text"),
            FileEvent("b.log", "text"),
            RangeEvent("a.log", null, "11-14 12:00:01", "11-14 12:00:03", false));
        vm.Opened();
        vm.Tick();

        Assert.Equal(2, vm.Items.Count);
        var first = Row(vm, "a.log");
        Assert.True(first.HasRange);
        Assert.False(Row(vm, "b.log").HasRange);

        // 第二条范围到达后补齐，排序随之更新
        scan.Queue(RangeEvent("b.log", null, "11-14 11:00:00", "11-14 11:00:09", false));
        vm.Tick();

        Assert.True(Row(vm, "b.log").HasRange);
        Assert.Equal("b.log", vm.Items[0].Path);   // 起始时间更早者前置
        Assert.Equal("a.log", vm.Items[1].Path);
    }

    [Fact]
    public void SortByStartPutUnavailableLast()
    {
        var scan = new ScriptedScan();
        var vm = new DirTimelineViewModel(Loc(), "dir", _ => scan);

        scan.Queue(
            FileEvent("z.log", "text"),
            FileEvent("a.log", "text"),
            FileEvent("m.bin", "unsupported"),
            FileEvent("b.log", "text"),
            RangeEvent("z.log", null, "11-14 13:00:00", "11-14 13:00:09", false),
            RangeEvent("a.log", null, "11-14 12:00:01", "11-14 12:00:09", false),
            RangeEvent("b.log", null, "11-14 12:30:00", "11-14 12:30:09", false));
        vm.Opened();
        vm.Tick();

        // 可用者按起始时间升序，不可用者置尾（彼此按相对路径）
        Assert.Equal(
            new[] { "a.log", "b.log", "z.log", "m.bin" },
            vm.Items.Select(r => r.Path).ToArray());
        Assert.False(vm.Items[^1].HasRange);
    }

    [Fact]
    public void FlatListShowsRelativePath()
    {
        var scan = new ScriptedScan();
        var vm = new DirTimelineViewModel(Loc(), "dir", _ => scan);

        scan.Queue(
            FileEvent("sub/deep/a.log", "text"),
            FileEvent("b.log", "text"));
        vm.Opened();
        vm.Tick();

        // 递归结果平铺：无分组行，子目录归属由相对路径表达
        Assert.Equal(2, vm.Items.Count);
        Assert.Contains(vm.Items, r => r.Path == "sub/deep/a.log");
        Assert.Contains(vm.Items, r => r.Path == "b.log");
    }

    [Fact]
    public void ContainerExpandShowsEntries()
    {
        var scan = new ScriptedScan();
        var vm = new DirTimelineViewModel(Loc(), "dir", _ => scan);

        scan.Queue(
            FileEvent("bundle.zip", "zip", "directory",
            [
                new LogcoreEntryInfo("a.log", 120, false, true),
                new LogcoreEntryInfo("sec.enc", 64, true, true),
            ]),
            RangeEvent("bundle.zip", "a.log", "11-14 12:00:01", "11-14 12:00:09", false),
            RangeEvent("bundle.zip", "sec.enc", null, null, false),
            RangeEvent("bundle.zip", null, "11-14 12:00:01", "11-14 12:00:09", true));
        vm.Opened();
        vm.Tick();

        var row = Row(vm, "bundle.zip");
        Assert.True(row.IsContainer);
        row.IsExpanded = true;

        Assert.Equal(2, row.EntryRows.Count);
        Assert.Equal("11-14 12:00:01 – 11-14 12:00:09", row.EntryRows[0].RangeText);
        // 加密 entry 时间不可用（spec「容器展开至 entry」）
        Assert.False(row.EntryRows[1].HasRange);
        Assert.True(row.EntryRows[1].Encrypted);
        // 容器行取 core 上报的聚合范围
        Assert.True(row.HasRange);
        Assert.Equal("11-14 12:00:01 – 11-14 12:00:09", row.RangeText);
    }

    [Fact]
    public void UnreadableSubdirAnnotated()
    {
        var scan = new ScriptedScan();
        var vm = new DirTimelineViewModel(Loc(), "dir", _ => scan);

        scan.Queue(
            FileEvent("a.log", "text"),
            RangeEvent("a.log", null, "11-14 12:00:01", "11-14 12:00:09", false),
            ItemErrorEvent("sub", LogcoreErrorCodes.IoError),
            ItemErrorEvent("bundle.7z.001", LogcoreErrorCodes.SplitArchive));
        vm.Opened();
        vm.Tick();

        // 错误项可辨识标注，原因按错误码区分；其余文件不受影响
        Assert.Equal(2, vm.Errors.Count);
        Assert.Equal("sub", vm.Errors[0].Target);
        Assert.Equal("不可读，已跳过", vm.Errors[0].ReasonText);
        Assert.Equal("bundle.7z.001", vm.Errors[1].Target);
        Assert.Equal("分卷压缩不受支持，已跳过", vm.Errors[1].ReasonText);
        Assert.Single(vm.Items);
        Assert.True(Row(vm, "a.log").HasRange);
    }

    static DirTimelineRow Row(DirTimelineViewModel vm, string path) =>
        vm.Items.Single(r => r.Path == path);

    static LogcoreDirEvent FileEvent(
        string path,
        string category,
        string? listing = null,
        IReadOnlyList<LogcoreEntryInfo>? entries = null) => new()
        {
            Type = "file",
            Path = path,
            Size = 1024,
            Category = category,
            Listing = listing,
            Entries = entries ?? [],
        };

    static LogcoreDirEvent RangeEvent(string path, string? entry, string? first, string? last, bool aggregate) => new()
    {
        Type = "range",
        Path = path,
        Entry = entry,
        First = first,
        Last = last,
        Aggregate = aggregate,
    };

    static LogcoreDirEvent ItemErrorEvent(string path, int code) => new()
    {
        Type = "itemError",
        Path = path,
        Code = code,
    };

    static LocalizationService Loc()
    {
        var zh = new Dictionary<string, string>
        {
            ["DirTimeline.WindowTitle"] = "目录时间轴",
            ["DirTimeline.Directory"] = "目录",
            ["DirTimeline.Scanning"] = "正在扫描…",
            ["DirTimeline.EmptyHint"] = "扫描进行中",
            ["DirTimeline.Unsupported"] = "引擎不支持目录扫描",
            ["DirTimeline.RangeUnavailable"] = "时间不可用",
            ["DirTimeline.ErrorUnreadable"] = "不可读，已跳过",
            ["DirTimeline.ErrorSplitArchive"] = "分卷压缩不受支持，已跳过",
        };
        return new LocalizationService(zh, zh, new NullSettings(), () => "zh-CN");
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    /// <summary>按脚本分批投递事件的假扫描：让「渐进补齐」与排序断言可复现。</summary>
    sealed class ScriptedScan : IDirScanSession
    {
        readonly List<LogcoreDirEvent> _pending = [];

        public void Queue(params LogcoreDirEvent[] events) => _pending.AddRange(events);

        public IReadOnlyList<LogcoreDirEvent> PollEvents()
        {
            var batch = _pending.ToArray();
            _pending.Clear();
            return batch;
        }

        public void Cancel() { }

        public void Dispose() { }
    }
}
