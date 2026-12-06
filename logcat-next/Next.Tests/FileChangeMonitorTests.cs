using Xunit;
using Next.App.Services;

namespace Next.Tests;

/// <summary>
/// 文件变更监测服务（tasks 1.1/1.2）：戳判定（长度、最后写入时间、存在性）、单次提示语义、
/// 停止与重启基线。戳读取与调度注入，手动推进，不依赖真实文件事件时序。
/// </summary>
public class FileChangeMonitorTests
{
    static readonly DateTime BaseWrite = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>可变戳源：测试直接改值模拟外部写入 / 删除。</summary>
    sealed class StampSource(FileStamp? initial)
    {
        FileStamp? _current = initial;

        public void Set(FileStamp? value) => _current = value;

        public FileStamp? Read(string path) => _current;
    }

    /// <summary>手动调度：注册的 tick 可反复推进（复刻重复轮询语义）。</summary>
    sealed class ManualScheduler
    {
        readonly List<Action> _ticks = [];

        public IDisposable Schedule(TimeSpan _, Action tick)
        {
            _ticks.Add(tick);
            return new Stub();
        }

        public void Advance()
        {
            foreach (var tick in _ticks.ToArray())
            {
                tick();
            }
        }

        sealed class Stub() : IDisposable
        {
            public void Dispose() { }
        }
    }

    static (FileChangeMonitor Monitor, StampSource Source, ManualScheduler Scheduler, List<(string Path, FileChangeKind Kind)> Events) MakeMonitor(
        FileStamp? initial)
    {
        var source = new StampSource(initial);
        var scheduler = new ManualScheduler();
        var events = new List<(string, FileChangeKind)>();
        var monitor = new FileChangeMonitor(
            "log.log",
            source.Read,
            scheduler.Schedule);
        monitor.Changed += (path, kind) => events.Add((path, kind));
        return (monitor, source, scheduler, events);
    }

    [Fact]
    public void ReportsGrowth()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));
        source.Set(new FileStamp(20, BaseWrite));

        scheduler.Advance();

        var change = Assert.Single(events);
        Assert.Equal("log.log", change.Path);
        Assert.Equal(FileChangeKind.Modified, change.Kind);
        Assert.True(monitor.IsStopped);
    }

    [Fact]
    public void ReportsSameLengthRewrite()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));
        source.Set(new FileStamp(10, BaseWrite.AddSeconds(30)));   // 等长改写：仅写入时间变化

        scheduler.Advance();

        var change = Assert.Single(events);
        Assert.Equal(FileChangeKind.Modified, change.Kind);
        Assert.True(monitor.IsStopped);
    }

    [Fact]
    public void ReportsTruncation()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(100, BaseWrite));
        source.Set(new FileStamp(40, BaseWrite));

        scheduler.Advance();

        var change = Assert.Single(events);
        Assert.Equal(FileChangeKind.Modified, change.Kind);
    }

    [Fact]
    public void ReportsDeletedOrRenamed()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));
        source.Set(null);   // 删除 / 改名：路径不可读

        scheduler.Advance();

        var change = Assert.Single(events);
        Assert.Equal(FileChangeKind.Missing, change.Kind);
    }

    [Fact]
    public void NoChangeNoReport()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));

        scheduler.Advance();
        scheduler.Advance();

        Assert.Empty(events);
        Assert.False(monitor.IsStopped);
        _ = source;   // 戳未变化
    }

    [Fact]
    public void RaisesOnlyOnce()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));
        source.Set(new FileStamp(11, BaseWrite));

        scheduler.Advance();
        source.Set(new FileStamp(12, BaseWrite));
        scheduler.Advance();
        scheduler.Advance();

        Assert.Single(events);   // 单次提示：事件后监测自行停止
        Assert.True(monitor.IsStopped);
    }

    [Fact]
    public void StopsAfterDispose()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));
        monitor.Dispose();
        source.Set(new FileStamp(20, BaseWrite));

        scheduler.Advance();

        Assert.Empty(events);
        Assert.True(monitor.IsStopped);
    }

    [Fact]
    public void RestartUsesNewBaseline()
    {
        var (first, source, scheduler, _) = MakeMonitor(new FileStamp(10, BaseWrite));
        source.Set(new FileStamp(20, BaseWrite));
        scheduler.Advance();
        Assert.True(first.IsStopped);

        // 以新基线重启：当前值 20 成为基线，不再对旧变化触发
        var events2 = new List<(string, FileChangeKind)>();
        var restarted = new FileChangeMonitor("log.log", source.Read, scheduler.Schedule);
        restarted.Changed += (_, kind) => events2.Add(("log.log", kind));

        scheduler.Advance();
        Assert.Empty(events2);   // 无变化：新基线不触发

        source.Set(new FileStamp(30, BaseWrite));
        scheduler.Advance();
        Assert.Single(events2);   // 新变化：按新基线触发
        Assert.True(restarted.IsStopped);
    }

    [Fact]
    public void StopsAfterDeletedReport()
    {
        var (monitor, source, scheduler, events) = MakeMonitor(new FileStamp(10, BaseWrite));
        source.Set(null);

        scheduler.Advance();
        var change = Assert.Single(events);
        Assert.Equal(FileChangeKind.Missing, change.Kind);

        // 删除提示后监测停止：文件回来也不再提示（design D7）
        source.Set(new FileStamp(10, BaseWrite));
        scheduler.Advance();
        Assert.Single(events);
        Assert.True(monitor.IsStopped);
    }
}
