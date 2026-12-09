using System.Text.Json.Nodes;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>打开请求的文件代理接线（tasks 2.3）：三态 × 配置组合与关闭模式占位形状。</summary>
public class FileProxyRequestTests
{
    static StorageRoots Roots(string tag) =>
        new(null, Path.Combine(Path.GetTempPath(), $"next-proxy-req-{tag}-{Guid.NewGuid():N}"));

    static JsonObject Request(FileProxySettings? settings)
    {
        var json = LogFileLoader.BuildRequest(@"C:\logs\a.log", Roots("req"), OpenEncoding.Auto, settings);
        return JsonNode.Parse(json)!.AsObject();
    }

    [Fact]
    public void DefaultsToOffWithFixedPlaceholderShape()
    {
        var root = Request(null);
        Assert.Equal("Off", root["mode"]!.GetValue<string>());
        var proxy = root["proxy"]!.AsObject();
        Assert.Equal("logcat-next-fileproxy", proxy["pipeName"]!.GetValue<string>());
        Assert.Equal("logcat-next-fileproxy.exe", proxy["launchFile"]!.GetValue<string>());
        Assert.Equal(3000, proxy["launchTimeoutMs"]!.GetValue<int>());
        Assert.False(proxy.ContainsKey("launchArgs"));
    }

    [Fact]
    public void OffPlaceholderDoesNotFollowSettings()
    {
        // 大小写变体不是合法三态取值，回退关闭后形状必须保持固定占位。
        var root = Request(new FileProxySettings
        {
            Mode = "On",
            PipeName = "custom-pipe",
            LaunchFile = @"C:\custom.exe",
        });
        Assert.Equal("Off", root["mode"]!.GetValue<string>());
        Assert.Equal("logcat-next-fileproxy", root["proxy"]!["pipeName"]!.GetValue<string>());
        Assert.Equal("logcat-next-fileproxy.exe", root["proxy"]!["launchFile"]!.GetValue<string>());
    }

    [Fact]
    public void OnInjectsSettingsAndRawTemplateTokens()
    {
        var root = Request(new FileProxySettings
        {
            Mode = "on",
            PipeName = "my-proxy",
            LaunchFile = @"C:\tools\proxy.exe",
            LaunchArgs = "--serve {pipe} --flag",
            LaunchTimeoutMs = 7000,
        });
        Assert.Equal("On", root["mode"]!.GetValue<string>());
        var proxy = root["proxy"]!.AsObject();
        Assert.Equal("my-proxy", proxy["pipeName"]!.GetValue<string>());
        Assert.Equal(@"C:\tools\proxy.exe", proxy["launchFile"]!.GetValue<string>());
        Assert.Equal(7000, proxy["launchTimeoutMs"]!.GetValue<int>());
        Assert.Equal(
            ["--serve", "{pipe}", "--flag"],
            proxy["launchArgs"]!.AsArray().Select(node => node!.GetValue<string>()));
    }

    [Fact]
    public void AutoModeIsForwarded()
    {
        var root = Request(new FileProxySettings
        {
            Mode = "auto",
            PipeName = "my-proxy",
            LaunchFile = "",
        });
        Assert.Equal("Auto", root["mode"]!.GetValue<string>());
        Assert.Equal("", root["proxy"]!["launchFile"]!.GetValue<string>());
        Assert.Equal(
            FileProxyConfig.DefaultLaunchTimeoutMs,
            root["proxy"]!["launchTimeoutMs"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\bad\pipe")]
    public void IncompleteOrInvalidPipeFallsBackToOff(string? pipeName)
    {
        var root = Request(new FileProxySettings { Mode = "on", PipeName = pipeName });
        Assert.Equal("Off", root["mode"]!.GetValue<string>());
        Assert.Equal("logcat-next-fileproxy", root["proxy"]!["pipeName"]!.GetValue<string>());
    }

    [Fact]
    public void ManualOnlyModeSendsEmptyLaunchFile()
    {
        var root = Request(new FileProxySettings
        {
            Mode = "on",
            PipeName = "manual-pipe",
            LaunchFile = "",
            LaunchArgs = "",
        });
        Assert.Equal("On", root["mode"]!.GetValue<string>());
        Assert.Equal("manual-pipe", root["proxy"]!["pipeName"]!.GetValue<string>());
        Assert.Equal("", root["proxy"]!["launchFile"]!.GetValue<string>());
        Assert.False(root["proxy"]!.AsObject().ContainsKey("launchArgs"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveTimeoutFallsBackToDefault(int? timeout)
    {
        var root = Request(new FileProxySettings
        {
            Mode = "on",
            PipeName = "my-proxy",
            LaunchFile = @"C:\proxy.exe",
            LaunchTimeoutMs = timeout,
        });
        Assert.Equal(
            FileProxyConfig.DefaultLaunchTimeoutMs,
            root["proxy"]!["launchTimeoutMs"]!.GetValue<int>());
    }
}
