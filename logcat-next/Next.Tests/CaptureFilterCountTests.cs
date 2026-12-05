using System.Text.Json;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 采集期切过滤的计数一致性（design D6）：切条件排空事件时同步复位计数残留；
/// 命中视图的计数只增不减，晚到的旧事件不得回退视图行数；Applied 后不用旧的
/// FilterCounts 覆盖新查询开启命中数（后者是权威）。
/// </summary>
public class CaptureFilterCountTests
{
    sealed class Session : ICaptureSession
    {
        public ulong Rows { get; private set; }
        public string? CapturePath => null;
        public LogcoreSource? Source => null;
        public readonly List<LogcoreEvent> Queued = [];

        public LogcorePageRow[] GetPage(long start, int count) => [];
        public void Feed(IReadOnlyList<byte[]> lines) => Rows += (ulong)lines.Count;
        public IReadOnlyList<LogcoreEvent> PollEvents()
        {
            var drained = Queued.ToArray();
            Queued.Clear();
            return drained;
        }
        public void Stop() { }
        public void Promote() { }
        public void Close() { }
        public void Dispose() { }
    }

    static LogcoreEvent FilterEvent(ulong newHits, ulong totalHits, ulong docRows) =>
        LogcoreEvent.Parse(JsonDocument.Parse(
            $"{{\"type\":\"filter_appended\",\"matchedRows\":{newHits},\"matchedTotalRows\":{totalHits},\"docTotalRows\":{docRows}}}").RootElement);

    [Fact]
    public async Task DrainEventsResetsCounts()
    {
        var session = new Session();
        session.Queued.Add(FilterEvent(3, 13, 100));
        var adb = new StubAdb();
        var controller = new CaptureController(adb, "tmp", _ => session);
        await controller.StartAsync("S");
        await Task.Delay(20);
        adb.Emit!("line");
        await controller.FlushAsync();
        Assert.Equal((3ul, 13ul, 100ul), controller.FilterCounts);

        controller.DrainEvents();

        Assert.Equal((0ul, 0ul, 0ul), controller.FilterCounts);
    }

    [Fact]
    public void CountNeverRegresses()
    {
        var provider = new FilterPageProvider(new QueryStub(), 9, 100);

        provider.UpdateCounts(9, 100);
        Assert.Equal(9ul, provider.TotalRows);
        provider.UpdateCounts(5, 100);   // 晚到的旧条件计数

        Assert.Equal(9ul, provider.TotalRows);
    }

    [Fact]
    public void AppliedDoesNotUseStaleFilterCounts()
    {
        // MainViewModel 切过滤 Applied 后不再读 capture.FilterCounts 覆盖 opened.Hits；
        // 若仍回写，源码中 Applied 分支会含 UpdateLiveCounts 调用，此断言即红。
        var root = RepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "logcat-next", "Next.App", "ViewModels", "MainViewModel.cs"));
        var idx = source.IndexOf("if (action == FilterAction.Applied)", StringComparison.Ordinal);
        Assert.True(idx >= 0);
        var appliedBlock = source.Substring(idx, Math.Min(600, source.Length - idx));
        Assert.DoesNotContain("UpdateLiveCounts", appliedBlock);
    }

    /// <summary>改动只作用于采集态：UpdateLiveCounts 在 MainViewModel 中只由 OnCaptureChanged 调用。</summary>
    [Fact]
    public void FileViewUnchanged()
    {
        var root = RepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "logcat-next", "Next.App", "ViewModels", "MainViewModel.cs"));
        var idx = source.IndexOf("void OnCaptureChanged()", StringComparison.Ordinal);
        Assert.True(idx >= 0);
        // OnCaptureChanged 之后到下一个方法之前含唯一调用点
        var tail = source.Substring(idx, Math.Min(1800, source.Length - idx));
        Assert.Contains("UpdateLiveCounts", tail);
        Assert.Equal(1, source.Split("UpdateLiveCounts(").Length - 1);
    }

    sealed class QueryStub : IQueryPageSource
    {
        public ulong RowCount => 100;
        public long? Resolve(long docRow) => docRow;
        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;
        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
        public void Dispose() { }
    }

    sealed class StubAdb : IAdbService
    {
        public Task<IReadOnlyList<AdbDevice>> ListOnlineDevicesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AdbDevice>>([]);
        public Action<string>? Emit { get; private set; }
        public Task StreamLogAsync(string serial, Action<string> onLine, CancellationToken token)
        {
            Emit = onLine;
            return Task.Delay(Timeout.Infinite, token);
        }
        public Task ClearLogAsync(string serial, CancellationToken token) => Task.CompletedTask;
    }

    static string RepoRoot()
    {
        var attr = typeof(CaptureFilterCountTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }
}
