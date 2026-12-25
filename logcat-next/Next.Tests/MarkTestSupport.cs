using Next.App.Localization;
using Next.App.Storage;
using Next.Interop;

namespace Next.Tests;

/// <summary>标记相关测试共用夹具：本地化字典、假标记源、假视图供给。</summary>
internal static class MarkTestSupport
{
    static readonly Dictionary<string, string> Zh = new()
    {
        ["Status.Loaded"] = "已加载 {0:N0} 行",
        ["Status.FilterNoHits"] = "当前过滤无命中",
        ["Status.MarkedOnlyNoMarks"] = "当前源没有标记行",
        ["Status.Copied"] = "已复制 {0:N0} 行",
        ["Filter.MarkedOnly"] = "仅看标记 ({0:N0})",
        ["Filter.MarkedOnlyShort"] = "[{0:N0}]",
        ["Mark.Marked"] = "已标记第 {0:N0} 行",
        ["Mark.Unmarked"] = "已取消标记第 {0:N0} 行",
        ["Mark.TargetNotReady"] = "该行暂不可标记",
        ["Mark.NoNext"] = "没有更多标记",
        ["Mark.NoPrev"] = "没有更早的标记",
        ["Mark.NavDisabledInFilter"] = "过滤视图中不可用",
        ["Mark.Failed"] = "标记失败",
        ["Mark.Cleared"] = "已清除全部标记",
        ["Export.SaveAsTitle"] = "导出",
        ["Export.FileTypeLog"] = "日志文件 (*.log *.txt)",
        ["Export.Progress"] = "正在导出 {0:N0} / {1:N0} 行",
        ["Export.Completed"] = "已导出 {0:N0} 行 → {1}",
        ["Export.CompletedWithWarnings"] = "已导出 {0:N0} 行 → {1}（{2} 条警告）",
        ["Export.Cancelled"] = "已取消导出（已写 {0:N0} 行）",
        ["Export.Failed"] = "导出失败：{0}",
        ["Export.OpenQueryFailed"] = "导出失败：开启标记查询失败（{0}）",
        ["Export.NothingToExport"] = "没有可导出的标记行",
        ["Status.ExportCancel"] = "取消导出",
        ["Stats.Missing"] = "未知",
        ["Stats.ScopeFull"] = "全量文档",
        ["Stats.ScopeFiltered"] = "当前过滤结果",
        ["Stats.DistTotal"] = "共 {0} 个不同取值",
        ["Stats.DistTruncated"] = "已截断：共 {0} 个不同取值，仅展示计数最高的前 {1} 项",
        ["Stats.CrashTotal"] = "共 {0} 起崩溃",
        ["Stats.CrashTruncated"] = "已截断：共 {0} 起崩溃，仅展示按文档行号升序的前 {1} 起",
        ["Stats.KindUnknownCode"] = "{0}（编码 {1}）",
        ["Stats.TargetNotInScope"] = "该行不在当前结果集中",
        ["Stats.FetchFailed"] = "统计读取失败：{0}",
        ["Crash.Kind.Java"] = "Java 崩溃",
        ["Crash.Kind.Native"] = "原生崩溃",
        ["Crash.Kind.Anr"] = "ANR",
        ["Crash.Kind.Tombstone"] = "Tombstone",
        ["Crash.Kind.Unknown"] = "未知崩溃",
        ["Detail.Title"] = "记录 #{0}",
    };

