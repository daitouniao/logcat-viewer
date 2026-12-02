using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>跟随滚动判定（tasks 4.2）：开始贴底、上滚暂停、回底恢复。</summary>
public class FollowScrollTests
{
    [Fact]
    public void FollowScroll_StartsAtBottom()
    {
        var follow = new FollowScroll();
        Assert.True(follow.Following);
        Assert.True(follow.Observe(0, 0));
    }

    [Fact]
    public void FollowScroll_PausesOnUpScroll()
    {
        var follow = new FollowScroll();
        follow.Observe(1000, 1000);
        Assert.True(follow.Following);

        follow.Observe(800, 1000);
        Assert.False(follow.Following);
        Assert.False(follow.ShouldFollowToBottom);
    }

    [Fact]
    public void FollowScroll_ResumesAtBottom()
    {
        var follow = new FollowScroll();
        follow.Observe(1000, 1000);
        follow.Observe(600, 1000);
        Assert.False(follow.Following);

        follow.Observe(1200, 1200);
        Assert.True(follow.Following);
        Assert.True(follow.ShouldFollowToBottom);
    }

    [Fact]
    public void FollowScroll_PausesOnWheelUp()
    {
        var follow = new FollowScroll();
        follow.Observe(1000, 1000);

        follow.Pause();                       // 上滚立即暂停
        Assert.False(follow.Following);
        Assert.False(follow.Observe(1000, 1000));   // 仍在底部也不自动恢复

        Assert.True(follow.Observe(1200, 1200));    // 向下回到底部才恢复
    }
}
