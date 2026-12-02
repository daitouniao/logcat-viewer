using System.Text.Json;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>采集请求组装（tasks 2.2）：设备源、序列号与临时目录的形状。</summary>
public class CaptureInteropTests
{
    [Fact]
    public void CaptureRequestHasDeviceAndTempDir()
    {
        var json = LogcoreCaptureRequest.Build("SER123", @"C:\tmp\capture");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("Device", root.GetProperty("kind").GetString());
        Assert.Equal("Auto", root.GetProperty("mode").GetString());
        Assert.Equal("SER123", root.GetProperty("device").GetProperty("serial").GetString());
        Assert.Equal(@"C:\tmp\capture", root.GetProperty("options").GetProperty("tempDir").GetString());
    }

    [Theory]
    [InlineData("", "dir")]
    [InlineData("serial", "")]
    public void CaptureRequestRejectsMissingInput(string serial, string tempDir)
    {
        Assert.ThrowsAny<ArgumentException>(() => LogcoreCaptureRequest.Build(serial, tempDir));
    }

    [Fact]
    public void CaptureCommandIsThreadtime()
    {
        Assert.Equal("logcat -v threadtime", LogcoreCaptureRequest.LogcatCommand);
        Assert.Equal("logcat -c", LogcoreCaptureRequest.ClearCommand);
    }
}
