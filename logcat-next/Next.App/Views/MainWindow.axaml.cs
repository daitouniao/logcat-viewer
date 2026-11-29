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
    readonly ImeCommitSuppressor _imeSuppressor = new();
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
        Canvas.MarkView = _vm.MarkView;
        DataContext = _vm;
        Scroller.ScrollChanged += OnScrollChanged;
        // 滚动容器会先处理指针事件（滚动 / 焦点），用 handledEventsToo 保证仍能拿到点击做选行
        Scroller.AddHandler(PointerPressedEvent, OnLogPointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(Gestures.DoubleTappedEvent, OnLogDoubleTapped,
            RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, _) => UpdateViewport();
        FilterRow.SizeChanged += (_, _) => LayoutFilterRow();
        KeyDown += OnKeyDown;
        // 输入框内的回车 / Esc 走隧道阶段先于文本框处理；输入法组合期间不触发（design D10）
        FilterBox.AddHandler(KeyDownEvent, OnFilterBoxKeyDown, RoutingStrategies.Tunnel);
        if (OperatingSystem.IsWindows())
        {
            // Avalonia #20036：IME 组合提交后 DefWindowProc 补发 WM_IME_CHAR，丢弃重复字符
            Win32Properties.AddWndProcHookCallback(this, OnWndProcHook);
        }
        _vm.ScrollRequested += OnScrollRequested;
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
        LayoutFilterRow();
    }

    /// <summary>
    /// 过滤行布局（design D7）：复选框与行号列对齐，输入框左端对齐 Message 列文本起点、
    /// 宽度覆盖正文区；窄窗钳制到 0，保持既有右侧裁剪行为。
    /// </summary>
    void LayoutFilterRow()
    {
        var available = FilterRow.Bounds.Width;
        var left = LogCanvas.TextPadding
            + _layout.Start(ColumnLayout.ColumnCount - 1);
        MarkedOnlyCheck.Margin = new Thickness(LogCanvas.TextPadding, 0, 0, 0);
        FilterRow.ColumnDefinitions[0].Width = new GridLength(left);
        FilterRow.ColumnDefinitions[1].Width = new GridLength(FilterRowLayout.ComputeInputWidth(
            available,
            _layout.FixedWidth,
            LogCanvas.TextPadding));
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
        // 虚拟内容高度 = 当前视图行数 × 行高（命中视图的滚动范围与命中数一致）
        ScrollSpace.Height = _vm.ViewRowCount > 0 ? _vm.ViewRowCount * RowHeight : 0;
    }

    void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.MarkView))
        {
            Canvas.MarkView = _vm.MarkView;
        }
        if (e.PropertyName == nameof(MainViewModel.Provider))
        {
            // 重新装载 / 结果集变化：清空选择与锚点，不残留指向旧记录的选择（spec 行选择）
            _gesture.Reset();
            // 装载完成后焦点交回日志区；套用过滤时焦点留在输入框（design D7/D10）
            if (_vm.Provider is not null && !_vm.IsFilterActive && !FilterBox.IsKeyboardFocusWithin)
            {
                Scroller.Focus();
            }
        }
        Dispatcher.UIThread.Post(UpdateViewport);
    }

    async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // 焦点在过滤输入框：日志快捷键一律让位（含 Ctrl+C / Ctrl+A / 方向键 / Ctrl+End），
        // 回车与 Esc 已由隧道处理器接管（design D10）
        if (FilterBox.IsKeyboardFocusWithin)
        {
            return;
        }
        if (e.Key == Key.Escape && !_vm.IsFiltering)
        {
            ClearFilterAndFocus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.End && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Scroller.Extent.Height > 0)
        {
            // 跳转文件尾部：滚动到最大偏移，画布按新视口取尾页
            Scroller.Offset = new Vector(Scroller.Offset.X, Scroller.Extent.Height - Scroller.Viewport.Height);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.M && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
        {
            ToggleMarkAtTarget();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F2 && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
        {
            NavigateMark(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            await CopySelectionAsync(e);
        }
    }

    /// <summary>
    /// M 键（design D4）：按目标视图行切换源文件行标记；过滤视图用缓存页行换算，
    /// 页未就绪时提示且不改标记。
    /// </summary>
    void ToggleMarkAtTarget()
    {
        if (!_vm.MarksEnabled || _vm.Provider is not { } provider)
        {
            return;
        }
        if (ResolveTargetViewRow() is not { } viewRow)
        {
            return;
        }
        if (!_vm.IsFilterActive)
        {
            _vm.ToggleMark(viewRow);   // 全量视图：视图行号即源文件行号
            return;
        }
        if (provider.TryGetCachedRow(viewRow) is not { } record)
        {
            _vm.ShowMarkTargetNotReady();
            return;
        }
        _vm.ToggleMark(record.Ord);
    }

    /// <summary>双击行号列：先单选并设锚点，再按 M 同一规则切换标记（design D4）。</summary>
    void ToggleMarkAtViewRow(long? viewRow)
    {
        if (viewRow is not { } row || !_vm.MarksEnabled || _vm.Provider is not { } provider)
        {
            return;
        }
        _gesture.Select(row);
        if (!_vm.IsFilterActive)
        {
            _vm.ToggleMark(row);   // 全量视图：视图行号即源文件行号
            return;
        }
        if (provider.TryGetCachedRow(row) is not { } record)
        {
            _vm.ShowMarkTargetNotReady();
            return;
        }
        _vm.ToggleMark(record.Ord);
    }

    /// <summary>
    /// F2 / Shift+F2（design D5）：全量视图内按源文件行号导航；过滤视图拒绝并提示原因。
    /// </summary>
    void NavigateMark(bool forward)
    {
        if (_vm.IsFilterActive)
        {
            _vm.ShowMarkNavDisabledInFilter();
            return;
        }
        if (!_vm.MarksEnabled || ResolveTargetViewRow() is not { } anchor)
        {
            return;
        }
        if (_vm.NavigateMark(forward, anchor) is not { } target)
        {
            return;   // 无结果 / 失败：视图与选择保持不动，状态栏已提示
        }
        _gesture.Select(target);
        OnScrollRequested(target);
        Scroller.Focus();
    }

    /// <summary>目标视图行：选择锚点 → 选择集首行 → 视口首行（design D4）。</summary>
    long? ResolveTargetViewRow()
    {
        var total = _vm.ViewRowCount > (ulong)long.MaxValue ? long.MaxValue : (long)_vm.ViewRowCount;
        if (total <= 0)
        {
            return null;
        }
        var firstVisible = Math.Clamp((long)(Scroller.Offset.Y / RowHeight), 0, total - 1);
        var anchor = _gesture.Anchor;
        var firstSelected = _selection.IsEmpty ? (long?)null : _selection.OrderedRanges[0].Start;
        var resolved = MarkTarget.Resolve(
            anchor,
            anchor is { } value && _selection.Contains(value),
            firstSelected,
            firstVisible);
        return resolved >= 0 && resolved < total ? resolved : null;
    }

    /// <summary>「仅看标记」复选框：点击立即按当前锚点重建；焦点不离开日志区。</summary>
    async void OnMarkedOnlyClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        await _vm.SetMarkedOnlyAsync(MarkedOnlyCheck.IsChecked == true, CurrentAnchorDocRow());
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
        var point = e.GetPosition(Scroller);
        var row = HitTestRow(point);
        // 双击行号列：切换标记并选中该行；其他列保持既有打开详情（design D4）
        if (MarkTarget.IsRowNumberColumn(point.X, _layout.Start(1)))
        {
            ToggleMarkAtViewRow(row);
            return;
        }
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
        _vm.ViewRowCount > (ulong)long.MaxValue ? long.MaxValue : (long)_vm.ViewRowCount,
        point.X,
        Scroller.Viewport.Width);

    // ── 过滤行与状态栏（design D7/D10） ──

    nint OnWndProcHook(nint hWnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (_imeSuppressor.ShouldHandle(message, lParam))
        {
            handled = true;
        }
        return 0;
    }

    void OnFilterBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed)
        {
            return;   // 输入法组合期间：回车确认候选、Esc 取消候选，不触发过滤
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ApplyFilterFromInputAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ClearFilterAndFocus();
        }
    }

    async Task ApplyFilterFromInputAsync()
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(_vm.FilterText))
        {
            // 空输入回车按清除处理，与 Esc 一致（含焦点交回日志区）
            ClearFilterAndFocus();
            return;
        }
        var action = await _vm.ApplyFilterAsync(CurrentAnchorDocRow());
        if (action == FilterAction.Cleared)
        {
            Scroller.Focus();   // 空输入回车按清除处理，焦点交回日志区
        }
    }

    void ClearFilterAndFocus()
    {
        if (_vm.IsFiltering)
        {
            return;
        }
        _vm.ClearFilter(VisibleFirstDocRow());
        Scroller.Focus();
    }

    /// <summary>套用过滤的锚点：当前可见首行对应的文档行号（命中视图未缓存时回退上次锚点）。</summary>
    long CurrentAnchorDocRow()
    {
        var provider = _vm.Provider;
        if (provider is null || provider.TotalRows == 0)
        {
            return 0;
        }
        var firstVisible = Math.Clamp((long)(Scroller.Offset.Y / RowHeight), 0, (long)provider.TotalRows - 1);
        if (!_vm.IsFilterActive)
        {
            return firstVisible;   // 全量视图：视图行号即文档行号
        }
        return provider.TryGetCachedRow(firstVisible)?.Ord ?? _vm.LastAppliedAnchorDocRow;
    }

    /// <summary>清除过滤的锚点：当前可见首行的源文件行号；空命中视图返回 null（回到套用前锚点）。</summary>
    long? VisibleFirstDocRow()
    {
        var provider = _vm.Provider;
        if (provider is null || provider.TotalRows == 0)
        {
            return null;
        }
        var firstVisible = Math.Clamp((long)(Scroller.Offset.Y / RowHeight), 0, (long)provider.TotalRows - 1);
        if (!_vm.IsFilterActive)
        {
            return firstVisible;
        }
        return provider.TryGetCachedRow(firstVisible)?.Ord;
    }

    void OnScrollRequested(long row)
    {
        void Apply()
        {
            UpdateViewport();
            var max = Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
            Scroller.Offset = new Vector(Scroller.Offset.X, Math.Clamp(row * RowHeight, 0, max));
        }
        // 等布局按新视图行数算出滚动范围后再定位，避免被旧 extent 夹住
        Dispatcher.UIThread.Post(Apply, DispatcherPriority.Loaded);
    }

    void OnChromeWheel(object? sender, PointerWheelEventArgs e)
    {
        // 悬停在过滤行 / 状态栏时，滚轮目标仍是日志列表
        var max = Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
        var y = Math.Clamp(Scroller.Offset.Y - e.Delta.Y * RowHeight * 3, 0, max);
        Scroller.Offset = new Vector(Scroller.Offset.X, y);
        e.Handled = true;
    }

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
