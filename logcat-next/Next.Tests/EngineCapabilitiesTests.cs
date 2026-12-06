using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 能力模型与解析单测（tasks 2.2）：能力齐全、缺 encodingOverride、缺 contextWindow、
/// 调用失败 / 解析失败按未知降级；真 dll 实测两能力均为支持。
/// </summary>
public class EngineCapabilitiesTests
{
    const string FullJson = """
        {"abiVersion":"2","engineVersion":"0.1.9","capabilities":["contextWindow","encodingOverride"]}
        """;

    [Fact]
    public void ParseFullCapabilitiesSupportsBoth()
    {
        var caps = EngineCapabilities.Parse(FullJson);
        Assert.Equal(CapabilitySupport.Supported, caps.EncodingOverride);
        Assert.Equal(CapabilitySupport.Supported, caps.ContextWindow);
        Assert.Equal("2", caps.AbiVersion);
        Assert.Equal("0.1.9", caps.EngineVersion);
    }

    [Fact]
    public void ParseMissingEncodingOverrideIsUnsupported()
    {
        var caps = EngineCapabilities.Parse(
            """{"abiVersion":"2","capabilities":["contextWindow"]}""");
        Assert.Equal(CapabilitySupport.Unsupported, caps.EncodingOverride);
        Assert.Equal(CapabilitySupport.Supported, caps.ContextWindow);
    }

    [Fact]
    public void ParseMissingContextWindowIsUnsupported()
    {
        var caps = EngineCapabilities.Parse(
            """{"abiVersion":"2","capabilities":["encodingOverride"]}""");
        Assert.Equal(CapabilitySupport.Supported, caps.EncodingOverride);
        Assert.Equal(CapabilitySupport.Unsupported, caps.ContextWindow);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("[]")]
    [InlineData("""{"capabilities":"contextWindow"}""")]
    [InlineData("""{"abiVersion":2}""")]
    public void ParseMalformedFallsBackToUnknown(string json)
    {
        var caps = EngineCapabilities.Parse(json);
        Assert.Equal(CapabilitySupport.Unknown, caps.EncodingOverride);
        Assert.Equal(CapabilitySupport.Unknown, caps.ContextWindow);
        Assert.Null(caps.AbiVersion);
        Assert.Null(caps.EngineVersion);
    }

    [Fact]
    public void UnknownInstanceIsUnknown()
    {
        Assert.Equal(CapabilitySupport.Unknown, EngineCapabilities.Unknown.EncodingOverride);
        Assert.Equal(CapabilitySupport.Unknown, EngineCapabilities.Unknown.ContextWindow);
    }

    [Fact]
    public void ProbeRealEngineReportsBothSupported()
    {
        var exports = LogcoreLibrary.Load();
        var caps = EngineCapabilities.Probe(exports);
        Assert.Equal(CapabilitySupport.Supported, caps.EncodingOverride);
        Assert.Equal(CapabilitySupport.Supported, caps.ContextWindow);
        Assert.NotNull(caps.AbiVersion);
        Assert.NotNull(caps.EngineVersion);
    }
}
