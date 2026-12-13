using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// DLT 文件端到端装载（本 change 任务 6.2 数据面替代：无真实 .dlt 样本，以合成字节内嵌构造）。
/// 覆盖：描述符格式与列集、解码警告计数、规范文本行呈现、引擎侧正文过滤。
/// 解码与层序细节由引擎侧单测把关（crates/core dlt tests）；此处验证 next 的接线契约。
/// 前置：cargo build（或 logcore/target/debug/logcore.dll 在位）。
/// </summary>
public class DltFileLoadIT
{
    // ── 合成 DLT 字节（与 crates/core/src/format/dlt/gen.rs 的 verbose 形态一致）──

    const string Apid = "DAPP";
    const string Ctid = "DCTX";

    static byte[] Storage(uint seconds, int micros)
    {
        var v = new List<byte> { 0x44, 0x4C, 0x54, 0x01 };
        v.AddRange(BitConverter.GetBytes(seconds));
        v.AddRange(BitConverter.GetBytes(micros));
        v.AddRange(Encoding.ASCII.GetBytes("ECU1"));
        return v.ToArray();
    }

    static byte[] StrParam(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var v = new List<byte>(BitConverter.GetBytes(0x0000_0200u));
        v.AddRange(BitConverter.GetBytes((ushort)bytes.Length));
        v.AddRange(bytes);
        return v.ToArray();
    }

    /// <summary>verbose 日志记录：v1 + UEH，无 Extra，msbf=false。</summary>
    static byte[] LogRecord(uint seconds, byte mcnt, byte mtin, string message)
    {
        var payload = StrParam(message);
        byte msin = (byte)(1 | (0 << 1) | (mtin << 4));   // verbose=1, mstp=0(log), mtin 取 bits4–7
        var len = 4 + 10 + payload.Length;                 // std head + UEH(10) + payload
        var v = new List<byte>();
        v.AddRange(Storage(seconds, 0));
        v.Add(0x21);                                       // htyp: v1 | UEH
        v.Add(mcnt);
        v.Add((byte)(len >> 8));
        v.Add((byte)(len & 0xFF));
        v.Add(msin);
        v.Add(1);                                          // noar
        var a = new byte[4];
        Encoding.ASCII.GetBytes(Apid, a);
        v.AddRange(a);
        var c = new byte[4];
        Encoding.ASCII.GetBytes(Ctid, c);
        v.AddRange(c);
        v.AddRange(payload);
        return v.ToArray();
    }

    /// <summary>损坏记录：魔数在、标准头 len=0（层序不可信）+ 垃圾，触发 DLT_RECORD_SKIPPED。</summary>
    static byte[] CorruptRecord()
    {
        var v = new List<byte>();
        v.AddRange(Storage(0, 0));
        v.AddRange([0x20, 0x01, 0x00, 0x00]);
        v.AddRange(Encoding.ASCII.GetBytes("garbage!"));
        return v.ToArray();
    }

