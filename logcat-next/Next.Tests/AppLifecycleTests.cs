using System.Text.Json;
using Xunit;
using Next.App.Services;
using Next.Interop;

namespace Next.Tests;

/// <summary>宿主生命周期服务（tasks 3.1 / 3.2 / 3.3）：至多一次、失败降级、收尾幂等。</summary>
public class AppLifecycleTests
{
    static MaintainResult Sample() => new("Ok", 1, 2, 3, 4, 5, 6, 7);

    [Fact]
    public async Task StartRunsOnce()
    {
        var calls = 0;
        var lifecycle = new AppLifecycle(
            _ => { Interlocked.Increment(ref calls); return Sample(); },
            () => { },
            (_, _, _) => { });

        lifecycle.Start("{}");
        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();

        Assert.Equal(1, calls);
    }

    [Fact]
    public void WaitCompletesWhenNeverStarted()
    {
        var lifecycle = new AppLifecycle(_ => Sample(), () => { }, (_, _, _) => { });

        Assert.True(lifecycle.WaitForMaintenanceAsync().IsCompleted);
    }

    [Fact]
    public async Task SummaryContainsAllCountersAndDuration()
    {
        var logs = new List<string>();
        var lifecycle = new AppLifecycle(
            _ => Sample(),
            () => { },
            (_, message, _) => logs.Add(message));

        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();

        var text = Assert.Single(logs);
        foreach (var token in new[]
                 {
                     "status=Ok", "removedCorrupt=1", "removedTempWrites=2", "removedOrphans=3",
                     "skippedInUse=4", "evicted=5", "kept=6", "freedBytes=7", "elapsedMs=",
                 })
        {
            Assert.Contains(token, text);
        }
    }

    [Fact]
    public async Task MissingLibraryIsSkippedAndLogged()
    {
        string? level = null;
        string? message = null;
        var shutdownCalls = 0;
        var lifecycle = new AppLifecycle(
            _ => throw new LogcoreUnavailableException("no dll", "no-dll-path", LogcoreMissingReason.NotFound),
            () => shutdownCalls++,
            (l, m, _) => { level = l; message = m; });

        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();
        lifecycle.Shutdown();

        Assert.Equal("INFO", level);
        Assert.Contains("跳过", message);
        Assert.Equal(0, shutdownCalls);
    }

    [Fact]
    public async Task FailureIsSwallowedAndLogged()
    {
        string? level = null;
        var lifecycle = new AppLifecycle(
            _ => throw new LogcoreException(
                LogcoreErrorCodes.Failed,
                new Dictionary<string, JsonElement>(StringComparer.Ordinal)),
            () => { },
            (l, _, _) => level = l);

        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();

        Assert.Equal("ERROR", level);
    }

    [Fact]
    public async Task WaitCompletesAfterFailure()
    {
        var lifecycle = new AppLifecycle(
            _ => throw new InvalidOperationException("boom"),
            () => { },
            (_, _, _) => { });

        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();

        Assert.True(lifecycle.WaitForMaintenanceAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ShutdownIsIdempotent()
    {
        var shutdownCalls = 0;
        var lifecycle = new AppLifecycle(_ => Sample(), () => shutdownCalls++, (_, _, _) => { });

        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();
        lifecycle.Shutdown();
        lifecycle.Shutdown();

        Assert.Equal(1, shutdownCalls);
    }

    [Fact]
    public async Task ShutdownSkipsWhenCoreNeverLoaded()
    {
        var shutdownCalls = 0;
        var lifecycle = new AppLifecycle(
            _ => throw new LogcoreUnavailableException("no dll", "no-dll-path", LogcoreMissingReason.NotFound),
            () => shutdownCalls++,
            (_, _, _) => { });

        lifecycle.Start("{}");
        await lifecycle.WaitForMaintenanceAsync();
        lifecycle.Shutdown();

        Assert.Equal(0, shutdownCalls);
    }
}
