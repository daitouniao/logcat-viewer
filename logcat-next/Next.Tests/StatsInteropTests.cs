using System.Text.Json.Nodes;
using Xunit;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 聚合 / 崩溃清单互操作端到端（tasks 2.1）：真实 dll 上开启空条件查询，四维聚合可读、
/// 项计数之和等于结果行数、崩溃清单契约可读（空文档崩溃为 0）。装载细节由引擎侧单测把关。
/// 前置：cargo build（或 LOGCORE_DLL 指向可用 logcore.dll）。
/// </summary>
public class StatsInteropTests
{
    static async Task<LoadedSource> LoadAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-stats-it-{Guid.NewGuid():N}.log");
        var builder = new System.Text.StringBuilder();
        // 三种标签：Alpha×3、Beta×2、Gamma×5；级别 I 与 W 混合
        for (var i = 0; i < 10; i++)
        {
            var tag = i switch { < 3 => "Alpha", < 5 => "Beta", _ => "Gamma" };
            var level = i % 2 == 0 ? "I" : "W";
            builder.Append("11-24 10:00:").AppendFormat("{0:00}", i % 60).Append(".000  1  1 ")
                .Append(level).Append(' ').Append(tag).Append(" : msg ").AppendLine(i.ToString());
        }
        await File.WriteAllTextAsync(path, builder.ToString());

        var tempDir = Path.Combine(Path.GetTempPath(), $"next-stats-it-{Guid.NewGuid():N}");
        var sidecarDir = Path.Combine(tempDir, "sidecar");
        Directory.CreateDirectory(sidecarDir);
        var request = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = "Auto",
            ["path"] = Path.GetFullPath(path),
            ["proxy"] = new JsonObject
            {
                ["pipeName"] = $"next-stats-it-{Guid.NewGuid():N}",
                ["launchFile"] = "next-query-sidecar.exe",
                ["launchTimeoutMs"] = 3000,
            },
            ["options"] = new JsonObject
            {
                ["tempDir"] = tempDir,
                ["sidecar"] = new JsonObject { ["dir"] = sidecarDir },
            },
        }.ToJsonString();

        var source = LogcoreSource.Plan(request);
        var loaded = new LoadedSource(source, path, tempDir);
        source.Commit();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var events = source.PollEvents();
            if (events.Any(e => e.Type == "error"))
            {
                throw new InvalidOperationException("装载失败：core 报 error 事件");
            }
            if (events.Any(e => e.Type == "done"))
            {
                break;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("装载超时");
            }
            await Task.Delay(50);
        }
        Assert.Equal(10ul, source.RowCount());
        return loaded;
    }

    [Fact]
    public async Task AggregateAndCrashes_RoundTrip()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery("{}");

        // 标签维度：按计数降序（Gamma 5 > Alpha 3 > Beta 2）；项计数之和 = 结果集行数；不截断
        var dist = LogcoreStats.ParseDistribution(
            query.Aggregate(LogcoreStats.AggregateRequest("tag", LogcoreStats.DefaultTopN)));
        Assert.False(dist.Truncated);
        Assert.Equal(3, dist.Items.Count);
        Assert.Equal(10ul, dist.Items.Aggregate(0ul, (sum, i) => sum + i.Count));
        Assert.False(dist.Items.Any(i => i.Missing));
        Assert.Equal("Gamma", dist.Items[0].Value);
        Assert.Equal(5ul, dist.Items[0].Count);
        Assert.Equal("Alpha", dist.Items[1].Value);
        Assert.Equal(3ul, dist.Items[1].Count);

        // 级别维度：取值为数字编码（字符串化呈现）
        var levels = LogcoreStats.ParseDistribution(
            query.Aggregate(LogcoreStats.AggregateRequest("level", LogcoreStats.DefaultTopN)));
        Assert.True(levels.Items.All(i => i.Value is "3" or "4"));

        // 分钟维度：全部落在 0–59
        var minutes = LogcoreStats.ParseDistribution(
            query.Aggregate(LogcoreStats.AggregateRequest("minute", LogcoreStats.DefaultTopN)));
        Assert.True(minutes.Items.All(i => i.Missing || (int.TryParse(i.Value, out var m) && m is >= 0 and <= 59)));

        // 进程维度：单值 1
        var pids = LogcoreStats.ParseDistribution(
            query.Aggregate(LogcoreStats.AggregateRequest("pid", LogcoreStats.DefaultTopN)));
        Assert.Single(pids.Items);
        Assert.Equal(10ul, pids.Items[0].Count);

        // 崩溃清单：普通日志无崩溃，总数 0；空类别集合 = 未启用筛选
        var crashes = LogcoreStats.ParseCrashList(
            query.Crashes(LogcoreStats.CrashesRequest([], LogcoreStats.DefaultCrashLimit)));
        Assert.Equal(0ul, crashes.Total);
        Assert.Empty(crashes.Items);
        Assert.False(crashes.Truncated);
    }

    /// <summary>崩溃类别越界被拒（引擎契约：参数错误，不产出清单）。</summary>
    [Fact]
    public async Task Crashes_InvalidKind_Rejected()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery("{}");
        Assert.Throws<LogcoreException>(() =>
            query.Crashes(LogcoreStats.CrashesRequest([4], LogcoreStats.DefaultCrashLimit)));
    }

    /// <summary>非法维度被拒（引擎契约：参数错误）。</summary>
    [Fact]
    public async Task Aggregate_InvalidDimension_Rejected()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery("{}");
        Assert.Throws<LogcoreException>(() =>
            query.Aggregate(LogcoreStats.AggregateRequest("message", LogcoreStats.DefaultTopN)));
    }

    sealed class LoadedSource(LogcoreSource source, string path, string tempDir) : IDisposable
    {
        public LogcoreSource Source { get; } = source;

        public void Dispose()
        {
            Source.Dispose();
            try { File.Delete(path); } catch (IOException) { }
            try { Directory.Delete(tempDir, true); } catch (IOException) { }
        }
    }
}
