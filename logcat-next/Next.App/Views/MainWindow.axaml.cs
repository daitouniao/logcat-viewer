using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Next.App.Controls;
using Next.App.Localization;
using Next.App.Selection;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;

namespace Next.App.Views;

public partial class MainWindow : Window
{
    const double RowHeight = LogCanvas.RowHeightPublic;
    const double HeaderHeight = 22;
    const double SeparatorHitWidth = 7;

    readonly MainViewModel _vm = new();
    readonly RowSelection _selection = new();
    readonly SelectionGesture _gesture;
    readonly ColumnLayout _layout = AppStorage.Settings.Layout;
    readonly List<SeparatorSlot> _separators = new();
    bool _copying;
    int _dragColumn = -1;
    double _dragStartX;
    double _dragStartWidth;
    bool _dragChanged;

    public MainWindow()
    {
        InitializeComponent();
        Canvas.Layout = _layout;
        BuildSeparators();
        LayoutHeader();
        _layout.Changed += (_, _) => LayoutHeader();
        ActualThemeVariantChanged += (_, _) => RefreshSeparatorBrushes();
        _gesture = new SelectionGesture(_selection);
        Canvas.Selection = _selection;
        DataContext = _vm;
        Scroller.ScrollChanged += OnScrollChanged;
        // 滚动容器会先处理指针事件（滚动 / 焦点），用 handledEventsToo 保证仍能拿到点击做选行
        Scroller.AddHandler(PointerPressedEvent, OnLogPointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(Gestures.DoubleTappedEvent, OnLogDoubleTapped,
            RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, _) => UpdateViewport();
        KeyDown += OnKeyDown;
        LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        AppStorage.Settings.RecentFilesChanged += OnRecentFilesChanged;
        RebuildRecentMenu();
    }

    /// <summary>表头与分隔线位置取自 ColumnLayout，与自绘列起点同源（design D1）。</summary>
    void LayoutHeader()
    {
        TextBlock[] labels = [HeaderNum, HeaderTime, HeaderPid, HeaderTid, HeaderLevel, HeaderTag, HeaderMessage];
        for (var i = 0; i < labels.Length; i++)
        {
            Avalonia.Controls.Canvas.SetLeft(labels[i], LogCanvas.TextPadding + _layout.Start(i));
        }
        for (var i = 0; i < _separators.Count; i++)
        {
            Avalonia.Controls.Canvas.SetLeft(_separators[i].Hit, _layout.Start(i + 1) - SeparatorHitWidth / 2);
        }
    }

    /// <summary>6 条列边界的透明命中区与 1 DIP 分隔线（design D5）。</summary>
    void BuildSeparators()
    {
        for (var i = 0; i < ColumnLayout.FixedColumnCount; i++)
        {
            var line = new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = ThemeBrush("Surface.Border"),
            };
            var hit = new Border
            {
                Width = SeparatorHitWidth,
                Height = HeaderHeight,
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.SizeWestEast),
                Tag = i,
                Child = line,
            };
            hit.PointerEntered += (_, _) => SetSeparatorActive(hit, true);
            hit.PointerExited += (_, _) => SetSeparatorActive(hit, false);
            hit.PointerPressed += OnSeparatorPressed;
            hit.PointerMoved += OnSeparatorMoved;
            hit.PointerReleased += OnSeparatorReleased;
            hit.PointerCaptureLost += OnSeparatorCaptureLost;
            HeaderCanvas.Children.Add(hit);
            _separators.Add(new SeparatorSlot(hit, line));
        }
    }

    /// <summary>悬停或拖动中的分隔线用 Accent，其余用 Surface.Border（design D5）。</summary>
    void SetSeparatorActive(Border hit, bool active)
    {
        if (hit.Tag is not int index || index < 0 || index >= _separators.Count)
        {
            return;
        }
        _separators[index].Line.Background = ThemeBrush(active ? "Accent" : "Surface.Border");
    }

    /// <summary>主题切换后按当前主题重新取画刷（分隔线不走动态资源）。</summary>
    void RefreshSeparatorBrushes()
    {
        for (var i = 0; i < _separators.Count; i++)
        {
            _separators[i].Line.Background = ThemeBrush(i == _dragColumn ? "Accent" : "Surface.Border");
        }
    }

    IBrush? ThemeBrush(string key) =>
        Application.Current is { } app
        && app.Resources.TryGetResource(key, ActualThemeVariant, out var value)
        && value is IBrush brush ? brush : null;

    void OnSeparatorPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border hit || hit.Tag is not int column)
        {
            return;
        }
        if (!e.GetCurrentPoint(HeaderCanvas).Properties.IsLeftButtonPressed)
        {
            return;   // 仅主按钮进入拖动
        }
        _dragColumn = column;
        _dragStartX = e.GetPosition(HeaderCanvas).X;
        _dragStartWidth = _layout.Widths[column];
        _dragChanged = false;
        e.Pointer.Capture(hit);
        e.Handled = true;
    }

    void OnSeparatorMoved(object? sender, PointerEventArgs e)
    {
        if (_dragColumn < 0)
        {
            return;
        }
        var point = e.GetCurrentPoint(HeaderCanvas);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }
        // 只按位移增量改左侧列宽度（design D3）：分隔线不跳到指针绝对位置
        if (_layout.SetWidth(_dragColumn, _dragStartWidth + (point.Position.X - _dragStartX), HeaderCanvas.Bounds.Width))
        {
            _dragChanged = true;
        }
        e.Handled = true;
    }

    void OnSeparatorReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragColumn < 0)
        {
            return;
        }
        EndSeparatorDrag();
        e.Handled = true;
    }

    void OnSeparatorCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndSeparatorDrag();

    /// <summary>释放或捕获丢失即结束手势：宽度有变化才落盘一次，焦点交回日志区（design D3/D5）。</summary>
    void EndSeparatorDrag()
    {
        if (_dragColumn < 0)
        {
            return;
        }
        var changed = _dragChanged;
        var column = _dragColumn;
        _dragColumn = -1;
        _dragChanged = false;
        SetSeparatorActive(_separators[column].Hit, false);
        if (changed)
        {
            AppStorage.Settings.SetColumnWidths(_layout.Widths);
        }
        Scroller.Focus();
    }

    void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        Canvas.OffsetY = Scroller.Offset.Y;
        UpdateViewport();
    }

    void UpdateViewport()
    {
        Canvas.ViewportHeight = Scroller.Viewport.Height;
        // 虚拟内容高度 = 行数 × 行高；行数变化或装载完成后重算
        ScrollSpace.Height = _vm.TotalRows > 0 ? _vm.TotalRows * RowHeight : 0;
    }

    void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Provider))
        {
            // 重新装载 / 结果集变化：清空选择与锚点，不残留指向旧记录的选择（spec 行选择）
            _gesture.Reset();
            if (_vm.Provider is not null)
            {
                Scroller.Focus();   // 装载完成后焦点交回日志区
            }
        }
        Dispatcher.UIThread.Post(UpdateViewport);
    }

    async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.End && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Scroller.Extent.Height > 0)
        {
            // 跳转文件尾部：滚动到最大偏移，画布按新视口取尾页
            Scroller.Offset = new Vector(Scroller.Offset.X, Scroller.Extent.Height - Scroller.Viewport.Height);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            await CopySelectionAsync(e);
        }
    }

    /// <summary>Ctrl+C：无选中不消费按键；成功 / 取数失败 / 剪贴板失败各自落状态栏（design D6）。</summary>
    async Task CopySelectionAsync(KeyEventArgs e)
    {
        if (_selection.IsEmpty || _vm.Provider is not { } provider)
        {
            return;
        }
        e.Handled = true;
        if (_copying)
        {
            return;
        }
        _copying = true;
        try
        {
            var clipboard = Clipboard;
            if (clipboard is null)
            {
                _vm.ShowCopyClipboardFailed();
                return;
            }
            var result = await ClipboardCopy.CopyAsync(_selection, provider, new ClipboardSink(clipboard));
            switch (result.Outcome)
            {
                case CopyOutcome.Success:
                    _vm.ShowCopied(result.RowCount);
                    break;
                case CopyOutcome.FetchFailed:
                    _vm.ShowCopyFetchFailed();
                    break;
                case CopyOutcome.ClipboardFailed:
                    _vm.ShowCopyClipboardFailed();
                    break;
            }
        }
        finally
        {
            _copying = false;
        }
    }

    void OnLogPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (FromScrollBar(e.Source))
        {
            return;   // 滚动条 / 滑块上的按压不进入选行（design D2）
        }
        var point = e.GetCurrentPoint(Scroller);
        // 触摸与触控板轻点统一走同一指针路径；只排除右 / 中键
        if (point.Properties.PointerUpdateKind is PointerUpdateKind.RightButtonPressed
            or PointerUpdateKind.MiddleButtonPressed)
        {
            return;
        }
        var kind = SelectionClickKind.Plain;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            kind = SelectionClickKind.Toggle;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            kind = SelectionClickKind.Extend;
        }
        if (_gesture.Click(HitTestRow(e.GetPosition(Scroller)), kind))
        {
            Scroller.Focus();
        }
    }

    async void OnLogDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FromScrollBar(e.Source))
        {
            return;
        }
        var row = HitTestRow(e.GetPosition(Scroller));
        if (!SelectionHitTest.ShouldOpenDetail(
                row,
                e.KeyModifiers.HasFlag(KeyModifiers.Control),
                e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            return;
        }
        // 只用已渲染的缓存行（不再发起取数）；标题取源文件行号（# 列）
        var record = _vm.Provider?.TryGetCachedRow(row!.Value);
        if (record is null)
        {
            return;
        }
        var title = string.Format(LocalizationService.Instance["Detail.Title"], record.Ord + 1);
        await new RecordDetailWindow(title, CopyTextBuilder.RowText(record)).ShowDialog(this);
        Scroller.Focus();
    }

    long? HitTestRow(Point point) => SelectionHitTest.RowAt(
        Scroller.Offset.Y,
        point.Y,
        RowHeight,
        _vm.TotalRows > (ulong)long.MaxValue ? long.MaxValue : (long)_vm.TotalRows,
        point.X,
        Scroller.Viewport.Width);

    /// <summary>事件是否源自滚动条（含滑块）：覆盖式滚动条不占视口宽度，需按源判断。</summary>
    static bool FromScrollBar(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ScrollBar)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>一条分隔线的命中区与其 1 DIP 线条。</summary>
    sealed record SeparatorSlot(Border Hit, Border Line);

    /// <summary>把 Avalonia 剪贴板适配为可注入的写入探针。</summary>
    sealed class ClipboardSink(IClipboard clipboard) : IClipboardSink
    {
        public Task SetTextAsync(string text) => clipboard.SetTextAsync(text);
    }

    void OnLanguageClick(object? sender, RoutedEventArgs e)
    {
        if ((e.Source as Control)?.Tag is string lang)
        {
            LocalizationService.Instance.SetLanguage(lang);   // 持久化随 SetLanguage（spec ui-localization）
            _vm.RefreshStatusOnLanguageChanged();
        }
    }

    void OnThemeClick(object? sender, RoutedEventArgs e)
    {
        if ((e.Source as Control)?.Tag is string theme)
        {
            App.ApplyTheme(theme);
            AppStorage.Settings.SetTheme(theme);
        }
    }

    async void OnOpenClick(object? sender, RoutedEventArgs e) => await _vm.OpenFileAsync(this);

    /// <summary>
    /// 重建「最近打开」子菜单（design D5/D10）：可见性、省略与禁用都由无 UI 依赖的
    /// 构建函数决定；本地缺失条目上报后从记录中移除，网络路径不探测存在性。
    /// </summary>
    void RebuildRecentMenu()
    {
        var model = RecentFilesMenu.Build(AppStorage.Settings.RecentFiles, File.Exists);
        if (model.MissingLocalPaths.Count > 0)
        {
            AppStorage.Settings.RemoveRecentFiles(model.MissingLocalPaths);   // 事件会触发下一次重建
        }
        RecentFilesSubmenu.Items.Clear();
        RecentFilesSubmenu.IsEnabled = model.IsEnabled;
        foreach (var entry in model.Entries)
        {
            var item = new MenuItem { Header = entry.DisplayText, Tag = entry.FullPath };
            ToolTip.SetTip(item, entry.FullPath);
            item.Click += OnRecentFileClick;
            RecentFilesSubmenu.Items.Add(item);
        }
    }

    async void OnRecentFileClick(object? sender, RoutedEventArgs e)
    {
        if ((e.Source as Control)?.Tag is string path)
        {
            await _vm.LoadFileAsync(path);   // 打开失败沿用状态栏错误通道，不改记录（design D9）
        }
    }

    void OnRecentFilesChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(RebuildRecentMenu);

    void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 索引器通知（"Item"）触发文案刷新；状态栏非绑定路径由 VM 自刷
        if (e.PropertyName == "Item")
        {
            Dispatcher.UIThread.Post(() => _vm.RefreshStatusOnLanguageChanged());
        }
    }
}
