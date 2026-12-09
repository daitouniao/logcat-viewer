using Next.App.Services;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>文件代理判据（tasks 2.2）：三态解析、管道名校验与命令预览拼装。</summary>
public class FileProxyConfigTests
{
    [Theory]
    [InlineData("off", FileProxyMode.Off)]
    [InlineData("on", FileProxyMode.On)]
    [InlineData("auto", FileProxyMode.Auto)]
    [InlineData("OFF", FileProxyMode.Off)]
    [InlineData("ON", FileProxyMode.Off)]
    [InlineData("On ", FileProxyMode.Off)]
    [InlineData(" auto", FileProxyMode.Off)]
    [InlineData("", FileProxyMode.Off)]
    [InlineData(null, FileProxyMode.Off)]
    public void ModeParsingOnlyAcceptsExactLowercase(string? raw, FileProxyMode expected)
    {
        Assert.Equal(expected, FileProxyConfig.ParseMode(raw));
    }

    [Fact]
    public void ModeMapsToEngineWireValues()
    {
        Assert.Equal("Off", FileProxyMode.Off.ToWire());
        Assert.Equal("On", FileProxyMode.On.ToWire());
        Assert.Equal("Auto", FileProxyMode.Auto.ToWire());
    }

    [Fact]
    public void InitialModeDefaultsToAutoWithoutSavedConfiguration()
    {
        Assert.Equal(FileProxyMode.Auto, FileProxyConfig.InitialMode(null));
    }

    [Theory]
    [InlineData("on", FileProxyMode.On)]
    [InlineData("auto", FileProxyMode.Auto)]
    [InlineData("off", FileProxyMode.Off)]
    [InlineData("On", FileProxyMode.Off)]
    [InlineData("", FileProxyMode.Off)]
    [InlineData(null, FileProxyMode.Off)]
    public void InitialModeFollowsSavedMode(string? savedMode, FileProxyMode expected)
    {
        Assert.Equal(
            expected,
            FileProxyConfig.InitialMode(new FileProxySettings { Mode = savedMode }));
    }

    [Theory]
    [InlineData("logcat-fileproxy")]
    [InlineData("proxy")]
    [InlineData("a b")]
    public void ValidPipeNamesAccepted(string pipeName)
    {
        Assert.True(FileProxyConfig.IsValidPipeName(pipeName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\.\pipe\proxy")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    public void InvalidPipeNamesRejected(string? pipeName)
    {
        Assert.False(FileProxyConfig.IsValidPipeName(pipeName));
    }

    [Fact]
    public void PipeNameLengthBoundaryAccountsForDerivedSuffix()
    {
        var max = FileProxyConfig.MaxBasePipeNameLength;
        Assert.True(FileProxyConfig.IsValidPipeName(new string('p', max)));
        Assert.False(FileProxyConfig.IsValidPipeName(new string('p', max + 1)));
    }

    [Theory]
    [InlineData(FileProxyMode.Off, null, true)]
    [InlineData(FileProxyMode.Off, @"C:\bad", true)]
    [InlineData(FileProxyMode.On, "valid-pipe", true)]
    [InlineData(FileProxyMode.Auto, "valid-pipe", true)]
    [InlineData(FileProxyMode.On, null, false)]
    [InlineData(FileProxyMode.On, "", false)]
    [InlineData(FileProxyMode.On, "   ", false)]
    [InlineData(FileProxyMode.Auto, @"C:\bad", false)]
    [InlineData(FileProxyMode.Auto, "a/b", false)]
    public void ConfigurationValidityFollowsModeAndPipeName(
        FileProxyMode mode, string? pipeName, bool expected)
    {
        Assert.Equal(expected, FileProxyConfig.IsConfigurationValid(mode, pipeName));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0L, false)]
    [InlineData(FileProxyConfig.HugeFileThreshold - 1, false)]
    [InlineData(FileProxyConfig.HugeFileThreshold, true)]
    [InlineData(FileProxyConfig.HugeFileThreshold + 1, true)]
    public void HugeFileConfirmationBoundary(long? estimatedSize, bool expected)
    {
        Assert.Equal(expected, FileProxyConfig.NeedsHugeFileConfirm(estimatedSize));
    }

    [Fact]
    public void TokenizeKeepsPlaceholderAndQuotedSpaces()
    {
        var tokens = FileProxyConfig.TokenizeArgs("""--serve "C:\my logs" {pipe}""");
        Assert.Equal<IEnumerable<string>>(["--serve", @"C:\my logs", "{pipe}"], tokens);
    }

    [Fact]
    public void PreviewReplacesPlaceholderWithQuotedPipeName()
    {
        var preview = FileProxyConfig.BuildPreviewArgs("--serve {pipe}", "my proxy");
        Assert.Equal("--serve \"my proxy\"", preview);
    }

    [Fact]
    public void PreviewAppendsPipeWhenTemplateHasNoPlaceholder()
    {
        var preview = FileProxyConfig.BuildPreviewArgs("--serve C:\\logs", "my-proxy");
        Assert.Equal("--serve C:\\logs --pipe my-proxy", preview);
    }

    [Fact]
    public void PreviewQuotesExecutableWithSpaces()
    {
        var preview = FileProxyConfig.BuildPreviewCommand(
            @"C:\Program Files\proxy\proxy.exe",
            "--serve {pipe}",
            "my proxy");
        Assert.Equal("\"C:\\Program Files\\proxy\\proxy.exe\" --serve \"my proxy\"", preview);
    }

    [Fact]
    public void PreviewRefreshesWithCurrentValues()
    {
        var first = FileProxyConfig.BuildPreviewCommand(@"C:\proxy.exe", "", "pipe-a");
        var second = FileProxyConfig.BuildPreviewCommand(@"C:\proxy.exe", "", "pipe-b");
        Assert.Equal(@"C:\proxy.exe --pipe pipe-a", first);
        Assert.Equal(@"C:\proxy.exe --pipe pipe-b", second);
    }

    [Fact]
    public void EngineTokensKeepTemplateRawWithoutSubstitution()
    {
        var tokens = FileProxyConfig.TokenizeArgs("--serve {pipe}");
        Assert.Equal<IEnumerable<string>>(["--serve", "{pipe}"], tokens);
    }
}
