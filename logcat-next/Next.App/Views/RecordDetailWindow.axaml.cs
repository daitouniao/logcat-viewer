using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Next.App.Localization;
using Next.App.Services;

namespace Next.App.Views;

/// <summary>
/// 只读「完整记录」窗口（design D7）：模态、标题为记录 # 源文件行号，内容为该行原始文本并保留换行。
/// 崩溃记录在原文之外展示类别 / 异常类型 / 包名信息条（design D5/D6）。
/// 默认 1000×620、居中主窗、可拉伸；Esc 与关闭按钮均可关闭。
/// </summary>
public partial class RecordDetailWindow : Window
{
    CrashDetailSection? _crash;

    public RecordDetailWindow()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    public RecordDetailWindow(
        string title,
        string text,
        CrashDetailInfo? crash = null,
        LocalizationService? localization = null) : this()
    {
        Title = title;
        Body.Text = text;
        Body.CaretIndex = 0;

        _crash = new CrashDetailSection(crash, localization ?? LocalizationService.Instance);
        if (_crash.IsVisible)
        {
            CrashSection.IsVisible = true;
            _crash.Changed += RefreshCrashTexts;
            RefreshCrashTexts();
            _crash.Subscribe();
            Closed += (_, _) => _crash?.Dispose();
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Body.Focus();
    }

    void RefreshCrashTexts()
    {
        if (_crash is null)
        {
            return;
        }
        CrashKindValue.Text = _crash.KindLabel;
        CrashExceptionValue.Text = _crash.ExceptionText;
        CrashPackageValue.Text = _crash.PackageText;
        ToolTip.SetTip(CrashKindValue, _crash.KindLabel);
        ToolTip.SetTip(CrashExceptionValue, _crash.ExceptionText);
        ToolTip.SetTip(CrashPackageValue, _crash.PackageText);
    }

    void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
