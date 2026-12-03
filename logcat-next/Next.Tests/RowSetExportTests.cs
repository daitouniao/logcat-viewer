using System.Text;
using System.Text.Json;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>导出内容契约：按行序写出、原文逐字节一致、续行内部换行保留、无页头列名 BOM。</summary>
public class RowSetExportContentTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));

    public RowSetExportContentTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
    }

    static LogcorePageRow Row(string text) => new() { Raw = Encoding.UTF8.GetBytes(text) };

    sealed class ListSource(IReadOnlyList<byte[]> rows) : IExportRowSource
    {
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            if (start < 0 || count <= 0 || start + count > rows.Count)
            {
                return Task.FromResult<LogcorePageRow[]?>(null);
            }
            var result = new LogcorePageRow[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = new LogcorePageRow { Raw = rows[(int)(start + i)] };
            }
            return Task.FromResult<LogcorePageRow[]?>(result);
        }
    }

    static byte[][] Bytes(params string[] lines) => [.. lines.Select(Encoding.UTF8.GetBytes)];

    [Fact]
    public async Task WritesMultipleRangesInAscendingOrder()
    {
        var rows = Bytes("r0", "r1", "r2", "r3", "r4", "r5", "r6", "r7");
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "out.log");

        var result = await exporter.ExportAsync(
            [new ExportRowRange(0, 2), new ExportRowRange(5, 3)],
            new ListSource(rows), target, null);

        Assert.Equal(RowExportOutcome.Completed, result.Outcome);
        Assert.Equal(5, result.WrittenRows);
        Assert.Equal("r0\nr1\nr5\nr6\nr7\n", File.ReadAllText(target));
    }

    [Fact]
    public async Task ContentMatchesSourceBytesExactly_NoBomOrHeader()
    {
        var rows = Bytes("普通行", "12:00 [pid:tid] E tag —— 内容");
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "exact.log");

        await exporter.ExportAsync([new ExportRowRange(0, 2)], new ListSource(rows), target, null);

        var bytes = File.ReadAllBytes(target);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "不应有 BOM");
        var expected = rows[0].Concat([(byte)'\n']).Concat(rows[1]).Concat([(byte)'\n']).ToArray();
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public async Task InnerNewlinesOfJoinedRecordPreserved()
    {
        var rows = Bytes("首行\n续行1\n续行2", "普通行");
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "joined.log");

        await exporter.ExportAsync([new ExportRowRange(0, 2)], new ListSource(rows), target, null);

        Assert.Equal("首行\n续行1\n续行2\n普通行\n", File.ReadAllText(target));
    }

    [Fact]
    public async Task EmptyRangeListProducesZeroByteFile()
    {
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "empty.log");

        var result = await exporter.ExportAsync([], new ListSource(Bytes("r0")), target, null);

        Assert.Equal(RowExportOutcome.Completed, result.Outcome);
        Assert.True(File.Exists(target));
        Assert.Equal(0, new FileInfo(target).Length);
    }
}

