using System.Text;
using System.Text.Json;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 显式编码打开与上下文窗口端到端（tasks 3.3/4.3，真 dll）：
/// GBK / UTF-16LE / UTF-16BE 显式装载与回执编码、Auto 省略装载、
/// 上下文窗口默认收缩 / 首末行边界 / 越界空页。
/// </summary>
public class ExplicitEncodingOpenIT
{
    static StorageRoots Roots()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"next-enc-it-{Guid.NewGuid():N}");
        return new StorageRoots(null, temp);
    }

    static async Task<LogLoadOutcome> LoadAsync(string path, OpenEncoding encoding)
    {
        return await LogFileLoader.LoadAsync(
            Path.GetFullPath(path), Roots(), onLoaded: null,
            CancellationToken.None, progress: null, encoding: encoding);
    }

    static string FirstRowText(LogcoreSource source)
    {
        var rows = source.GetPage(0, 1);
        Assert.NotEmpty(rows);
        return Encoding.UTF8.GetString(rows[0].Raw);
    }

    /// <summary>
    /// 合成 GBK 文件：前段 ASCII，尾行含 GBK 中文。
    /// GBK 字节手工给出（.NET 无 936 代码页时不依赖 CodePagesEncodingProvider）：
    /// 「中文内容」= D6 D0 CE C4 C4 DA C8 DD。
    /// </summary>
    static string WriteGbkFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-gbk-it-{Guid.NewGuid():N}.log");
        using var fs = File.Create(path);
        fs.Write("12-06 09:00:00.000 100/200 Tag1 ascii head\n"u8.ToArray());
        fs.Write("12-06 09:00:01.000 100/200 Tag1 GBK"u8.ToArray());
        fs.Write(new byte[] { 0xD6, 0xD0, 0xCE, 0xC4, 0xC4, 0xDA, 0xC8, 0xDD });
        fs.Write("\n"u8.ToArray());
        return path;
    }

    static string WriteUtf16File(bool bigEndian)
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-u16-it-{Guid.NewGuid():N}.log");
        var text = "alpha line\nbeta 中文\n";
        var bytes = bigEndian ? Encoding.BigEndianUnicode.GetBytes(text) : Encoding.Unicode.GetBytes(text);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task ExplicitGbkLoadsAndReportsGbk()
    {
        var path = WriteGbkFile();
        try
        {
            var outcome = await LoadAsync(path, OpenEncoding.Gbk);
            using var _ = outcome.Source;
            Assert.Equal("Gbk", outcome.Descriptor.Encoding);
            Assert.Equal(2ul, outcome.Rows);
            var tail = Encoding.UTF8.GetString(outcome.Source.GetPage(1, 1)[0].Raw);
            Assert.Contains("GBK中文内容", tail);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AutoStillLoadsGbkFile()
    {
        var path = WriteGbkFile();
        try
        {
            var outcome = await LoadAsync(path, OpenEncoding.Auto);
            using var _ = outcome.Source;
            // Auto 路径不携带编码字段，引擎自行判定；只断言装载成功且行数正确
            Assert.Equal(2ul, outcome.Rows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ExplicitUtf16LeLoadsAndNormalizes()
    {
        var path = WriteUtf16File(bigEndian: false);
        try
        {
            var outcome = await LoadAsync(path, OpenEncoding.Utf16Le);
            using var _ = outcome.Source;
            Assert.Equal("Utf16Le", outcome.Descriptor.Encoding);
            Assert.Equal(2ul, outcome.Rows);
            Assert.Contains("alpha line", FirstRowText(outcome.Source));
            var row1 = Encoding.UTF8.GetString(outcome.Source.GetPage(1, 1)[0].Raw);
            Assert.Contains("beta 中文", row1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ExplicitUtf16BeLoadsAndNormalizes()
    {
        var path = WriteUtf16File(bigEndian: true);
        try
        {
            var outcome = await LoadAsync(path, OpenEncoding.Utf16Be);
            using var _ = outcome.Source;
            Assert.Equal("Utf16Be", outcome.Descriptor.Encoding);
            Assert.Equal(2ul, outcome.Rows);
            Assert.Contains("alpha line", FirstRowText(outcome.Source));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── 上下文窗口端到端 ──

    static string WriteNumberedFile(int lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"next-ctx-it-{Guid.NewGuid():N}.log");
        using var writer = new StreamWriter(path, append: false, Encoding.UTF8);
        for (var i = 0; i < lines; i++)
        {
            writer.Write($"12-06 09:00:{i / 60:D2}.{i % 60:D6} 100/200 Tag line-{i}\n");
        }
        return path;
    }

    static async Task<LogcoreSource> LoadPlainAsync(string path)
    {
        var outcome = await LoadAsync(path, OpenEncoding.Auto);
        return outcome.Source;
    }

    [Fact]
    public async Task ContextReturnsTwentyOneRowsWithAnchorHighlight()
    {
        var path = WriteNumberedFile(100);
        try
        {
            using var source = await LoadPlainAsync(path);
            var reader = new RecordContextReader(source);
            var result = reader.Read(50);
            Assert.True(result.Available);
            Assert.Equal(21, result.Lines.Count);
            // 行号 = 行 Ord 原值（0 基，本 change 任务 4.1）
            Assert.Equal(40, result.Lines[0].LineNumber);
            Assert.Equal(60, result.Lines[^1].LineNumber);
            var anchors = result.Lines.Where(l => l.IsAnchor).ToArray();
            Assert.Single(anchors);
            Assert.Equal(50, anchors[0].LineNumber);
            Assert.Contains("line-50", anchors[0].Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ContextClampsAtDocumentHeadAndTail()
    {
        var path = WriteNumberedFile(100);
        try
        {
            using var source = await LoadPlainAsync(path);
            var reader = new RecordContextReader(source);
            var head = reader.Read(0);
            Assert.True(head.Available);
            Assert.Equal(11, head.Lines.Count);
            Assert.Equal(0, head.Lines[0].LineNumber);

            var tail = reader.Read(99);
            Assert.True(tail.Available);
            Assert.Equal(11, tail.Lines.Count);
            Assert.Equal(99, tail.Lines[^1].LineNumber);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ContextBeyondEndStaysAvailableWithNoLines()
    {
        var path = WriteNumberedFile(10);
        try
        {
            using var source = await LoadPlainAsync(path);
            var reader = new RecordContextReader(source);
            var result = reader.Read(5000);
            Assert.True(result.Available);
            Assert.Empty(result.Lines);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
