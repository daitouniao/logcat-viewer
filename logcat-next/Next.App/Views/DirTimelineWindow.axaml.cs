using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Next.App.Localization;
using Next.App.ViewModels;

namespace Next.App.Views;

/// <summary>
/// 目录时间轴弹窗（dir-timeline spec「菜单入口与非模态弹窗」）：非模态 Show 与主窗口并存，
/// 扫描进行中主界面照常可用；面板刷新由本窗口的定时器轮询驱动，关闭即取消扫描并释放作业。
/// 行 / entry 的打开请求转发给宿主（打开本身在主窗口执行，先落盘再关旧开新）。
/// </summary>
public partial class DirTimelineWindow : Window
{
    readonly DirTimelineViewModel _vm = null!;
    readonly LocalizationService _loc = null!;
    DispatcherTimer? _poll;

    /// <summary>XAML 运行时加载器要求：无参构造不直接使用。</summary>
    public DirTimelineWindow()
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

    public DirTimelineWindow(LocalizationService localization, DirTimelineViewModel viewModel) : this()
    {
        _loc = localization;
        _vm = viewModel;
        DataContext = viewModel;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _poll.Tick += (_, _) =>
        {
            _vm.Tick();
            if (!_vm.IsScanning)
            {
                _poll?.Stop();   // 终态已到：不再轮询
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            _vm.Opened();
            _poll?.Start();
        };
        _loc.PropertyChanged += OnLocChanged;
        Closed += (_, _) =>
        {
            _poll?.Stop();
            _poll = null;
            _loc.PropertyChanged -= OnLocChanged;
            _vm.Close();   // 关闭即关：取消扫描并释放作业，无后台任务残留
        };
    }

    void OnLocChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "Item")
        {
            Dispatcher.UIThread.Post(_vm.OnLanguageChanged);
        }
    }

    // ── 打开请求（转发给 VM，宿主订阅 OpenRequested 执行打开）──

    void OnRowOpenClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DirTimelineRow row })
        {
            _vm.OpenRow(row);
        }
    }

    void OnRowOpenAtStartClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DirTimelineRow row })
        {
            _vm.OpenRowAt(row, atStart: true);
        }
    }

    void OnRowOpenAtEndClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DirTimelineRow row })
        {
            _vm.OpenRowAt(row, atStart: false);
        }
    }

    void OnEntryOpenClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DirTimelineEntryRow entry } && RowOf(entry) is { } row)
        {
            _vm.OpenEntry(row, entry);
        }
    }

    void OnEntryOpenAtStartClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DirTimelineEntryRow entry } && RowOf(entry) is { } row)
        {
            _vm.OpenEntryAt(row, entry, atStart: true);
        }
    }

    void OnEntryOpenAtEndClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DirTimelineEntryRow entry } && RowOf(entry) is { } row)
        {
            _vm.OpenEntryAt(row, entry, atStart: false);
        }
    }

    /// <summary>反查 entry 所属文件行：可视化树向上找文件行模板根。</summary>
    DirTimelineRow? RowOf(DirTimelineEntryRow entry)
    {
        foreach (var row in _vm.Items)
        {
            if (row.EntryRows.Contains(entry))
            {
                return row;
            }
        }
        return null;
    }
}

