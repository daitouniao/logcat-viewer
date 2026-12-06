using Xunit;
using System.Text.Json.Nodes;
using System.IO.Compression;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 带选项导出绑定与结果集导出 runner（tasks 2.3 / 3.1 / 3.2 / 5.1）：能力标记、默认文本
/// 逐字节一致、CSV/JSON 列选择与 gzip、非法列拒绝、空结果集 0 字节、runner 释放临时查询
/// 与取消无产物。前置：cargo build（开发树回退命中 logcore/target/debug/logcore.dll）。
/// </summary>
[Collection("Logcore")]
public class ResultSetExportInteropTests
{
    const string HitFilter = """{"msg":{"values":["hit"],"op":"or","case":false}}""";
    const string MissFilter = """{"msg":{"values":["nohit-xyz"],"op":"or","case":false}}""";

    static readonly LogcoreExportOptions TextOptions = new();

    [Fact]
    public void Current_engine_supports_export_formats()
    {
        Assert.True(LogcoreLibrary.Load().SupportsExportFormats);
    }

    [Fact]
    public void Request_build_matches_core_contract()
    {
        var text = LogcoreExportRequest.Build(@"C:\out\log.txt", true, new LogcoreExportOptions());
        Assert.Equal("""{"path":"C:\\out\\log.txt","overwrite":true,"format":"Text"}""", text);

        var csv = LogcoreExportRequest.Build(@"C:\out\log.csv", false,
            new LogcoreExportOptions(LogcoreExportFormat.Csv, ["tag", "time"], Gzip: true));
        Assert.Contains("\"columns\":[\"tag\",\"time\"]", csv);
        Assert.Contains("\"format\":\"Csv\"", csv);
        Assert.Contains("\"gzip\":true", csv);

        // Text 不提交 columns；gzip 假值省略（与过滤载荷同口径）
        var textWithColumnsIgnored = LogcoreExportRequest.Build(@"C:\o.txt", false,
            new LogcoreExportOptions(LogcoreExportFormat.Text, ["tag"], Gzip: false));
        Assert.DoesNotContain("columns", textWithColumnsIgnored, StringComparison.Ordinal);
        Assert.DoesNotContain("gzip", textWithColumnsIgnored, StringComparison.Ordinal);

        // 未知格式在构造请求前即拒绝，不透传引擎
        Assert.Throws<ArgumentOutOfRangeException>(() => LogcoreExportRequest.Build(
            @"C:\o.txt", false, new LogcoreExportOptions((LogcoreExportFormat)99)));
    }

    [Fact]
    public async Task Default_text_output_matches_legacy_export_bytes()
    {
        using var ctx = await LoadAsync(10);
        var legacyTarget = Path.Combine(ctx.TempDir, "legacy.txt");
        var optionsTarget = Path.Combine(ctx.TempDir, "options.txt");

        using (var query = ctx.Source.OpenQuery(HitFilter))
        {
            using var job = query.Export(legacyTarget, overwrite: false);
            await WaitTerminalAsync(job);
        }
        using (var query = ctx.Source.OpenQuery(HitFilter))
        {
            using var job = query.ExportWithOptions(optionsTarget, overwrite: false, TextOptions);
            await WaitTerminalAsync(job);
        }
        Assert.Equal(await File.ReadAllBytesAsync(legacyTarget), await File.ReadAllBytesAsync(optionsTarget));
    }

