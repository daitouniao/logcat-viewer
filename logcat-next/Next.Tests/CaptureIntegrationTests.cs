using System.Text;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 真实 logcore.dll 的采集链路（tasks 2.3）：预推批次后行数增长、分页内容一致；
/// 停止后原地提升成功且查询可用。前置：cargo build（或设置 LOGCORE_DLL）。
/// </summary>
public class CaptureIntegrationTests
{
    [Fact]
    public async Task CaptureFeedThenPageIT()
    {
        var dir = NewTempDir();
        using var session = LogcoreCaptureSession.Start(
            LogcoreCaptureRequest.Build("it-serial", dir));
        try
        {
            var lines = Enumerable.Range(0, 12).Select(Line).ToArray();
            session.Feed(lines);
            await WaitRowsAsync(session, (ulong)lines.Length, TimeSpan.FromSeconds(20));

            var page = session.GetPage(0, 20);
            Assert.True(page.Length >= lines.Length, "分页应覆盖已推入的行");
            Assert.Contains("message 0", page[0].Message);
            Assert.Contains("message 11", page[11].Message);
            Assert.Equal((uint)0, page[0].Ord);
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [Fact]
    public async Task CaptureStopPromoteIT()
    {
        var dir = NewTempDir();
        var session = LogcoreCaptureSession.Start(
            LogcoreCaptureRequest.Build("it-serial", dir));
        try
        {
            var lines = Enumerable.Range(0, 8).Select(Line).ToArray();
            session.Feed(lines);
            await WaitRowsAsync(session, (ulong)lines.Length, TimeSpan.FromSeconds(20));

            session.Stop();
            var stoppedRows = session.Rows;
            Assert.Equal((ulong)lines.Length, stoppedRows);

            session.Promote();
            Assert.Equal(stoppedRows, session.Rows);

            var source = session.Source!;
            Assert.Equal(stoppedRows, source.RowCount());
            var page = source.GetPage(0, 20);
            Assert.Equal(lines.Length, page.Length);
            Assert.Contains("message 7", page[7].Message);

            using var query = source.OpenQuery("{\"levels\":[1,2,3,4,5,6,7]}");
            Assert.True(query.RowCount > 0, "提升后查询应可用");
        }
        finally
        {
            session.Dispose();
            TryDeleteDir(dir);
        }
    }

    static byte[] Line(int i) =>
        Encoding.UTF8.GetBytes(
            $"11-24 10:00:{i % 60:D2}.{i * 7 % 1000:D3}  1  1 DTag : message {i}");

    static async Task WaitRowsAsync(ICaptureSession session, ulong target, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (session.Rows < target)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"行数未达预期：{session.Rows}/{target}");
            }
            await Task.Delay(30);
        }
    }

    static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"next-cap-it-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
