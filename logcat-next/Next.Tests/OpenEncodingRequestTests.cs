using System.Text.Json;
using System.Text.Json.Nodes;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 显式编码打开请求（tasks 3.1/3.4）：Auto 省略字段、非 Auto 写入 <c>options.encoding</c>、
/// 仅文件源生效的形状（File 源）；状态栏编码段映射与未知值不显示。
/// </summary>
public class OpenEncodingRequestTests
{
    static StorageRoots Roots(string tag)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"next-enc-{tag}-{Guid.NewGuid():N}");
        return new StorageRoots(null, temp);
    }

    static string OptionsOf(string requestJson)
    {
        using var doc = JsonDocument.Parse(requestJson);
        var root = doc.RootElement;
        Assert.Equal("File", root.GetProperty("kind").GetString());
        return root.GetProperty("options").GetRawText();
    }

    [Fact]
    public void AutoOmitsEncodingField()
    {
        var json = LogFileLoader.BuildRequest("a.log", Roots("auto"));
        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.GetProperty("options").TryGetProperty("encoding", out _));
    }

    [Fact]
    public void DefaultParameterIsAuto()
    {
        var json = LogFileLoader.BuildRequest("a.log", Roots("default"));
        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.GetProperty("options").TryGetProperty("encoding", out _));
    }

    [Theory]
    [InlineData(OpenEncoding.Utf8, "Utf8")]
    [InlineData(OpenEncoding.Gbk, "Gbk")]
    [InlineData(OpenEncoding.Utf16Le, "Utf16Le")]
    [InlineData(OpenEncoding.Utf16Be, "Utf16Be")]
    public void NonAutoWritesEncodingField(OpenEncoding encoding, string wire)
    {
        var json = LogFileLoader.BuildRequest("a.log", Roots("wire"), encoding);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(wire, doc.RootElement.GetProperty("options").GetProperty("encoding").GetString());
    }

    [Fact]
    public void OptionsShapeKeepsTempAndSidecar()
    {
        var json = LogFileLoader.BuildRequest("a.log", Roots("shape"), OpenEncoding.Gbk);
        var options = OptionsOf(json);
        Assert.Contains("tempDir", options);
        Assert.Contains("sidecar", options);
        Assert.Contains("\"encoding\":\"Gbk\"", options);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Weird")]
    [InlineData("Auto")]
    public void UnknownOrMissingWireProducesNoStatusSuffix(string? wire)
    {
        Assert.Null(EncodingLabels.StatusSuffix(wire, AssetLoc("zh-CN")));
    }

    [Theory]
    [InlineData("Utf8")]
    [InlineData("Gbk")]
    [InlineData("Utf16Le")]
    [InlineData("Utf16Be")]
    public void KnownWireProducesLocalizedSuffixInBothLanguages(string wire)
    {
        // AGENTS.md 口径：Loc.* 双语各「生成 + 断言」一遍
        var zh = EncodingLabels.StatusSuffix(wire, AssetLoc("zh-CN"));
        var en = EncodingLabels.StatusSuffix(wire, AssetLoc("en"));
        Assert.NotNull(zh);
        Assert.NotNull(en);
        Assert.Contains("·", zh);
        Assert.Contains("·", en);
    }

    [Fact]
    public void StatusSuffixUsesLocalizedLabelsFromAssets()
    {
        var zh = EncodingLabels.StatusSuffix("Gbk", AssetLoc("zh-CN"));
        var en = EncodingLabels.StatusSuffix("Gbk", AssetLoc("en"));
        Assert.Contains("GBK", zh);
        Assert.Contains("GBK", en);
    }

    static LocalizationService AssetLoc(string culture)
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        return new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new OpenEncodingRequestTestsSettings(),
            () => culture);
    }

    sealed class OpenEncodingRequestTestsSettings : ISettingsService
    {
        public string? Lang { get; private set; }
        public void SetLanguage(string langCode) => Lang = langCode;
    }
}

/// <summary>记录上下文读取（tasks 4.3）：默认窗口、排序、锚点高亮、失败降级（design D3/D4）。</summary>
public class RecordContextReaderTests
{
    sealed class FakeFetcher : IContextFetcher
    {
        public long? LastAnchor { get; private set; }
        public int? LastBefore { get; private set; }
        public int? LastAfter { get; private set; }
        public LogcorePageRow[]? Result { get; set; }
        public Exception? Failure { get; set; }

        public LogcorePageRow[] GetContext(long anchor, int before, int after)
        {
            LastAnchor = anchor;
            LastBefore = before;
            LastAfter = after;
            if (Failure is { } failure)
            {
                throw failure;
            }
            return Result ?? [];
        }
    }

    static LogcorePageRow Row(uint ord, string text) => new()
    {
        Ord = ord,
        Raw = System.Text.Encoding.UTF8.GetBytes(text),
    };

    [Fact]
    public void UsesDefaultTenTenWindow()
    {
        var fetcher = new FakeFetcher { Result = [Row(5, "anchor")] };
        var reader = new RecordContextReader(fetcher);
        var result = reader.Read(5);
        Assert.True(result.Available);
        Assert.Equal(10, fetcher.LastBefore);
        Assert.Equal(10, fetcher.LastAfter);
        Assert.Equal(5, fetcher.LastAnchor);
    }

    [Fact]
    public void LinesAreAscendingWithZeroBasedNumbers()
    {
        var fetcher = new FakeFetcher
        {
            Result = [Row(12, "b"), Row(10, "a"), Row(11, "mid")],
        };
        var result = new RecordContextReader(fetcher).Read(11);
        // 行号 = 行 Ord 原值（0 基，对齐 `#` 列口径；本 change 任务 4.1）
        Assert.Equal([10, 11, 12], result.Lines.Select(l => l.LineNumber));
        Assert.Equal(["a", "mid", "b"], result.Lines.Select(l => l.Text));
    }

    [Fact]
    public void AnchorLineIsHighlighted()
    {
        var fetcher = new FakeFetcher
        {
            Result = [Row(9, "before"), Row(10, "anchor"), Row(11, "after")],
        };
        var result = new RecordContextReader(fetcher).Read(10);
        Assert.Equal(
            [false, true, false],
            result.Lines.Select(l => l.IsAnchor));
        Assert.Equal("anchor", result.Lines.Single(l => l.IsAnchor).Text);
    }

    [Fact]
    public void EmptyWindowStaysAvailable()
    {
        var fetcher = new FakeFetcher { Result = [] };
        var result = new RecordContextReader(fetcher).Read(999);
        Assert.True(result.Available);
        Assert.Empty(result.Lines);
    }

    [Fact]
    public void FetchFailureDegradesToUnavailable()
    {
        var fetcher = new FakeFetcher { Failure = new InvalidOperationException("boom") };
        var result = new RecordContextReader(fetcher).Read(3);
        Assert.False(result.Available);
        Assert.Empty(result.Lines);
    }
}
