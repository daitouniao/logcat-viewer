using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Next.App.Localization;
using Next.App.ViewModels;

namespace Next.App.Views;

/// <summary>
/// 统计与崩溃弹窗（design D1/D9）：非模态 Show 与主窗口并存；口径标注与刷新由
/// <see cref="StatsPanelViewModel"/> 承载，崩溃条目激活由主窗口定位。
/// </summary>
public partial class StatsPanelWindow : Window
{
    readonly StatsPanelViewModel _vm = null!;
    readonly LocalizationService _loc = null!;
    bool _suppressSelection;

    /// <summary>XAML 运行时加载器要求：无参构造不直接使用。</summary>
    public StatsPanelWindow()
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

    public StatsPanelWindow(LocalizationService localization, StatsPanelViewModel viewModel) : this()
    {
        _loc = localization;
        _vm = viewModel;
        DataContext = viewModel;
        AttachedToVisualTree += (_, _) => viewModel.Opened();
        _loc.PropertyChanged += OnLocChanged;
        Closed += (_, _) => _loc.PropertyChanged -= OnLocChanged;
    }

    void OnLocChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "Item")
        {
            Dispatcher.UIThread.Post(_vm.OnLanguageChanged);
        }
    }

    void OnKindCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: int kind, IsChecked: var isChecked })
        {
            _vm.SetKindSelected(kind, isChecked == true);
        }
    }

    void OnCrashSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection)
        {
            return;
        }
        if (e.AddedItems is [StatsCrashViewModel item])
        {
            // 激活后清空选择，允许再次点击同一条目（design D6）
            _suppressSelection = true;
            CrashList.SelectedIndex = -1;
            _suppressSelection = false;
            _vm.ActivateCrash(item.Row);
        }
    }
}