/// <summary>失败与取消口径：宁缺勿假、不留产物、覆盖失败保留原目标、替换后取消不回退。</summary>
public class RowSetExportOutcomeTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));

    public RowSetExportOutcomeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
    }

    sealed class ListSource(IReadOnlyList<byte[]> rows, Action? onSecondFetch = null) : IExportRowSource
    {
        int _calls;
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            if (start < 0 || count <= 0 || start + count > rows.Count)
            {
                return Task.FromResult<LogcorePageRow[]?>(null);
            }
            if (++_calls == 2)
            {
                onSecondFetch?.Invoke();
            }
            var result = new LogcorePageRow[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = new LogcorePageRow { Raw = rows[(int)(start + i)] };
            }
            return Task.FromResult<LogcorePageRow[]?>(result);
        }
    }

    /// <summary>Commit 抛异常的探针：模拟替换失败，其余走真实文件系统。</summary>
    sealed class ThrowingCommitGateway : IExportFileGateway
    {
        public bool Exists(string path) => File.Exists(path);
        public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        public void Delete(string path) => File.Delete(path);
        public void Commit(string tempPath, string targetPath) => throw new IOException("替换失败");
    }

    /// <summary>返回行数与请求数不符的探针：取数不完整即整体失败。</summary>
    sealed class ShortSource : IExportRowSource
    {
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) =>
            Task.FromResult<LogcorePageRow[]?>(new LogcorePageRow[count - 1]);
    }

    static byte[][] Bytes(params string[] lines) => [.. lines.Select(Encoding.UTF8.GetBytes)];

    [Fact]
    public async Task FetchFailureFailsWholeExport_NoTargetNoTemp()
    {
        var rows = Bytes("r0", "r1", "r2", "r3", "r4", "r5", "r6", "r7", "r8", "r9");
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "fail.log");

        var result = await exporter.ExportAsync(
            [new ExportRowRange(0, 5), new ExportRowRange(10, 3)], // 第二段越界
            new ListSource(rows), target, null);

        Assert.Equal(RowExportOutcome.Failed, result.Outcome);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".exporting"));
    }

    [Fact]
    public async Task ShortFetchCountsAsFailure()
    {
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "short.log");

        var result = await exporter.ExportAsync([new ExportRowRange(0, 4)], new ShortSource(), target, null);

        Assert.Equal(RowExportOutcome.Failed, result.Outcome);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".exporting"));
    }

    [Fact]
    public async Task CancelMidwayStopsWithoutProducts()
    {
        var rows = Bytes(Enumerable.Range(0, 10).Select(i => $"r{i}").ToArray());
        using var cts = new CancellationTokenSource();
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "cancel.log");
        // 三个块（4096 粒度下 1 块即完，故用块内行数不足 4096 的多段：以两次取数触发检查点）
        var source = new ListSource(rows, onSecondFetch: () => cts.Cancel());

        var result = await exporter.ExportAsync(
            [new ExportRowRange(0, 1), new ExportRowRange(1, 1), new ExportRowRange(2, 1)],
            source, target, null, cts.Token);

        Assert.Equal(RowExportOutcome.Cancelled, result.Outcome);
        Assert.True(result.WrittenRows >= 1);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".exporting"));
    }

    [Fact]
    public async Task FailureAfterOverwriteKeepsOriginalContent()
    {
        var target = Path.Combine(_dir, "keep.log");
        await File.WriteAllTextAsync(target, "原内容");
        var exporter = new RowSetExporter(new ThrowingCommitGateway());

        var result = await exporter.ExportAsync(
            [new ExportRowRange(0, 2)], new ListSource(Bytes("a", "b")), target, null);

        Assert.Equal(RowExportOutcome.Failed, result.Outcome);
        Assert.Equal("原内容", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".exporting"));
    }

    [Fact]
    public async Task CancelAfterCommitDoesNotRollBack()
    {
        var rows = Bytes("a", "b");
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // 令牌在发起前已取消，但区间为空：无检查点，提交照常完成且不回滚
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(_dir, "committed.log");

        var result = await exporter.ExportAsync([], new ListSource(rows), target, null, cts.Token);

        Assert.Equal(RowExportOutcome.Completed, result.Outcome);
        Assert.True(File.Exists(target));
        Assert.Equal(0, new FileInfo(target).Length);
    }
}

/// <summary>标记行取数源契约（design D2）：顺序翻页、锚点推进、跨页连续、乱序与异常按取数失败。</summary>
public class MarkedRowExportSourceTests
{
    /// <summary>模拟 markedOnly 查询：标记行稀疏分布（文档行号 3,8,13…），按锚点返回不超过 count 条。</summary>
    sealed class FakeMarkedQuery(long[] markedDocRows, bool throwOnGetPage = false) : IQueryPageSource
    {
        public ulong RowCount => (ulong)markedDocRows.Length;

        public long? Resolve(long docRow) =>
            markedDocRows.FirstOrDefault(d => d >= docRow) is { } found ? found : null;

        public LogcorePage GetPage(long start, int count)
        {
            if (throwOnGetPage)
            {
                throw new LogcoreException(LogcoreErrorCodes.Failed, new Dictionary<string, JsonElement>());
            }
            var rows = markedDocRows
                .Where(d => d >= start)
                .Take(count)
                .Select(d => new LogcorePageRow { Ord = (uint)d, Raw = Encoding.UTF8.GetBytes($"doc-{d}") })
                .ToArray();
            return new LogcorePage(rows, rows.Length > 0 ? rows[0].Ord : 0);
        }

