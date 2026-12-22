using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>目录扫描互操作（dir-timeline tasks 2.1）：导出在位、事件模型、端到端轮询与取消。</summary>
public class DirScanInteropTests
{
    const string Line1 = "11-14 12:00:01.000  1  2 I Tag: first\n";
    const string Line2 = "11-14 13:00:00.000  1  2 I Tag: last\n";

    [Fact]
    public void DirScanExportsBound()
    {
        var exports = LogcoreLibrary.Load();
        Assert.True(exports.SupportsDirScan);
        Assert.NotNull(exports.BeginDirScan);
        Assert.NotNull(exports.PollDirScanEvents);
        Assert.NotNull(exports.CancelDirScan);
        Assert.NotNull(exports.FreeDirScan);
    }

    [Fact]
    public void CollectsFilesAndRanges()
    {
        var dir = TempDir("dirscan-interop");
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.log"), Line1 + Line2);
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllText(Path.Combine(dir, "sub", "b.log"), Line1);
            File.WriteAllBytes(Path.Combine(dir, "blob.bin"), new byte[64]);

            using var scan = LogcoreDirScan.Begin(dir);
            var events = Drain(scan);

            var text = Assert.Single(events, e => e.Type == "file" && e.Path == "a.log");
            Assert.Equal("text", text.Category);
            Assert.Null(text.Listing);
            Assert.Equal((ulong)File.ReadAllBytes(Path.Combine(dir, "a.log")).Length, text.Size);

            var nested = Assert.Single(events, e => e.Type == "file" && e.Path == "sub/b.log");
            Assert.Equal("text", nested.Category);

            var blob = Assert.Single(events, e => e.Type == "file" && e.Path == "blob.bin");
            Assert.Equal("unsupported", blob.Category);
            Assert.DoesNotContain(events, e => e.Type == "range" && e.Path == "blob.bin");

            var range = Assert.Single(events, e => e.Type == "range" && e.Path == "a.log" && !e.Aggregate);
            Assert.Null(range.Entry);
            Assert.True(range.HasRange);
            Assert.Equal("11-14 12:00:01", range.First);
            Assert.Equal("11-14 13:00:00", range.Last);

            // 终态恰为最后一条
            Assert.Equal("done", events[^1].Type);
            Assert.Same(events[^1], LogcoreDirScan.TerminalOf(events));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void CancelStopsWithTerminal()
    {
        var dir = TempDir("dirscan-interop-cancel");
        try
        {
            for (var i = 0; i < 800; i++)
            {
                File.WriteAllText(Path.Combine(dir, $"f{i:D4}.log"), Line1);
            }

            using var scan = LogcoreDirScan.Begin(dir);
            scan.Cancel();

            var events = Drain(scan);
            var terminal = LogcoreDirScan.TerminalOf(events);
            Assert.NotNull(terminal);
            Assert.Equal("cancelled", terminal!.Type);
            Assert.Same(terminal, events[^1]);
            // 取消后终态之后不再有上报
            Assert.Empty(scan.PollEvents());
        }
        finally
        {
            Cleanup(dir);
        }
    }

    static List<LogcoreDirEvent> Drain(LogcoreDirScan scan)
    {
        var events = new List<LogcoreDirEvent>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            events.AddRange(scan.PollEvents());
            if (events.Count > 0 && events[^1].IsTerminal)
            {
                return events;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException(
                    $"目录扫描未在期限内终结：{string.Join(",", events.Select(e => e.Type))}");
            }
            Thread.Sleep(5);
        }
    }

    static string TempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
