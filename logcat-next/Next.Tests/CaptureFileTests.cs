using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>失败兜底复制与另存为（tasks 5.3/6.3）：副本内容、清理与保存顺序。</summary>
public class CaptureFileTests
{
    static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"next-cap-file-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void CaptureDiskErrorFallsBackToCopy()
    {
        var dir = NewTempDir();
        try
        {
            var capture = Path.Combine(dir, "capture.log");
            File.WriteAllText(capture, "line-1\nline-2\n");

            var copy = CaptureFallback.CopyToTemp(capture, Path.Combine(dir, "recover"));

            Assert.NotEqual(capture, copy);
            Assert.True(File.Exists(copy));
            Assert.Equal("line-1\nline-2\n", File.ReadAllText(copy));
            CaptureFallback.DeleteCopy(copy);
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void FallbackCopyCleanedOnClose()
    {
        var dir = NewTempDir();
        try
        {
            var capture = Path.Combine(dir, "capture.log");
            File.WriteAllText(capture, "content");
            var copy = CaptureFallback.CopyToTemp(capture, dir);

            CaptureFallback.DeleteCopy(copy);

            Assert.False(File.Exists(copy));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public async Task SaveAs_BeforeClose()
    {
        var dir = NewTempDir();
        try
        {
            var capture = Path.Combine(dir, "capture.log");
            await File.WriteAllTextAsync(capture, "saved content");
            var target = Path.Combine(dir, "out.log");

            Assert.True(await CaptureSaveFile.CopyAsync(capture, target, overwrite: true));
            // 关闭采集源会删除源文件：保存先行，目标内容仍在
            File.Delete(capture);

            Assert.Equal("saved content", await File.ReadAllTextAsync(target));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public async Task SaveAs_CancelKeepsTarget()
    {
        var dir = NewTempDir();
        try
        {
            var source = Path.Combine(dir, "source.log");
            await File.WriteAllTextAsync(source, "new");
            var target = Path.Combine(dir, "target.log");
            await File.WriteAllTextAsync(target, "keep");

            Assert.False(await CaptureSaveFile.CopyAsync(source, target, overwrite: false));
            Assert.Equal("keep", await File.ReadAllTextAsync(target));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public void DefaultNameContainsSerialAndTime()
    {
        var name = CaptureSaveFile.DefaultFileName(
            "ABC:123", new DateTime(2026, 12, 2, 9, 8, 7));

        Assert.StartsWith("logcat_ABC_123_", name);
        Assert.Contains("20261202_090807", name);
        Assert.EndsWith(".log", name);
    }
}