    static string WriteSample()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-dlt-it-{Guid.NewGuid():N}.dlt");
        using var fs = File.Create(path);
        // 三条不同级别日志（mtin：1=fatal 2=error 4=info）+ 一条损坏（警告源）
        foreach (var (seconds, mtin, message) in new[] {
            (1_700_000_000u, (byte)4, "engine ready"),
            (1_700_000_001u, (byte)2, "sensor lost"),
            (1_700_000_002u, (byte)1, "shutdown now"),
        })
        {
            fs.Write(LogRecord(seconds, (byte)(mtin + 10), mtin, message));
        }
        fs.Write(CorruptRecord());
        return path;
    }

    // ── 装载辅助（同 LogcoreQueryTests 形态）──

    static async Task<LoadedSource> LoadAsync(string path)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"next-dlt-it-{Guid.NewGuid():N}");
        var sidecarDir = Path.Combine(tempDir, "sidecar");
        Directory.CreateDirectory(sidecarDir);
        var request = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = "Auto",
            ["path"] = Path.GetFullPath(path),
            ["proxy"] = new JsonObject
            {
                ["pipeName"] = $"next-dlt-it-{Guid.NewGuid():N}",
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
        return loaded;
    }

    sealed class LoadedSource(LogcoreSource source, string path, string tempDir) : IDisposable
    {
        public LogcoreSource Source { get; } = source;

        public void Dispose()
        {
            Source.Dispose();
            TryDelete(path);
            TryDelete(tempDir);
        }

        static void TryDelete(string target)
        {
            try
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                }
                else if (File.Exists(target))
                {
                    File.Delete(target);
                }
            }
            catch (Exception)
            {
                // 清理残留失败不影响断言
            }
        }
    }

    // ── 断言 ──

    [Fact]
    public async Task DescriptorDeclaresDltWithTwelveColumnPool()
    {
        using var ctx = await LoadAsync(WriteSample());
        var descriptor = ctx.Source.GetDescriptor();

        Assert.Equal("Dlt", descriptor.Format);
        Assert.Equal(
            ["time", "timestamp", "ecu", "session", "mcnt", "noar",
                "type", "subtype", "apid", "ctid", "level", "message"],
            descriptor.Columns.Select(c => c.Id).ToArray());
        // 缺省可见八列：session / mcnt / noar / level 缺省隐藏（本 change D7）
        Assert.Equal(
            ["time", "timestamp", "ecu", "type", "subtype", "apid", "ctid", "message"],
            descriptor.Columns.Where(c => c.DefaultVisible).Select(c => c.Id).ToArray());
        Assert.Equal("column.payload", descriptor.Columns.Single(c => c.Id == "message").LabelKey);
        Assert.Equal(140u, descriptor.Columns.Single(c => c.Id == "timestamp").Width);
        Assert.Equal(3ul, ctx.Source.RowCount());
    }

    /// <summary>损坏记录触发跳过警告，成功记录不受影响。</summary>
    [Fact]
    public async Task CorruptRecordSurfacesSkippedWarning()
    {
        using var ctx = await LoadAsync(WriteSample());
        var descriptor = ctx.Source.GetDescriptor();

        var skipped = Assert.Single(descriptor.Warnings, w => w.Code == "DLT_RECORD_SKIPPED");
        Assert.Equal(1ul, skipped.Count);
        Assert.DoesNotContain(descriptor.Warnings, w => w.Code == "DLT_TRUNCATED");
    }

    /// <summary>解码产物重走文本解析后按列填充：时间、八个 DLT 头部字段与消息各列就位。</summary>
    [Fact]
    public async Task RowsPresentDecodedCanonicalLines()
    {
        using var ctx = await LoadAsync(WriteSample());

        var rows = ctx.Source.GetPage(0, 10);
        Assert.Equal([0u, 1u, 2u], rows.Select(r => r.Ord));
        Assert.StartsWith("2023-11-14", rows[0].Time);
        Assert.Equal("engine ready", rows[0].Message);
        Assert.Equal("ECU1", rows[0].Ecu);
        // DLT 时间戳为 `秒.微秒`（微秒六位零填充，本 change D11）
        Assert.Matches(@"^\d+\.\d{6}$", rows[0].Timestamp);
        Assert.Null(rows[0].Session);
        Assert.Equal((byte)14, rows[0].MessageCounter);
        Assert.Equal((byte)1, rows[0].Noar);
        Assert.Equal("log", rows[0].TypeName);
        Assert.Equal("info", rows[0].SubtypeName);
        Assert.Equal("DAPP", rows[0].Apid);
        Assert.Equal("DCTX", rows[0].Ctid);
        Assert.Equal((byte)3, rows[0].Level);
        Assert.Equal("error", rows[1].SubtypeName);
        Assert.Equal((byte)5, rows[1].Level);
        Assert.Equal("sensor lost", rows[1].Message);
        Assert.Equal("fatal", rows[2].SubtypeName);
        Assert.Equal((byte)6, rows[2].Level);
        Assert.Equal("shutdown now", rows[2].Message);
        // 解码型格式的「源记录原文」= 解码后的规范文本行（spec 口径）
        var raw = Encoding.UTF8.GetString(rows[0].Raw);
        Assert.StartsWith("2023-11-14 22:13:20", raw);
        Assert.Contains("[ECU1] [-] [14] [1]", raw);
        Assert.Contains("[DAPP] [DCTX]", raw);
        Assert.Contains("[log]", raw);
        Assert.Contains("[info]", raw);
        Assert.EndsWith("engine ready", raw);
    }

    /// <summary>引擎侧正文过滤在 DLT 源上生效（spec message-filter：解码产物重走文本解析）。</summary>
    [Fact]
    public async Task MessageFilterMatchesDecodedText()
    {
        using var ctx = await LoadAsync(WriteSample());
        using var query = ctx.Source.OpenQuery(
            """{"msg":{"values":["sensor"],"op":"or","case":false}}""");

        Assert.Equal(1ul, query.RowCount);
        var page = query.GetPage(0, 5);
        Assert.Equal([1u], page.Rows.Select(r => r.Ord));
    }
}
