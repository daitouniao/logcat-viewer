namespace Next.App.Services;

/// <summary>
/// 跟随滚动判定（design D6）：开始采集贴底并跟随；用户向上滚动离开底部即暂停；
/// 回到最底部自动恢复。采集视图与命中视图共用同一套判定。
/// </summary>
public sealed class FollowScroll
{
    const double Epsilon = 0.5;

    double _lastOffset;

    /// <summary>是否处于跟随状态。</summary>
    public bool Following { get; private set; } = true;

    /// <summary>最近一次观察到的最大滚动偏移。</summary>
    public double MaxOffset { get; private set; }

    /// <summary>开始采集 / 切换视图：恢复贴底跟随。</summary>
    public void Reset()
    {
        Following = true;
        MaxOffset = 0;
        _lastOffset = 0;
    }

    /// <summary>用户主动上滚：立即暂停跟随，避免排队中的追加滚动把视图拽回底部。</summary>
    public void Pause() => Following = false;

    /// <summary>滚动位置变化后调用；返回当前是否跟随。</summary>
    public bool Observe(double offset, double maxOffset)
    {
        MaxOffset = Math.Max(0, maxOffset);
        var atBottom = offset >= MaxOffset - Epsilon;
        if (Following)
        {
            if (offset < _lastOffset - Epsilon)
            {
                Following = false;   // 向上滚动离开底部：暂停跟随
            }
        }
        else if (atBottom && _lastOffset < MaxOffset - Epsilon)
        {
            Following = true;        // 从上方回到底部：恢复跟随（停在底部不自动恢复）
        }
        _lastOffset = offset;
        return Following;
    }

    /// <summary>追加新行后是否应贴底（仅在跟随状态请求滚到底部）。</summary>
    public bool ShouldFollowToBottom => Following;
}