    [Fact]
    public async Task Csv_selected_columns_with_gzip()
    {
        using var ctx = await LoadAsync(10);
        var target = Path.Combine(ctx.TempDir, "out.csv");
        using (var query = ctx.Source.OpenQuery(HitFilter))
        {
            var options = new LogcoreExportOptions(LogcoreExportFormat.Csv, ["tag", "time"], Gzip: true);
            using var job = query.ExportWithOptions(target, overwrite: false, options);
            var terminal = await WaitTerminalAsync(job);
            Assert.Equal("done", terminal.Type);
            Assert.Equal(5ul, terminal.Rows);
        }

        await using var stream = File.OpenRead(target);
        await using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var lines = (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("tag,time", lines[0]);   // 表头 = 所选列 id，按提交顺序
        Assert.Equal(6, lines.Length);        // 表头 + 5 条命中
    }

    [Fact]
    public async Task Unknown_column_rejected_at_acceptance()
    {
        using var ctx = await LoadAsync(10);
        var target = Path.Combine(ctx.TempDir, "bad.csv");
        using var query = ctx.Source.OpenQuery(HitFilter);
        var options = new LogcoreExportOptions(LogcoreExportFormat.Csv, ["bogus"]);
        var error = Assert.Throws<LogcoreException>(
            () => query.ExportWithOptions(target, overwrite: false, options));
        Assert.Equal("columns", error.Field);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task Empty_result_set_creates_zero_byte_file()
    {
        using var ctx = await LoadAsync(10);
        var target = Path.Combine(ctx.TempDir, "empty.txt");
        using var query = ctx.Source.OpenQuery(MissFilter);
        using var job = query.ExportWithOptions(target, overwrite: false, TextOptions);
        var terminal = await WaitTerminalAsync(job);
        Assert.Equal("done", terminal.Type);
        Assert.Equal(0ul, terminal.Rows);
        Assert.True(File.Exists(target));
        Assert.Equal(0, new FileInfo(target).Length);
    }

    [Fact]
    public async Task Runner_completes_frees_query_and_reports_rows()
    {
        using var ctx = await LoadAsync(10);
        var target = Path.Combine(ctx.TempDir, "runner.txt");
        using var query = ctx.Source.OpenQuery(HitFilter);
        var runner = new Next.App.Services.ResultSetExportRunner();
        var result = await runner.RunAsync(
            new Next.App.Services.ResultSetExportInvocation(
                query, target, Overwrite: false, TextOptions),
            onProgress: (_, _) => { },
            ct: CancellationToken.None);

        Assert.Equal(Next.App.Services.ResultSetExportOutcome.Completed, result.Outcome);
        Assert.Equal(5ul, result.Rows);
        Assert.Empty(result.Warnings);
        Assert.True(File.Exists(target));
        // runner 已释放临时查询（design D1）；幂等 Free 不抛
        query.Free();
    }

    [Fact]
    public async Task Runner_cancel_leaves_no_target()
    {
        using var ctx = await LoadAsync(300_000);
        var target = Path.Combine(ctx.TempDir, "cancelled.txt");
        using var query = ctx.Source.OpenQuery("{}");
        var runner = new Next.App.Services.ResultSetExportRunner();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await runner.RunAsync(
            new Next.App.Services.ResultSetExportInvocation(query, target, Overwrite: false, TextOptions),
            onProgress: (_, _) => { },
            ct: cts.Token);

        Assert.Equal(Next.App.Services.ResultSetExportOutcome.Cancelled, result.Outcome);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".gz"));
        Assert.Empty(Directory.GetFiles(ctx.TempDir, "cancelled.txt*"));
    }

    static async Task<LogcoreExportEvent> WaitTerminalAsync(LogcoreExportJob job)
    {
        var all = new List<LogcoreExportEvent>();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            all.AddRange(job.PollEvents());
            if (LogcoreExportJob.TerminalOf(all) is { } terminal)
            {
                return terminal;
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
        var path = Path.Combine(Path.GetTempPath(), $"next-rs-export-{Guid.NewGuid():N}.log");
        await File.WriteAllTextAsync(path, builder.ToString());

        var tempDir = Path.Combine(Path.GetTempPath(), $"next-rs-export-it-{Guid.NewGuid():N}");
        var sidecarDir = Path.Combine(tempDir, "sidecar");
        Directory.CreateDirectory(sidecarDir);
        var request = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = "Auto",
            ["path"] = Path.GetFullPath(path),
            ["proxy"] = new JsonObject
            {
                ["pipeName"] = $"next-rs-export-{Guid.NewGuid():N}",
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
