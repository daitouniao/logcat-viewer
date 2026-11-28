using Xunit;
using System.Text.Json.Nodes;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 标记导出与 C# 绑定（tasks 4.2）：打标往返、导航端点、批量状态位、解码标记位与并发冒烟。
/// 前置：cargo build（开发树回退命中 logcore/target/debug/logcore.dll）。
/// </summary>
public class LogcoreInteropTests
{
    /// <summary>打标/取消/清空与计数：重复标记幂等。</summary>
    [Fact]
    public async Task MarkRoundTrip()
    {
        using var ctx = await LoadAsync(8);
        ctx.Source.Mark(1);
        ctx.Source.Mark(2);
        ctx.Source.Mark(2);
        Assert.Equal(2ul, ctx.Source.MarkCount());
        ctx.Source.Unmark(1);
        Assert.Equal(1ul, ctx.Source.MarkCount());
        ctx.Source.ClearMarks();
        Assert.Equal(0ul, ctx.Source.MarkCount());
    }

    /// <summary>严格排他导航：两端返回 false 且行号为 -1。</summary>
    [Fact]
    public async Task TryNextPrevMarkReturnsFalseAtEnds()
    {
        using var ctx = await LoadAsync(8);
        ctx.Source.Mark(1);
        ctx.Source.Mark(3);

        Assert.True(ctx.Source.TryNextMark(-1, out var row), "负锚点取首个");
        Assert.Equal(1, row);
        Assert.True(ctx.Source.TryNextMark(1, out row));
        Assert.Equal(3, row);

        Assert.False(ctx.Source.TryNextMark(3, out row), "末个之后无结果");
        Assert.Equal(-1, row);
        Assert.True(ctx.Source.TryPrevMark(3, out row));
        Assert.Equal(1, row);
        Assert.False(ctx.Source.TryPrevMark(1, out row), "首个之前无结果");
        Assert.Equal(-1, row);
        Assert.True(ctx.Source.TryPrevMark(long.MaxValue, out row), "超尾锚点取末个");
        Assert.Equal(3, row);
    }

    /// <summary>批量状态位：一字节一行，尾段短读。</summary>
    [Fact]
    public async Task MarkBitsWritesRequestedRange()
    {
        using var ctx = await LoadAsync(8);
        ctx.Source.Mark(1);
        ctx.Source.Mark(3);

        var buffer = new byte[8];
        Assert.Equal(8, ctx.Source.GetMarkBits(0, buffer));
        Assert.Equal(new byte[] { 0, 1, 0, 1, 0, 0, 0, 0 }, buffer);

        var tail = new byte[4];
        var tailRows = ctx.Source.GetMarkBits(6, tail);
        Assert.True(tailRows == 2, "尾段按剩余行短读");
        Assert.Equal(0, tail[0]);
        Assert.Equal(0, tail[1]);
    }

    /// <summary>stackalloc 的 Span 同样可用：内部池缓冲写入后拷回。</summary>
    [Fact]
    public async Task MarkBitsAcceptsStackSpan()
    {
        using var ctx = await LoadAsync(4);
        ctx.Source.Mark(1);
        ctx.Source.Mark(3);
        Span<byte> stack = stackalloc byte[4];
        Assert.Equal(4, ctx.Source.GetMarkBits(0, stack));
        Assert.Equal(0, stack[0]);
        Assert.Equal(1, stack[1]);
        Assert.Equal(0, stack[2]);
        Assert.Equal(1, stack[3]);
    }

    /// <summary>空目标缓冲走哨兵路径，返回 0 行。</summary>
    [Fact]
    public async Task MarkBitsEmptyDestinationReturnsZero()
    {
        using var ctx = await LoadAsync(4);
        ctx.Source.Mark(0);
        Assert.Equal(0, ctx.Source.GetMarkBits(0, Span<byte>.Empty));
        Assert.Equal(0, ctx.Source.GetMarkBits(0, new byte[0]));
    }

    /// <summary>解码 flags bit 1 为标记位，与崩溃位（bit 0）互不影响。</summary>
    [Fact]
    public void PageDecoderReadsMarkFlag()
    {
        var plain = PageDecodeTests.BuildPage(rowCount: 3);
        var marked = (byte[])plain.Clone();
        marked[36 + 52 + 5] = 0x02;
        marked[36 + 104 + 5] = 0x03;
        var rows = LogcorePageDecoder.Decode(marked);
        Assert.False(rows[0].IsMarked);
        Assert.True(rows[1].IsMarked);
        Assert.True(rows[2].IsMarked, "崩溃位与标记位可同时置位");
    }

    /// <summary>标记方法不进页门闩：页读取进行中打标不阻塞、不死锁。</summary>
    [Fact]
    public async Task MarkCallsDoNotBlockPageGate()
    {
        using var ctx = await LoadAsync(3000);
        var pager = Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                ctx.Source.GetPage(0, 500);
            }
        });
        var marker = Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                ctx.Source.Mark((uint)(i % 200));
                ctx.Source.Unmark((uint)(i % 200));
            }
        });
        var both = Task.WhenAll(pager, marker);
        var finished = await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(both, finished);
        await both;
        Assert.Equal(0ul, ctx.Source.MarkCount());
    }

    // ── 装载 ──

    static async Task<Loaded> LoadAsync(int rows)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"next-mk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var sidecarDir = Path.Combine(tempDir, "sidecar");
        Directory.CreateDirectory(sidecarDir);
        var logPath = Path.Combine(tempDir, "a.log");
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < rows; i++)
        {
            sb.Append($"11-24 10:00:{(i % 60):D2}.{(i * 7 % 1000):D3}")
              .Append("  1  1 ")
              .Append("DTag : message ")
              .AppendLine(i.ToString());
        }
        await File.WriteAllTextAsync(logPath, sb.ToString());

        var request = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = "Auto",
            ["path"] = logPath,
            ["proxy"] = new JsonObject
            {
                ["pipeName"] = $"next-mk-{Guid.NewGuid():N}",
                ["launchFile"] = "next-mk-sidecar.exe",
                ["launchTimeoutMs"] = 3000,
            },
            ["options"] = new JsonObject
            {
                ["tempDir"] = tempDir,
                ["sidecar"] = new JsonObject { ["dir"] = sidecarDir },
            },
        }.ToJsonString();

        var source = LogcoreSource.Plan(request);
        var loaded = new Loaded(source, tempDir);
        try
        {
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
            loaded.Rows = source.RowCount();
            return loaded;
        }
        catch
        {
            loaded.Dispose();
            throw;
        }
    }

    sealed class Loaded(LogcoreSource source, string tempDir) : IDisposable
    {
        public LogcoreSource Source { get; } = source;
        public string TempDir { get; } = tempDir;
        public ulong Rows { get; set; }

        public void Dispose()
        {
            Source.Dispose();
            try { Directory.Delete(TempDir, true); } catch (IOException) { }
        }
    }
}
