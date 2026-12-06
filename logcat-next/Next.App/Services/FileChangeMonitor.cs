using Avalonia.Threading;

namespace Next.App.Services;

/// <summary>文件戳快照：长度与最后写入时间（UTC）；null 表示路径不存在或不可读。</summary>
public sealed record FileStamp(long Length, DateTime LastWriteUtc);

/// <summary>外部变更类别：内容变化（增长 / 改写 / 截断）或文件缺失（删除 / 改名）。</summary>
public enum FileChangeKind
{
    Modified,
    Missing,
}

/// <summary>
/// 单文件外部变更监测（design D1/D2/D7）：轮询文件戳（长度 + 最后写入时间 + 存在性），
/// 与启动基线比较；等长改写由最后写入时间覆盖，不做内容哈希。每次监测至多产生一次
/// 事件，事件后自行停止（一次性语义）；重载成功由视图模型以新基线重启。删除 / 改名
/// 提示后同样停止（文件已不存在，继续轮询无意义）。戳读取与调度可注入，测试手动推进，
/// 不依赖真实文件事件时序。
/// </summary>
public sealed class FileChangeMonitor : IDisposable
{
    /// <summary>默认轮询间隔（design D1）：服务内常量，不进用户设置。</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(2);

    readonly string _path;
    readonly Func<string, FileStamp?> _readStamp;
    readonly Func<TimeSpan, Action, IDisposable> _schedule;
    readonly FileStamp? _baseline;
    IDisposable? _pending;
    bool _raised;
    bool _stopped;

    /// <summary>外部变更事件：参数为被监测路径与变更类别；同一次监测至多触发一次。</summary>
    public event Action<string, FileChangeKind>? Changed;

    public FileChangeMonitor(
        string path,
        Func<string, FileStamp?>? readStamp = null,
        Func<TimeSpan, Action, IDisposable>? schedule = null)
    {
        _path = path;
        _readStamp = readStamp ?? DefaultReadStamp;
        _schedule = schedule ?? ScheduleWithDispatcherTimer;
        _baseline = _readStamp(path);
        _pending = _schedule(DefaultInterval, Tick);
    }

    /// <summary>被监测路径（视图模型路径校验用）。</summary>
    public string Path => _path;

    /// <summary>是否已停止（事件已触发、显式停止或释放后不再产生事件）。</summary>
    public bool IsStopped => _stopped || _raised;

    void Tick()
    {
        if (_stopped || _raised)
        {
            return;
        }
        var current = _readStamp(_path);
        if (Equals(current, _baseline))
        {
            return;
        }
        _raised = true;
        Stop();
        Changed?.Invoke(_path, current is null ? FileChangeKind.Missing : FileChangeKind.Modified);
    }

    /// <summary>停止监测：取消未到点的轮询，不再产生事件（design D7）。</summary>
    public void Stop()
    {
        _stopped = true;
        _pending?.Dispose();
        _pending = null;
    }

    public void Dispose() => Stop();

    /// <summary>默认戳读取：长度 + 最后写入时间（UTC）；路径不存在或读取失败视为缺失。</summary>
    public static FileStamp? DefaultReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static IDisposable ScheduleWithDispatcherTimer(TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer { Interval = interval };
        void OnTick(object? sender, EventArgs e) => tick();
        timer.Tick += OnTick;
        timer.Start();
        return new Pending(timer, OnTick);
    }

    sealed class Pending(DispatcherTimer timer, EventHandler tick) : IDisposable
    {
        public void Dispose()
        {
            timer.Stop();
            timer.Tick -= tick;
        }
    }
}
