namespace Next.Interop;

/// <summary>
/// 目录扫描会话抽象（dir-timeline）：真实作业句柄与测试假实现共用——
/// 宿主只需轮询事件、异步取消与释放，不依赖具体作业类型。
/// </summary>
public interface IDirScanSession : IDisposable
{
    /// <summary>一次取走全部待处理事件；空表示暂无事件，终态恰为末条。</summary>
    IReadOnlyList<LogcoreDirEvent> PollEvents();

    /// <summary>取消为异步：置位即返回，终态由扫描线程上报。</summary>
    void Cancel();
}
