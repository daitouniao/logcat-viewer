namespace Next.App.Services;

/// <summary>
/// Win32 输入法重复提交护栏（AvaloniaUI/Avalonia#20036）：组合结果已由
/// WM_IME_COMPOSITION(GCS_RESULTSTR) 提交后，DefWindowProc 会把同一结果再补发成
/// WM_IME_CHAR；在组合提交到组合结束之间丢弃这些字符，避免文本重复。
/// </summary>
public sealed class ImeCommitSuppressor
{
    public const uint WmImeStartComposition = 0x010D;
    public const uint WmImeEndComposition = 0x010E;
    public const uint WmImeComposition = 0x010F;
    public const uint WmImeChar = 0x0286;
    public const uint WmKillFocus = 0x0008;

    const int GcsResultStr = 0x0800;

    bool _composing;
    bool _dropChars;

    /// <summary>返回 true 表示该消息应标记 handled（仅失去焦点 / 组合提交后的补发字符）。</summary>
    public bool ShouldHandle(uint message, nint lParam)
    {
        switch (message)
        {
            case WmImeStartComposition:
                _composing = true;
                _dropChars = false;
                return false;
            case WmImeComposition:
                _dropChars = _composing && ((int)lParam & GcsResultStr) != 0;
                return false;
            case WmImeChar:
                return _dropChars;
            case WmImeEndComposition:
            case WmKillFocus:
                _composing = false;
                _dropChars = false;
                return false;
            default:
                return false;
        }
    }
}
