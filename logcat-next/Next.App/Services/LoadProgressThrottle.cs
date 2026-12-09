using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 进度刷新去重（design D3/D4）：阶段或整数百分比变化才放行，首个快照必放行。
/// </summary>
internal sealed class LoadProgressThrottle
{
    LoadProgressView? _last;
    readonly bool _proxy;

    public LoadProgressThrottle(bool proxy = false)
    {
        _proxy = proxy;
    }

    public bool TryNext(LogcoreProgress snapshot, out LoadProgressView view)
    {
        view = LoadProgressView.From(snapshot, _proxy);
        if (_last == view)
        {
            return false;
        }
        _last = view;
        return true;
    }
}
