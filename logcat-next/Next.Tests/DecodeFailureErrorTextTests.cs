using System.Text.Json;
using Xunit;
using Next.App.Storage;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// DLT 解码失败错误文案（本 change 任务 4.3 / design D7）：错误码表与引擎对齐（21 =
/// DLT_DECODE_FAILED，params 含 offset）、专属本地化键双语在位、未识别码仍走通用兜底。
/// 装载失败的完整驱动在冒烟覆盖（需真实引擎与损坏样本）。
/// </summary>
public class DecodeFailureErrorTextTests
{
    [Fact]
    public void ErrorCodeMatchesEngine()
    {
        Assert.Equal(21, LogcoreErrorCodes.DltDecodeFailed);
        Assert.Equal("DLT_DECODE_FAILED", LogcoreErrorCodes.Name(LogcoreErrorCodes.DltDecodeFailed));
    }

    [Fact]
    public void DedicatedErrorKeyExistsInBothLanguages()
    {
        var zh = LoadAssetStrings("Strings.zh-CN.json");
        var en = LoadAssetStrings("Strings.en.json");

        Assert.True(zh.TryGetValue("Error.Load.DltDecodeFailed", out var zhText) && zhText.Length > 0);
        Assert.True(en.TryGetValue("Error.Load.DltDecodeFailed", out var enText) && enText.Length > 0);
    }

    /// <summary>既有通用兜底键仍在：未识别错误码继续走 Error.LoadFailed（本 change D7）。</summary>
    [Fact]
    public void GenericFallbackKeyStillExists()
    {
        var zh = LoadAssetStrings("Strings.zh-CN.json");

        Assert.True(zh.ContainsKey("Error.LoadFailed"));
    }

    [Fact]
    public void OffsetParamSurfacesFromException()
    {
        var parameters = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["offset"] = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("12345"),
        };
        var error = new LogcoreException(LogcoreErrorCodes.DltDecodeFailed, parameters);

        Assert.Equal(LogcoreErrorCodes.DltDecodeFailed, error.Code);
        Assert.True(error.Params.TryGetValue("offset", out var offset));
        Assert.Equal(12345, offset.GetInt64());
    }

    /// <summary>直接读源码 Assets 下的语言文件（LoadStrings 面向输出目录 Strings\ 子目录，不适配测试路径）。</summary>
    static IReadOnlyDictionary<string, string> LoadAssetStrings(string fileName)
    {
        var path = Path.Combine(
            Path.GetDirectoryName(typeof(DecodeFailureErrorTextTests).Assembly.Location) ?? ".",
            "..", "..", "..", "..", "Next.App", "Assets", fileName);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.GetFullPath(path)))
            ?? new Dictionary<string, string>();
    }
}
