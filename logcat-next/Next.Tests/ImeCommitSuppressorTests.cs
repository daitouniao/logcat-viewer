using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>IME 重复提交护栏（Avalonia #20036）：只丢弃组合提交后 DefWindowProc 补发的 WM_IME_CHAR。</summary>
public sealed class ImeCommitSuppressorTests
{
    const int GcsCompStr = 0x0008;
    const int GcsResultStr = 0x0800;

    [Fact]
    public void Result_commit_suppresses_fallback_chars()
    {
        var guard = new ImeCommitSuppressor();
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0));
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsResultStr));
        Assert.True(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
        Assert.True(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'b'));
    }

    [Fact]
    public void Composition_update_without_result_keeps_chars()
    {
        var guard = new ImeCommitSuppressor();
        guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0);
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsCompStr));
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }

    [Fact]
    public void Char_outside_composition_is_not_suppressed()
    {
        var guard = new ImeCommitSuppressor();
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }

    [Fact]
    public void Result_flag_combined_with_other_flags_still_suppresses()
    {
        var guard = new ImeCommitSuppressor();
        guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0);
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsCompStr | GcsResultStr));
        Assert.True(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }

    [Fact]
    public void Composition_end_resets_suppression()
    {
        var guard = new ImeCommitSuppressor();
        guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0);
        guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsResultStr);
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeEndComposition, 0));
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }

    [Fact]
    public void Kill_focus_resets_suppression()
    {
        var guard = new ImeCommitSuppressor();
        guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0);
        guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsResultStr);
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmKillFocus, 0));
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }

    [Fact]
    public void New_composition_clears_previous_suppression()
    {
        var guard = new ImeCommitSuppressor();
        guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0);
        guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsResultStr);
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeStartComposition, 0));
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }

    [Fact]
    public void Composition_without_start_does_not_suppress()
    {
        var guard = new ImeCommitSuppressor();
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeComposition, GcsResultStr));
        Assert.False(guard.ShouldHandle(ImeCommitSuppressor.WmImeChar, 'a'));
    }
}
