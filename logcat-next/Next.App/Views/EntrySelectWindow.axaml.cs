using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Next.App.Localization;
using Next.App.ViewModels;

namespace Next.App.Views;

/// <summary>
/// 容器 entry 选择对话框（压缩 change D3）：清单即时或渐进显示、时间范围随扫描填充；
/// Esc / 取消联动取消获取与扫描（句柄释放即取消），确认返回所选 entry 名。
/// </summary>
public partial class EntrySelectWindow : Window
{
    readonly EntrySelectViewModel _vm = null!;
    readonly LocalizationService _loc = null!;

    /// <summary>XAML 运行时加载器要求：无参构造不直接使用。</summary>
    public EntrySelectWindow()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(null);
                e.Handled = true;
            }
        };
    }

    public EntrySelectWindow(LocalizationService localization, EntrySelectViewModel viewModel) : this()
    {
        _loc = localization;
        _vm = viewModel;
        DataContext = viewModel;
        _vm.Finished += OnFinished;
        _loc.PropertyChanged += OnLocChanged;
        Closed += (_, _) =>
        {
            _loc.PropertyChanged -= OnLocChanged;
            _vm.Finished -= OnFinished;
        };
    }

    void OnLocChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "Item")
        {
            Dispatcher.UIThread.Post(_vm.OnLanguageChanged);
        }
    }

    void OnFinished(string? entry)
    {
        // 联动取消：确认与取消都关闭对话框；句柄生命周期由调用方续管或释放（压缩 D4）
        Close(entry);
    }

    void OnConfirm(object? sender, RoutedEventArgs e) => _vm.Confirm();

    void OnCancel(object? sender, RoutedEventArgs e) => _vm.Cancel();
}
