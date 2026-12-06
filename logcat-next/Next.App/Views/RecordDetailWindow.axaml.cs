using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia;
using Next.App.Localization;
using Next.App.Services;

namespace Next.App.Views;

/// <summary>
/// 只读「完整记录」窗口（design D7）：模态、标题为记录 # 源文件行号，内容为该行原始文本并保留换行。
/// 崩溃记录在原文之外展示类别 / 异常类型 / 包名信息条（design D5/D6）。
/// 上下文区（design D3/D4）：默认锚点前后各 10 行、行号升序、整行规范文本、锚点高亮；
/// 读取器缺位或读取失败一律降级为本地化不可用说明，不阻断窗口打开。
/// 默认 1000×620、居中主窗、可拉伸；Esc 与关闭按钮均可关闭。
/// </summary>
public partial class RecordDetailWindow : Window
{
    static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono, monospace");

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
        RecordContextReader? context = null,
        long contextAnchor = 0,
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

        LoadContext(context, contextAnchor);
    }

    /// <summary>装载上下文区：成功展示行集并高亮锚点；缺读取器或读取失败展示不可用说明（design D4）。</summary>
    void LoadContext(RecordContextReader? context, long anchor)
    {
        ContextSection.IsVisible = true;
        var result = context?.Read(anchor) ?? RecordContextResult.Unavailable;
        if (!result.Available)
        {
            ContextUnavailable.IsVisible = true;
            return;
        }
        ContextScroll.IsVisible = true;
        foreach (var line in result.Lines)
        {
            var item = new TextBlock
            {
                Text = $"{line.LineNumber,8}  {line.Text}",
                FontFamily = MonoFont,
                TextWrapping = TextWrapping.NoWrap,
                Foreground = line.IsAnchor
                    ? (IBrush?)Resources["Text.Primary"]
                    : (IBrush?)Resources["Text.Muted"],
                Background = line.IsAnchor ? (IBrush?)Resources["Surface.Selection"] : null,
                Padding = new Thickness(0, 1),
            };
            ContextList.Children.Add(item);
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
