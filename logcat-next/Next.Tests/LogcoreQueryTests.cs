using Xunit;
using System.Text.Json.Nodes;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 查询绑定（tasks 1.3）：按文档行号取页、定位越界取首末、源关闭后仍可读、释放幂等。
/// 前置：cargo build（或 LOGCORE_DLL 指向可用 logcore.dll）。
/// </summary>
public class LogcoreQueryTests
{
    const string HitFilter = """{"msg":{"values":["hit"],"op":"or","case":false}}""";

    static string RepoRoot
    {
        get
        {
            var attr = typeof(LogcoreQueryTests).Assembly
                .GetCustomAttributesData()
                .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                    && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
            return (string)attr!.ConstructorArguments[1].Value!;
        }
    }

    /// <summary>命中行在文档中的行号：0, 2, 4, 6, 8。</summary>
    static readonly long[] HitRows = [0, 2, 4, 6, 8];

    /// <summary>按文档行号取页：页首是起点后的第一条命中，页头首行序号正确。</summary>
    [Fact]
    public async Task PageStartsAtDocumentRow()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery(HitFilter);
        Assert.Equal(5ul, query.RowCount);

        var page = query.GetPage(0, 3);
        Assert.Equal([0u, 2u, 4u], page.Rows.Select(r => r.Ord));
        Assert.Equal(0u, page.FirstOrd);

        var next = query.GetPage(3, 3);
        Assert.Equal([4u, 6u, 8u], next.Rows.Select(r => r.Ord));
        Assert.Equal(2u, next.FirstOrd);
    }

    /// <summary>定位越界取首条 / 末条；负锚点取首条。</summary>
    [Fact]
    public async Task ResolveBeyondBoundsReturnsFirstAndLast()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery(HitFilter);

        Assert.Equal(0L, query.Resolve(-5));
        Assert.Equal(0L, query.Resolve(0));
        Assert.Equal(2L, query.Resolve(2));
        // 距离相等取前一条（core ResultSet::resolve 既定行为）
        Assert.Equal(0L, query.Resolve(1));
        Assert.Equal(8L, query.Resolve(1000));
    }

    /// <summary>向上取页：终点排他、页内升序。</summary>
    [Fact]
    public async Task BackwardPageEndsBeforeExclusiveRow()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery(HitFilter);

        var page = query.GetPageBackward(9, 2);
        Assert.Equal([6u, 8u], page.Rows.Select(r => r.Ord));
        Assert.Equal(3u, page.FirstOrd);
    }

    /// <summary>源关闭后查询仍可读（结果集固化在查询句柄内）。</summary>
    [Fact]
    public async Task QueryRemainsReadableAfterSourceClose()
    {
        using var ctx = await LoadAsync();
        using var query = ctx.Source.OpenQuery(HitFilter);
        ctx.Source.Close();

        Assert.Equal(5ul, query.RowCount);
        var page = query.GetPage(0, 2);
        Assert.Equal([0u, 2u], page.Rows.Select(r => r.Ord));
    }

    /// <summary>释放幂等：重复释放不抛、不影响已取的读结果。</summary>
    [Fact]
    public async Task FreeIsIdempotent()
    {
        using var ctx = await LoadAsync();
        var query = ctx.Source.OpenQuery(HitFilter);
        Assert.Equal(5ul, query.RowCount);
        query.Free();
        query.Free();
        Assert.Throws<ObjectDisposedException>(() => _ = query.RowCount);
    }

    // ── 装载辅助 ──

    static async Task<LoadedSource> LoadAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-query-{Guid.NewGuid():N}.log");
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < 10; i++)
        {
            builder.Append("11-24 10:00:00.000  1  1 I Tag : ")
                   .Append(i % 2 == 0 ? "hit " : "miss ")
                   .AppendLine(i.ToString());
        }
        await File.WriteAllTextAsync(path, builder.ToString());

        var tempDir = Path.Combine(Path.GetTempPath(), $"next-query-it-{Guid.NewGuid():N}");
        var sidecarDir = Path.Combine(tempDir, "sidecar");
        Directory.CreateDirectory(sidecarDir);
        var request = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = "Auto",
            ["path"] = Path.GetFullPath(path),
            ["proxy"] = new JsonObject
            {
                ["pipeName"] = $"next-query-{Guid.NewGuid():N}",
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
        Assert.Equal((ulong)10, source.RowCount());
        return loaded;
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