        public LogcorePage GetPageBackward(long end, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SequentialPagingAcrossPagesAssemblesInDocOrder_NoRowLossAtPageBoundary()
    {
        var marked = Enumerable.Range(0, 10000).Select(i => (long)(i * 3 + 3)).ToArray();
        var source = new MarkedRowExportSource(new FakeMarkedQuery(marked));
        var exporter = new RowSetExporter(new FileExportGateway());
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var target = Path.Combine(dir, "marked.log");
            var result = await exporter.ExportAsync(
                [new ExportRowRange(0, marked.Length)], source, target, null);

            Assert.Equal(RowExportOutcome.Completed, result.Outcome);
            Assert.Equal(marked.Length, result.WrittenRows);
            var lines = File.ReadAllLines(target);
            Assert.Equal(marked.Length, lines.Length);
            Assert.Equal($"doc-{marked[0]}", lines[0]);
            Assert.Equal($"doc-{marked[^1]}", lines[^1]);
            // 跨页连续：第 4095/4096 条（块边界两侧）都不得缺失
            Assert.Equal($"doc-{marked[4094]}", lines[4094]);
            Assert.Equal($"doc-{marked[4095]}", lines[4095]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task OutOfOrderCallRejected()
    {
        var source = new MarkedRowExportSource(new FakeMarkedQuery([3, 8]));
        Assert.Null(await source.FetchRangeAsync(1, 1)); // 游标在 0，乱序即失败
        Assert.NotNull(await source.FetchRangeAsync(0, 1));
        Assert.Null(await source.FetchRangeAsync(0, 1)); // 游标已到 1，重复序号即失败
    }

    [Fact]
    public async Task NativeErrorYieldsNull()
    {
        var source = new MarkedRowExportSource(new FakeMarkedQuery([3], throwOnGetPage: true));
        Assert.Null(await source.FetchRangeAsync(0, 1));
    }

    [Fact]
    public async Task EmptyPageWithinSnapshotYieldsNull()
    {
        var source = new MarkedRowExportSource(new FakeMarkedQuery([]));
        Assert.Null(await source.FetchRangeAsync(0, 1));
    }
}

/// <summary>选择行取数源契约（design D3）：按视图区间取行，任一行取不到即整体失败。</summary>
public class ViewRowExportSourceTests
{
    sealed class FakeViewSource(IReadOnlyList<byte[]> rows) : IViewRowSource
    {
        public ulong TotalRows => (ulong)rows.Count;
        public bool HasFailedPages => false;
        public event Action? Changed { add { } remove { } }
        public LogcorePageRow? TryGetRow(long index) =>
            index >= 0 && index < rows.Count ? new LogcorePageRow { Raw = rows[(int)index] } : null;
        public LogcorePageRow? TryGetCachedRow(long index) => TryGetRow(index);
        public void Prefetch(long start, int count) { }
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            if (start < 0 || count <= 0 || start + count > rows.Count)
            {
                return Task.FromResult<LogcorePageRow[]?>(null);
            }
            var result = new LogcorePageRow[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = new LogcorePageRow { Raw = rows[(int)(start + i)] };
            }
            return Task.FromResult<LogcorePageRow[]?>(result);
        }
    }

    static byte[][] Bytes(params string[] lines) => [.. lines.Select(Encoding.UTF8.GetBytes)];

    [Fact]
    public async Task ExportsViewRangesInAscendingOrder()
    {
        var rows = Bytes("v0", "v1", "v2", "v3", "v4", "v5", "v6", "v7", "v8");
        var exporter = new RowSetExporter(new FileExportGateway());
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var target = Path.Combine(dir, "selected.log");
            var result = await exporter.ExportAsync(
                [new ExportRowRange(0, 2), new ExportRowRange(5, 3)],
                new ViewRowExportSource(new FakeViewSource(rows)), target, null);

            Assert.Equal(RowExportOutcome.Completed, result.Outcome);
            Assert.Equal("v0\nv1\nv5\nv6\nv7\n", File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task FetchFailureFailsWholeExport()
    {
        var rows = Bytes("v0", "v1");
        var exporter = new RowSetExporter(new FileExportGateway());
        var dir = Path.Combine(Path.GetTempPath(), "next-export-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var target = Path.Combine(dir, "selected-fail.log");
            var result = await exporter.ExportAsync(
                [new ExportRowRange(0, 5)], // 越界
                new ViewRowExportSource(new FakeViewSource(rows)), target, null);

            Assert.Equal(RowExportOutcome.Failed, result.Outcome);
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(target + ".exporting"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>进度上报契约：每块回调、终值等于总行数、节流可确定性约束回调次数。</summary>
public class RowExportProgressTests
{
    sealed class ListSource(int rowCount) : IExportRowSource
    {
        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count)
        {
            var result = new LogcorePageRow[Math.Min(count, rowCount - start)];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = new LogcorePageRow { Raw = [(byte)'x'] };
            }
            return Task.FromResult<LogcorePageRow[]?>(result);
        }
    }

    const int Chunk = LogcoreErrorCodes.MaxPageRows; // 与导出分块一致，页边界行为随块粒度验证

    static IReadOnlyList<ExportRowRange> BigRanges() =>
        [new ExportRowRange(0, Chunk * 3)];

    [Fact]
    public async Task ProgressReportsPerChunkAndEndsAtTotal()
    {
        var exporter = new RowSetExporter(new FileExportGateway());
        var target = Path.Combine(Path.GetTempPath(), "next-export-tests", $"{Guid.NewGuid():N}", "p.log");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            var progress = new List<(long Written, long Total)>();
            await exporter.ExportAsync(BigRanges(), new ListSource(Chunk * 3),
                target, (w, t) => progress.Add((w, t)));

            Assert.Equal(3, progress.Count); // 每块一次
            Assert.Equal((Chunk * 3, Chunk * 3), progress[^1]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(target)!, recursive: true);
        }
    }

    [Fact]
    public void ThrottlePassesFirstSnapshotOnlyUnderHugeInterval()
    {
        var throttle = new ExportProgressThrottle(long.MaxValue);
        Assert.True(throttle.TryNext(1, 10, out _));
        Assert.False(throttle.TryNext(2, 10, out _));
        Assert.False(throttle.TryNext(9, 10, out _));
    }

    [Fact]
    public void ThrottleWithZeroIntervalPassesEveryChange()
    {
        var throttle = new ExportProgressThrottle(0);
        Assert.True(throttle.TryNext(1, 10, out var s1));
        Assert.Equal((1, 10), s1);
        Assert.True(throttle.TryNext(2, 10, out _));
        Assert.False(throttle.TryNext(2, 10, out _)); // 行数不变不放行
    }
}
