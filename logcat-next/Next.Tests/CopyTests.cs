using System.Text;
using Next.App.Selection;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 复制编排契约（design D4 + copy-source-text）：compose 注入式拼装——成功、剪贴板失败、
/// 无选中、失败页四条路径；拼装口径（Logcat 源源文本原样、Dlt 源分号分隔与行首 0 基序号）由
/// <see cref="TableCopyBuilderTests"/>、<see cref="TableCopyHiddenColumnsTests"/> 与
/// <see cref="TableCopySourceFormatTests"/> 覆盖。
/// </summary>
public class ClipboardCopyTests
{
    /// <summary>与宿主同形的拼装（可见列拼装的简化替身：行首 0 基序号 + `;` + 原文）。</summary>
    static string Compose(IReadOnlyList<LogcorePageRow> rows) =>
        string.Join("\n", rows.Select(row => $"{row.Ord};{Encoding.UTF8.GetString(row.Raw)}"));

    sealed class StringFetcher(ulong totalRows) : IPageFetcher
    {
        public HashSet<long> FailPages { get; } = [];

        public LogcorePageRow[] GetPage(long start, int count)
        {
            if (FailPages.Contains(start))
            {
                throw new InvalidOperationException("取页失败");
            }
            var n = Math.Min(count, (int)Math.Max(0L, (long)totalRows - start));
            var rows = new LogcorePageRow[n];
            for (var i = 0; i < n; i++)
            {
                var ord = start + i;
                rows[i] = new LogcorePageRow
                {
                    Ord = (uint)ord,
                    Raw = Encoding.UTF8.GetBytes($"row-{ord}"),
                };
            }
            return rows;
        }
    }

    sealed class FakeClipboard : IClipboardSink
    {
        public List<string> Writes { get; } = [];

        public bool FailOnWrite { get; set; }

        public Task SetTextAsync(string text)
        {
            if (FailOnWrite)
            {
                throw new InvalidOperationException("剪贴板被占用");
            }
            Writes.Add(text);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task SuccessWritesRowsAndReportsCount()
    {
        using var provider = new LogPageProvider(new StringFetcher(100), 100);
        var selection = new RowSelection();
        selection.AddRange(0, 2);
        var clipboard = new FakeClipboard();

        var result = await ClipboardCopy.CopyAsync(selection, provider, clipboard, Compose);

        Assert.Equal(CopyOutcome.Success, result.Outcome);
        Assert.Equal(3, result.RowCount);
        Assert.Equal("0;row-0\n1;row-1\n2;row-2", Assert.Single(clipboard.Writes));
    }

    [Fact]
    public async Task ClipboardFailureKeepsSelection()
    {
        using var provider = new LogPageProvider(new StringFetcher(100), 100);
        var selection = new RowSelection();
        selection.AddRange(0, 2);
        var clipboard = new FakeClipboard { FailOnWrite = true };

        var result = await ClipboardCopy.CopyAsync(selection, provider, clipboard, Compose);

        Assert.Equal(CopyOutcome.ClipboardFailed, result.Outcome);
        Assert.Empty(clipboard.Writes);
        Assert.Equal(3, selection.Count);
    }

    [Fact]
    public async Task NoSelectionDoesNothing()
    {
        using var provider = new LogPageProvider(new StringFetcher(100), 100);
        var clipboard = new FakeClipboard();

        var result = await ClipboardCopy.CopyAsync(new RowSelection(), provider, clipboard, Compose);

        Assert.Equal(CopyOutcome.Nothing, result.Outcome);
        Assert.Empty(clipboard.Writes);
    }

    [Fact]
    public async Task FailedPageAbortsWithoutClipboardWrite()
    {
        var fetcher = new StringFetcher(20000);
        fetcher.FailPages.Add(LogcoreErrorCodes.MaxPageRows);
        using var provider = new LogPageProvider(fetcher, 20000);
        var selection = new RowSelection();
        selection.AddRange(0, 5000);
        var clipboard = new FakeClipboard();

        var result = await ClipboardCopy.CopyAsync(selection, provider, clipboard, Compose);

        Assert.Equal(CopyOutcome.FetchFailed, result.Outcome);
        Assert.Empty(clipboard.Writes);
        Assert.Equal(5001, selection.Count);
    }
}
