using Avalonia.Threading;

namespace Next.App.Services;

/// <summary>
/// 文本条件自动生效的计时器（design D5）：由窗口在创建视图模型时注入，
/// 视图模型只依赖「延时 + 回调 → 可取消句柄」这一形状，便于测试替换。
/// </summary>
public static class FilterAutoApplyTimer
{
    public static IDisposable Schedule(TimeSpan delay, Action callback)
    {
        var timer = new DispatcherTimer { Interval = delay };
        void OnTick(object? sender, EventArgs e)
        {
            timer.Stop();
            timer.Tick -= OnTick;
            callback();
        }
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
