using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 跳转到时间（dir-timeline tasks 5.1）：定位首个 ≥ 时刻的行、两行之间取后一行、
/// 超范围钳制首/末行；时间不可用仅打开；直接打开不跳转。
/// </summary>
public class JumpToTimeTests
{
    // ── 时间 → 行定位（DirTimeLocator，jump-to-hit 分页定位链路的换算端）──

    [Fact]
    public void LocatesSelectedMoment()
    {
        var fetcher = Fetcher(
            "11-14 12:00:01.000",
            "11-14 12:00:05.000",
            "11-14 12:00:09.000");

        Assert.Equal(1, DirTimeLocator.LocateRow(fetcher, 3, "11-14 12:00:05"));
    }

    [Fact]
    public void ClampsBeyondRange()
    {
        var fetcher = Fetcher(
            "11-14 12:00:01.000",
            "11-14 12:00:09.000");

        // 早于首条 → 首行；晚于末条 → 末行
        Assert.Equal(0, DirTimeLocator.LocateRow(fetcher, 2, "11-14 11:00:00"));
        Assert.Equal(1, DirTimeLocator.LocateRow(fetcher, 2, "11-14 13:00:00"));
    }

    [Fact]
    public void BetweenRowsPicksLater()
    {
        var fetcher = Fetcher(
            "11-14 12:00:01.000",
            "11-14 12:00:05.000",
            "11-14 12:00:09.000");

        // 目标落在 01 与 05 之间 → 取后一行（首个 ≥ 时刻的行）
        Assert.Equal(1, DirTimeLocator.LocateRow(fetcher, 3, "11-14 12:00:03"));
    }

    [Fact]
    public void UnparsableTargetDoesNotJump()
    {
        var fetcher = Fetcher("11-14 12:00:01.000");
        Assert.Null(DirTimeLocator.LocateRow(fetcher, 1, "not a time"));
        Assert.Null(DirTimeLocator.LocateRow(fetcher, 1, null));
        Assert.Null(DirTimeLocator.LocateRow(fetcher, 0, "11-14 12:00:01"));
    }

    // ── 打开请求契约（时间不可用仅打开；直接打开不跳转）──

    [Fact]
    public void UnavailableTimeOpensOnly()
    {
        var vm = Panel(scan => scan.Queue(FileEvent("no-time.log", "text"), RangeEvent("no-time.log", null, null, null)));
        var row = vm.Items.Single(r => r.Path == "no-time.log");
        var opens = Record(vm);

        vm.OpenRowAt(row, atStart: true);

        // 时间不可用：仅打开（不带时刻），宿主不得跳转
        var (path, entry, jump) = opens.Single();
        Assert.EndsWith("no-time.log", path);
        Assert.Null(entry);
        Assert.Null(jump);
    }

    [Fact]
    public void DirectOpenNoJump()
    {
        var vm = Panel(scan => scan.Queue(
            FileEvent("a.log", "text"),
            RangeEvent("a.log", null, "11-14 12:00:01", "11-14 12:00:09")));
        var row = vm.Items.Single(r => r.Path == "a.log");
        var opens = Record(vm);

        vm.OpenRow(row);

        var (path, entry, jump) = opens.Single();
        Assert.Null(jump);   // 直接打开：不执行任何跳转
        Assert.Null(entry);

        // 按时刻打开（面板展示的时刻）：携带时刻
        vm.OpenRowAt(row, atStart: true);
        Assert.Equal("11-14 12:00:01", opens[^1].JumpTime);
    }

    static List<(string Path, string? Entry, string? JumpTime)> Record(DirTimelineViewModel vm)
    {
        var opens = new List<(string, string?, string?)>();
        vm.OpenRequested += (path, entry, jump) => opens.Add((path, entry, jump));
        return opens;
    }

    static DirTimelineViewModel Panel(Action<ScriptedScan> script)
    {
        var scan = new ScriptedScan();
        script(scan);
        var zh = new Dictionary<string, string>
        {
            ["DirTimeline.WindowTitle"] = "T",
            ["DirTimeline.Directory"] = "D",
            ["DirTimeline.Scanning"] = "S",
            ["DirTimeline.EmptyHint"] = "E",
            ["DirTimeline.Unsupported"] = "U",
        };
        var vm = new DirTimelineViewModel(
            new LocalizationService(zh, zh, new NullSettings(), () => "zh-CN"),
            Path.Combine(Path.GetTempPath(), "dir-open"),
            _ => scan);
        vm.Opened();
        vm.Tick();
        return vm;
    }

    static LogcoreDirEvent FileEvent(string path, string category) => new()
    {
        Type = "file",
        Path = path,
        Size = 64,
        Category = category,
    };

    static LogcoreDirEvent RangeEvent(string path, string? entry, string? first, string? last) => new()
    {
        Type = "range",
        Path = path,
        Entry = entry,
        First = first,
        Last = last,
    };

    static IPageFetcher Fetcher(params string[] times) => new FakeFetcher(times);

    sealed class FakeFetcher(string[] times) : IPageFetcher
    {
        public LogcorePageRow[] GetPage(long start, int count)
        {
            var rows = new List<LogcorePageRow>();
            for (var i = start; i < Math.Min(start + count, times.Length); i++)
            {
                rows.Add(new LogcorePageRow { Ord = (uint)i, Time = times[i] });
            }
            return rows.ToArray();
        }
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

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