    static readonly Dictionary<string, string> En = new()
    {
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.FilterNoHits"] = "No rows match the current filter",
        ["Status.MarkedOnlyNoMarks"] = "No marked rows in the current source",
        ["Status.Copied"] = "Copied {0:N0} rows",
        ["Filter.MarkedOnly"] = "Marked only ({0:N0})",
        ["Filter.MarkedOnlyShort"] = "[{0:N0}]",
        ["Mark.Marked"] = "Marked row {0:N0}",
        ["Mark.Unmarked"] = "Unmarked row {0:N0}",
        ["Mark.TargetNotReady"] = "This row is not ready to mark",
        ["Mark.NoNext"] = "No more marks",
        ["Mark.NoPrev"] = "No earlier marks",
        ["Mark.NavDisabledInFilter"] = "Unavailable in filtered view",
        ["Mark.Failed"] = "Mark operation failed",
        ["Mark.Cleared"] = "All marks cleared",
        ["Export.SaveAsTitle"] = "Export",
        ["Export.FileTypeLog"] = "Log files (*.log *.txt)",
        ["Export.Progress"] = "Exporting {0:N0} / {1:N0} rows",
        ["Export.Completed"] = "Exported {0:N0} rows → {1}",
        ["Export.CompletedWithWarnings"] = "Exported {0:N0} rows → {1} ({2} warnings)",
        ["Export.Cancelled"] = "Export cancelled ({0:N0} rows written)",
        ["Export.Failed"] = "Export failed: {0}",
        ["Export.OpenQueryFailed"] = "Export failed: could not open marked query ({0})",
        ["Export.NothingToExport"] = "No marked rows to export",
        ["Status.ExportCancel"] = "Cancel export",
        ["Stats.Missing"] = "Unknown",
        ["Stats.ScopeFull"] = "entire document",
        ["Stats.ScopeFiltered"] = "current filter results",
        ["Stats.DistTotal"] = "{0} distinct values",
        ["Stats.DistTruncated"] = "Truncated: {0} distinct values, showing top {1} by count",
        ["Stats.CrashTotal"] = "{0} crashes",
        ["Stats.CrashTruncated"] = "Truncated: {0} crashes in total, showing first {1} by document row",
        ["Stats.KindUnknownCode"] = "{0} (code {1})",
        ["Stats.TargetNotInScope"] = "Row is not in the current result set",
        ["Stats.FetchFailed"] = "Failed to read statistics: {0}",
        ["Crash.Kind.Java"] = "Java crash",
        ["Crash.Kind.Native"] = "Native crash",
        ["Crash.Kind.Anr"] = "ANR",
        ["Crash.Kind.Tombstone"] = "Tombstone",
        ["Crash.Kind.Unknown"] = "Unknown crash",
        ["Detail.Title"] = "Record #{0}",
    };

    public static LocalizationService Loc()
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

    internal sealed class FakeMarkStore : IMarkStore
    {
        public HashSet<uint> Marked { get; } = [];

        public bool ThrowOnRead { get; set; }

        public bool ThrowOnWrite { get; set; }

        public long NextResult { get; set; } = -1;

        public long PrevResult { get; set; } = -1;

        public long LastAnchor { get; private set; }

        public ulong MarkCount() => (ulong)Marked.Count;

        public bool TryNextMark(long anchor, out long row)
        {
            LastAnchor = anchor;
            row = NextResult;
            return row >= 0;
        }

        public bool TryPrevMark(long anchor, out long row)
        {
            LastAnchor = anchor;
            row = PrevResult;
            return row >= 0;
        }

        public void Clear()
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("fake clear failure");
            }
            Marked.Clear();
        }

        public void Mark(uint row)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("write failed");
            }
            Marked.Add(row);
        }

        public void Unmark(uint row)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("write failed");
            }
            Marked.Remove(row);
        }

        public int GetMarkBits(long start, Span<byte> destination)
        {
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("read failed");
            }
            if (destination.IsEmpty || start < 0)
            {
                return 0;
            }
            var written = 0;
            for (var row = start; written < destination.Length && row <= uint.MaxValue; row++, written++)
            {
                destination[written] = Marked.Contains((uint)row) ? (byte)1 : (byte)0;
            }
            return written;
        }
    }

    internal sealed class StubView : IViewRowSource
    {
        public event Action? Changed { add { } remove { } }

        public ulong TotalRows { get; init; }

        public bool HasFailedPages => false;

        public LogcorePageRow? TryGetRow(long index) => null;

        public LogcorePageRow? TryGetCachedRow(long index) => null;

        public void Prefetch(long start, int count) { }

        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) =>
            Task.FromResult<LogcorePageRow[]?>([]);
    }
}
