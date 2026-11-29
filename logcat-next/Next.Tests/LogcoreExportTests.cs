using Xunit;
using System.Text.Json.Nodes;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 导出绑定（tasks 4.2）：过滤结果写盘、事件终态、取消不留文件、覆盖与拒绝、源关闭后仍可导出。
/// 前置：cargo build（开发树回退命中 logcore/target/debug/logcore.dll）。
/// </summary>
[Collection("Logcore")]
public class LogcoreExportTests
{
    const string HitFilter = """{"msg":{"values":["hit"],"op":"or","case":false}}""";

    /// <summary>过滤后逐行写盘：行序与内容与源一致，字节数等于终态事件与文件长度。</summary>
    [Fact]
    public async Task Export_writes_filtered_rows()
    {
        using var ctx = await LoadAsync(10);
        using var query = ctx.Source.OpenQuery(HitFilter);
        var target = Path.Combine(ctx.TempDir, "out.log");

        using var job = query.Export(target, overwrite: false);
        var terminal = await WaitTerminalAsync(job);

        Assert.Equal("done", terminal.Type);
        Assert.Equal(5ul, terminal.Rows);
        var expected = string.Join("\n", HitLines(ctx.Lines)) + "\n";
        Assert.Equal(expected, await File.ReadAllTextAsync(target));
        Assert.Equal(new FileInfo(target).Length, (long)terminal.Bytes!.Value);
    }

    /// <summary>事件序列：进度在前、终态 done 恰为最后一条，终态后无可读事件。</summary>
    [Fact]
    public async Task Export_events_end_with_done()
    {
        using var ctx = await LoadAsync(10);
        using var query = ctx.Source.OpenQuery(HitFilter);
        var target = Path.Combine(ctx.TempDir, "events.log");

        using var job = query.Export(target, overwrite: false);
        var events = await CollectUntilTerminalAsync(job);

        Assert.NotEmpty(events);
        Assert.Equal("progress", events[0].Type);
        Assert.Equal(5ul, events[0].TotalRows);
        var terminal = events[^1];
        Assert.Equal("done", terminal.Type);
        Assert.Equal(5ul, terminal.Rows);
        Assert.Same(terminal, LogcoreExportJob.TerminalOf(events));
        Assert.Empty(job.PollEvents());
    }

    /// <summary>取消：终态为 cancelled，目标文件不存在、目录无临时残留。</summary>
    [Fact]
    public async Task Export_cancel_leaves_no_file()
    {
        using var ctx = await LoadAsync(300_000);
        using var query = ctx.Source.OpenQuery("{}");
        var target = Path.Combine(ctx.TempDir, "cancel.log");

        using var job = query.Export(target, overwrite: false);
        job.Cancel();
        var terminal = await WaitTerminalAsync(job);

        Assert.Equal("cancelled", terminal.Type);
        Assert.False(File.Exists(target), "取消不产出目标文件");
        Assert.DoesNotContain(
            Directory.EnumerateFiles(ctx.TempDir),
            path => Path.GetFileName(path).StartsWith(".logcore-export-", StringComparison.Ordinal));
    }

    /// <summary>已存在目标且未声明覆盖：受理即拒绝，原文件不变。</summary>
    [Fact]
    public async Task Export_rejects_existing_target()
    {
        using var ctx = await LoadAsync(10);
        using var query = ctx.Source.OpenQuery(HitFilter);
        var target = Path.Combine(ctx.TempDir, "existing.log");
        await File.WriteAllTextAsync(target, "old");

        var ex = Assert.Throws<LogcoreException>(() => query.Export(target, overwrite: false));
        Assert.Equal(LogcoreErrorCodes.InvalidArg, ex.Code);
        Assert.Equal("path", ex.Field);
        Assert.Equal("old", await File.ReadAllTextAsync(target));
    }

    /// <summary>声明覆盖：成功后内容为本次导出结果。</summary>
    [Fact]
    public async Task Export_overwrites_when_allowed()
    {
        using var ctx = await LoadAsync(10);
        using var query = ctx.Source.OpenQuery(HitFilter);
        var target = Path.Combine(ctx.TempDir, "overwrite.log");
        await File.WriteAllTextAsync(target, "old");

        using var job = query.Export(target, overwrite: true);
        var terminal = await WaitTerminalAsync(job);

        Assert.Equal("done", terminal.Type);
        var expected = string.Join("\n", HitLines(ctx.Lines)) + "\n";
        Assert.Equal(expected, await File.ReadAllTextAsync(target));
    }

    /// <summary>源关闭后导出仍完成：查询句柄持有开启时刻快照。</summary>
    [Fact]
    public async Task Export_survives_source_close()
    {
        using var ctx = await LoadAsync(10);
        using var query = ctx.Source.OpenQuery(HitFilter);
        var target = Path.Combine(ctx.TempDir, "after-close.log");

        using var job = query.Export(target, overwrite: false);
        ctx.Source.Close();
        var terminal = await WaitTerminalAsync(job);

        Assert.Equal("done", terminal.Type);
        var expected = string.Join("\n", HitLines(ctx.Lines)) + "\n";
        Assert.Equal(expected, await File.ReadAllTextAsync(target));
    }

    // ── 装载与导出辅助 ──

    static IEnumerable<string> HitLines(string[] lines) =>
        lines.Where(line => line.Contains("hit", StringComparison.Ordinal));

    static async Task<LogcoreExportEvent> WaitTerminalAsync(LogcoreExportJob job)
    {
        var events = await CollectUntilTerminalAsync(job);
        return events[^1];
    }

    static async Task<List<LogcoreExportEvent>> CollectUntilTerminalAsync(LogcoreExportJob job)
    {
        var all = new List<LogcoreExportEvent>();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            all.AddRange(job.PollEvents());
            if (LogcoreExportJob.TerminalOf(all) is { } terminal)
            {
                Assert.Same(terminal, all[^1]);
                return all;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("导出等待终态超时");
            }
            await Task.Delay(10);
        }
    }

    static async Task<LoadedSource> LoadAsync(int rows)
    {
        var lines = new string[rows];
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < rows; i++)
        {
            var line = $"11-24 10:00:{(i / 60 % 60):D2}.{(i * 7 % 1000):D3}  1  1 I Tag : "
                       + (i % 2 == 0 ? "hit " : "miss ") + i;
            lines[i] = line;
            builder.Append(line).Append('\n');
        }
        var path = Path.Combine(Path.GetTempPath(), $"next-export-{Guid.NewGuid():N}.log");
        await File.WriteAllTextAsync(path, builder.ToString());

        var tempDir = Path.Combine(Path.GetTempPath(), $"next-export-it-{Guid.NewGuid():N}");
        var sidecarDir = Path.Combine(tempDir, "sidecar");
        Directory.CreateDirectory(sidecarDir);
        var request = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = "Auto",
            ["path"] = Path.GetFullPath(path),
            ["proxy"] = new JsonObject
            {
                ["pipeName"] = $"next-export-{Guid.NewGuid():N}",
                ["launchFile"] = "next-export-sidecar.exe",
                ["launchTimeoutMs"] = 3000,
            },
            ["options"] = new JsonObject
            {
                ["tempDir"] = tempDir,
                ["sidecar"] = new JsonObject { ["dir"] = sidecarDir },
            },
        }.ToJsonString();

        var source = LogcoreSource.Plan(request);
        var loaded = new LoadedSource(source, path, tempDir, lines);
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
            await Task.Delay(10);
        }
        Assert.Equal((ulong)rows, source.RowCount());
        return loaded;
    }

    sealed class LoadedSource(LogcoreSource source, string path, string tempDir, string[] lines)
        : IDisposable
    {
        public LogcoreSource Source { get; } = source;
        public string[] Lines { get; } = lines;
        public string TempDir { get; } = tempDir;

        public void Dispose()
        {
            Source.Dispose();
            try { File.Delete(path); } catch (IOException) { }
            try { Directory.Delete(TempDir, true); } catch (IOException) { }
        }
    }
}
