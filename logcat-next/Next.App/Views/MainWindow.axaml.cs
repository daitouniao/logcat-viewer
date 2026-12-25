using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Next.App.Controls;
using Next.App.Localization;
using Next.App.Selection;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.App.Views;

public partial class MainWindow : Window
{
    int _logFontSize = AppStorage.Settings.LogFontSize;
    double RowHeight => LogCanvas.RowHeightFor(_logFontSize);
    const double HeaderHeight = 22;
    const double SeparatorHitWidth = 7;

    readonly MainViewModel _vm = new(scheduleAutoApply: FilterAutoApplyTimer.Schedule);
    readonly RowSelection _selection = new();
    readonly SelectionGesture _gesture;
    /// <summary>条件输入框集合（本 change D5）：隧道绑定与快捷键让位判定共用。</summary>
    IReadOnlyList<Control> _conditionBoxes = [];
    ColumnLayout _layout;
    readonly List<SeparatorSlot> _separators = new();
    readonly ImeCommitSuppressor _imeSuppressor = new();
    readonly List<CheckBox> _levelChecks = new();
    Flyout? _levelFlyout;
    StackPanel? _levelPanel;
    TextBlock? _levelTitle;
    bool _levelOpen;
    bool _levelCancel;
    bool _levelSuppress;

    /// <summary>高级条件面板（design D8）：承载时间区间与崩溃类别，面板关闭统一生效。</summary>
    Flyout? _advancedFlyout;
    StackPanel? _advancedPanel;
    TextBlock? _advancedTitle;
    TextBox? _advancedFromBox;
    TextBox? _advancedToBox;
    readonly List<CheckBox> _advancedKindChecks = new();
    bool _advancedOpen;
    bool _advancedCancel;
    bool _advancedSuppress;
    Flyout? _tagOptionsFlyout;
    Flyout? _messageOptionsFlyout;
    RadioButton? _tagOpAny;
    RadioButton? _tagOpAll;
    CheckBox? _tagCaseCheck;
    CheckBox? _tagExcludeCheck;
    RadioButton? _msgOpAny;
    RadioButton? _msgOpAll;
    CheckBox? _msgCaseCheck;
    CheckBox? _msgExcludeCheck;

    /// <summary>
    /// 过滤收藏区（spec next/filter-favorites）：Tag / 正文复用既有文本选项浮层，
    /// APID / CTID 用各自的收藏浮层；收藏状态只在浮层内表达，不进内嵌钮高亮。
    /// </summary>
    FavoritesPanel? _tagFavorites;
    FavoritesPanel? _messageFavorites;
    FavoritesPanel? _apidFavorites;
    FavoritesPanel? _ctidFavorites;
    Flyout? _apidOptionsFlyout;
    Flyout? _ctidOptionsFlyout;
    bool _copying;

    /// <summary>右键按压位置（相对日志区）：菜单打开时据此命中目标行；键盘唤出为 null（design D2）。</summary>
    Point? _rightPressPoint;

    /// <summary>日志区上下文菜单实例：只建一次，打开时重建全部项（design D1）。</summary>
    ContextMenu? _logMenu;

    /// <summary>表头列选择菜单实例（仅 DLT 源可用，本 change D7）。</summary>
    ContextMenu? _headerMenu;

    int _dragColumn = -1;
    double _dragStartX;
    double _dragStartWidth;
    bool _dragChanged;
    readonly FollowScroll _follow = new();
    bool _captureWasActive;
    StatsPanelWindow? _statsWindow;
    StatsPanelViewModel? _statsPanelVm;
    DirTimelineWindow? _dirTimelineWindow;
    DirWorkspaceController? _dirWorkspace;
    DispatcherTimer? _dirWorkspaceScrollSave;

    /// <summary>固定列 id → 表头控件（列集驱动显隐与定位；未声明列的表头隐藏）。</summary>
    readonly Dictionary<string, TextBlock> _headerLabels;

    /// <summary>主窗口几何会话：拖动只缓存、关闭写一次（design D2/D3）。</summary>
    WindowGeometrySession? _geometrySession;

    public MainWindow()
    {
        InitializeComponent();
        Canvas.LogFontSize = _logFontSize;
        SyncFontSizeChecks();
        _layout = AppStorage.Settings.LayoutFor(
            NextSettingsService.LogcatFormat, ColumnLayout.LogcatDataColumns);
        _headerLabels = new Dictionary<string, TextBlock>
        {
            [ColumnLayout.RowColumnId] = HeaderNum,
            ["time"] = HeaderTime,
            ["timestamp"] = HeaderTimestamp,
            ["pid"] = HeaderPid,
            ["tid"] = HeaderTid,
            ["level"] = HeaderLevel,
            ["tag"] = HeaderTag,
            ["ecu"] = HeaderEcu,
            ["session"] = HeaderSession,
            ["mcnt"] = HeaderMcnt,
            ["noar"] = HeaderNoar,
            ["type"] = HeaderType,
            ["subtype"] = HeaderSubtype,
            ["apid"] = HeaderApid,
            ["ctid"] = HeaderCtid,
        };
        RefreshHeaderTexts();
        Canvas.Layout = _layout;
        BuildSeparators();
        LayoutHeader();
        // 目录工作区（dir-timeline 4.1）：过滤生效即落盘；滚动防抖落盘；关窗兜底落盘
        _vm.DirWorkspaceStateChanged += () => Dispatcher.UIThread.Post(SaveDirWorkspaceState);
        _dirWorkspaceScrollSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _dirWorkspaceScrollSave.Tick += (_, _) =>
        {
            _dirWorkspaceScrollSave?.Stop();
            SaveDirWorkspaceState();
        };
        Scroller.ScrollChanged += OnScrollerScrollChangedForWorkspace;
        Closed += (_, _) => SaveDirWorkspaceState();
        _layout.Changed += OnLayoutWidthChanged;
        ActualThemeVariantChanged += (_, _) => RefreshSeparatorBrushes();
        _gesture = new SelectionGesture(_selection);
        Canvas.Selection = _selection;
        _selection.Changed += () =>
        {
            var hasSelection = !_selection.IsEmpty;
            _vm.SetSelectionState(hasSelection);
            if (hasSelection)
            {
                _vm.NotifySelectionNonEmpty();   // 采集期选中即暂停跟随（spec 选中记录暂停跟随）
            }
        };
        Canvas.MarkView = _vm.MarkView;
        _vm.ConfirmCaptureClear = ConfirmClearCaptureLogAsync;
        _vm.ConfirmClearMarks = ConfirmClearMarksAsync;
        _vm.ConfirmFileChanged = ConfirmFileChangedAsync;
        _vm.ConfirmHugeFile = ConfirmHugeFileAsync;
        _vm.SetEntrySelector(ShowEntrySelectAsync);
        BuildLogContextMenu();
        BuildHeaderContextMenu();
        _vm.ColumnVisibilityChanged += OnColumnVisibilityChanged;
        _vm.ColumnSetApplied += OnColumnSetApplied;
        DataContext = _vm;
        Scroller.ScrollChanged += OnScrollChanged;
        // 采集期间上滚立即暂停跟随：滚轮与追加贴底同时发生时会互相拉扯造成闪烁
        Scroller.AddHandler(PointerWheelChangedEvent, OnScrollWheel, RoutingStrategies.Tunnel);
        // 滚动容器会先处理指针事件（滚动 / 焦点），用 handledEventsToo 保证仍能拿到点击做选行
        Scroller.AddHandler(PointerPressedEvent, OnLogPointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(Gestures.DoubleTappedEvent, OnLogDoubleTapped,
            RoutingStrategies.Bubble, handledEventsToo: true);
        // 文件拖放打开（design D1）：窗口级接受，handledEventsToo 保证子控件吞掉事件也能触发
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnFileDragEnterOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragEnterOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnFileDrop, RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, _) => UpdateViewport();
        FilterRow.SizeChanged += (_, _) => LayoutFilterRow();
        KeyDown += OnKeyDown;
        // 输入框内的回车 / Esc 走隧道阶段先于文本框处理；输入法组合期间不触发（design D10）
        // 框集合唯一数据源（本 change D5）：隧道绑定与快捷键让位判定共用，防新增框漏接
        _conditionBoxes = new Control[] { FilterBox, MinuteBox, PidBox, TidBox, TagBox,
            EcuBox, SessionBox, McntBox, NoarBox, TypeBox, SubtypeBox, ApidBox, CtidBox };
        foreach (var box in _conditionBoxes)
        {
            box.AddHandler(KeyDownEvent, OnConditionKeyDown, RoutingStrategies.Tunnel);
            box.TextInput += (_, _) => _vm.AutoApplySuspended = false;
            box.LostFocus += (_, _) => _vm.AutoApplySuspended = false;
        }
        BuildLevelFlyout();
        Deactivated += (_, _) =>
        {
            if (_levelOpen)
            {
                _levelFlyout?.Hide();   // 失焦收起按点击外部处理，应用本次勾选
            }
            if (_advancedOpen)
            {
                _advancedFlyout?.Hide();   // 失焦收起按点击外部处理，应用本次修改（design D8）
            }
        };
        if (OperatingSystem.IsWindows())
        {
            // Avalonia #20036：IME 组合提交后 DefWindowProc 补发 WM_IME_CHAR，丢弃重复字符
            Win32Properties.AddWndProcHookCallback(this, OnWndProcHook);
        }
        _vm.ScrollRequested += OnScrollRequested;
        // 跟随与选择互斥（spec 选中记录暂停跟随）：采集运行中恢复跟随时清空选择手势
        _vm.FollowResumedWhileCapturing += () => _gesture.Reset();
        _vm.AutoApplyDue += OnAutoApplyDue;
        var initialGeometry = ApplyInitialGeometry();
        _geometrySession = new WindowGeometrySession(
            initialGeometry.Rect, MapState(WindowState),
            settings => AppStorage.Settings.SetWindowGeometry(settings));
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                _geometrySession.ObserveState(MapState(WindowState),
                    WindowState == WindowState.Normal ? CaptureCurrentNormal() : null);
            }
        };
        // 移动与缩放只更新正常态缓存，不写盘（design D2）
        PositionChanged += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                _geometrySession.ObserveResize(CaptureCurrentNormal());
            }
        };
        SizeChanged += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                _geometrySession.ObserveResize(CaptureCurrentNormal());
            }
        };
        Closing += (_, _) => _geometrySession.OnClosing(MapState(WindowState),
            WindowState == WindowState.Normal ? CaptureCurrentNormal() : null);
        // 几何仅在关闭时写一次，置于既有收尾之后（design D2/D3）
        Closed += (_, _) =>
        {
            _vm.OnWindowClosed();
            _geometrySession.OnClosed(WindowGeometryResolver.DefaultRect(DisplayAreas(Screens.All)));
        };
        LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.PropertyChanged += OnStatsWiringChanged;
        AppStorage.Settings.RecentFilesChanged += OnRecentFilesChanged;
        RebuildRecentMenu();
        Opened += async (_, _) => await _vm.RefreshDevicesAsync();
    }

    /// <summary>启动恢复窗口几何：在 Opened 之前覆盖 XAML 默认 1200×720（design D3）。</summary>
    GeometryResolution ApplyInitialGeometry()
    {
        var scaling = Math.Max(1.0, RenderScaling);
        var displays = DisplayAreas(Screens.All);
        return WindowGeometryController.ApplyInitial(
            AppStorage.Settings.WindowGeometry, displays, scaling,
            (rect, maximized) =>
            {
                Position = new PixelPoint(
                    (int)Math.Round(rect.X * scaling), (int)Math.Round(rect.Y * scaling));
                Width = rect.Width;
                Height = rect.Height;
                WindowState = maximized ? WindowState.Maximized : WindowState.Normal;
            });
    }

    GeometryRect CaptureCurrentNormal() => WindowGeometryController.CaptureNormal(
        Position.X, Position.Y, Bounds.Width, Bounds.Height, Math.Max(1.0, RenderScaling));

    static GeometryWindowState MapState(WindowState state) => state switch
    {
        WindowState.Maximized => GeometryWindowState.Maximized,
        WindowState.Minimized => GeometryWindowState.Minimized,
        _ => GeometryWindowState.Normal,
    };

    /// <summary>Avalonia Screen 的物理像素 WorkingArea → DIP 工作区（design D4）。</summary>
    IReadOnlyList<DisplayArea> DisplayAreas(IEnumerable<Screen> screens)
    {
        var primary = Screens.Primary;
        return screens.Select(screen =>
        {
            var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var area = screen.WorkingArea;
            return new DisplayArea(
                new GeometryRect(area.X / scale, area.Y / scale, area.Width / scale, area.Height / scale),
                scale,
                ReferenceEquals(screen, primary));
        }).ToList();
    }

    /// <summary>
    /// 源格式列集落定：按新格式取布局实例并整体换装（画布、表头、分隔线、过滤行）。
    /// 同列集重复落定（如提升、重装载）时布局实例复用，不重建。
    /// </summary>
    void OnColumnSetApplied(string format, IReadOnlyList<string> dataColumnIds)
    {
        var layout = AppStorage.Settings.LayoutFor(format, dataColumnIds, _vm.MessageColumnVisible);
        if (ReferenceEquals(layout, _layout))
        {
            LayoutHeader();
            return;
        }
        var old = _layout;
        _layout = layout;
        Canvas.Layout = layout;
        if (old is not null)
        {
            old.Changed -= OnLayoutWidthChanged;
        }
        _layout.Changed += OnLayoutWidthChanged;
        ApplyHeaderLabels();
        RebuildSeparators();
        LayoutHeader();
    }

    /// <summary>表头文案按列声明的文案键刷新（语言切换后同批更新，spec 列集与列序随源格式）。</summary>
    void RefreshHeaderTexts()
    {
        ApplyHeaderLabels();
        ApplyMessageHeader();
    }

    /// <summary>固定列表头文案：取描述符列声明的文案键，未声明回退 `column.{id}`。</summary>
    void ApplyHeaderLabels()
    {
        var loc = LocalizationService.Instance;
        foreach (var pair in _headerLabels)
        {
            pair.Value.Text = pair.Key == ColumnLayout.RowColumnId
                ? "#"
                : loc[LabelKeyFor(pair.Key)];
        }
        ApplyMessageHeader();
    }

    /// <summary>正文列表头文案（DLT 用 `column.payload`，logcat 用 `column.message`）。</summary>
    void ApplyMessageHeader() =>
        HeaderMessage.Text = LocalizationService.Instance[LabelKeyFor(ColumnLayout.MessageColumnId)];

    /// <summary>某列的文案键：优先取描述符声明，未声明或旧引擎缺文案键时回退 `column.{id}`。</summary>
    string LabelKeyFor(string columnId)
    {
        var declared = _vm.ColumnLabelKey(columnId);
        return string.IsNullOrEmpty(declared) ? $"column.{columnId}" : declared;
    }

    void OnLayoutWidthChanged(object? sender, EventArgs e) => LayoutHeader();

    /// <summary>表头与分隔线位置取自 ColumnLayout，与自绘列起点同源（design D1）；
    /// 未声明的列（如 DLT 无进程、线程）隐藏对应表头。</summary>
    void LayoutHeader()
    {
        foreach (var pair in _headerLabels)
        {
            var index = _layout.IndexOf(pair.Key);
            pair.Value.IsVisible = index >= 0;
            if (index < 0)
            {
                continue;
            }
            // # 列表头与行号数字同步右移，让出崩溃角标槽位（design D2）
            var inset = index == 0 ? LogCanvas.NumberTextInset : LogCanvas.TextPadding;
            Avalonia.Controls.Canvas.SetLeft(pair.Value, inset + _layout.Start(index));
        }
        var messageIndex = _layout.ColumnCount - 1;
        HeaderMessage.IsVisible = _layout.HasMessage;
        Avalonia.Controls.Canvas.SetLeft(
            HeaderMessage, LogCanvas.TextPadding + _layout.Start(messageIndex));
        for (var i = 0; i < _separators.Count; i++)
        {
            Avalonia.Controls.Canvas.SetLeft(_separators[i].Hit, _layout.Start(i + 1) - SeparatorHitWidth / 2);
        }
        LayoutFilterRow();
    }

    /// <summary>
    /// 过滤行布局：各条件控件按对应列起点（列边界，与列头分隔线连续）与列宽定位；
    /// 正文框覆盖 Message 列，窄窗钳制到 0，保持右侧裁剪行为。行高固定 24 DIP。
    /// 源格式不含对应维度列（如 DLT 无进程、线程）时控件不呈现（spec 条件输入可用性）。
    /// </summary>
    void LayoutFilterRow()
    {
        var available = FilterRow.Bounds.Width;
        // 行首区只占序号列：夹紧到列宽并裁掉溢出，「仅看标记」文本让位给高级条件入口，
        // 避免序号列被拖窄后入口按钮压到分钟输入上（spec 各控件与对应列对齐、不占用输入框宽度）
        var startPanelWidth = Math.Max(0, _layout.Widths[0] - LogCanvas.TextPadding);
        Avalonia.Controls.Canvas.SetLeft(FilterStartPanel, LogCanvas.TextPadding);
        Avalonia.Controls.Canvas.SetTop(FilterStartPanel, 2);
        FilterStartPanel.Width = startPanelWidth;
        FilterStartPanel.MaxWidth = startPanelWidth;
        FilterStartPanel.ClipToBounds = true;
        // 级别入口移入行首区的规则已取消（本 change D2）：行首区只为高级条件入口预留宽度
        var reserved = StartPanelSpacing + OverlayButtonWidth;
        MarkedOnlyCheck.MaxWidth = Math.Max(0, startPanelWidth - reserved);

        PlaceDimensionBox(MinuteBox, "time");
        PlaceWithOverlayButton(PidBox, PidExcludeButton, "pid");
        PlaceWithOverlayButton(TidBox, TidExcludeButton, "tid");
        PlaceLevelEntry();
        PlaceWithOverlayButton(TagBox, TagOptionsButton, "tag");
        PlaceDimensionBox(EcuBox, "ecu");
        PlaceDimensionBox(SessionBox, "session");
        PlaceDimensionBox(McntBox, "mcnt");
        PlaceDimensionBox(NoarBox, "noar");
        PlaceDimensionBox(TypeBox, "type");
        PlaceDimensionBox(SubtypeBox, "subtype");
        PlaceWithOverlayButton(ApidBox, ApidOptionsButton, "apid");
        PlaceWithOverlayButton(CtidBox, CtidOptionsButton, "ctid");
        var messageIndex = _layout.ColumnCount - 1;
        // 正文选项钮（design D12）：内嵌输入框右缘（方案甲），输入框占满正文列；窄窗钳制保持右侧裁剪
        var messageWidth = Math.Max(0, _layout.MessageWidth(available));
        var messageLeft = _layout.Start(messageIndex);
        var messageVisible = _layout.HasMessage && messageWidth >= OverlayButtonWidth;
        FilterBox.IsVisible = messageVisible;
        MessageOptionsButton.IsVisible = messageVisible;
        if (messageVisible)
        {
            Avalonia.Controls.Canvas.SetLeft(FilterBox, messageLeft);
            Avalonia.Controls.Canvas.SetTop(FilterBox, 0);
            FilterBox.Width = messageWidth;
            PlaceOverlayButton(MessageOptionsButton, messageLeft + messageWidth);
        }
        UpdateFilterOptionVisuals();
    }

    /// <summary>
    /// 级别多选入口定位（本 change D2）：只在级别列可见时落在该列上方并按列宽铺满；
    /// 级别列不可见时入口不呈现，行首区不设替代位置。隐藏瞬间若面板展开，按 Esc 口径放弃并收起，
    /// 避免面板挂在隐藏控件上、又借「关闭即应用」提交一次待生效选择。
    /// </summary>
    void PlaceLevelEntry()
    {
        var placement = FilterRowLayout.PlaceFor(_layout, "level");
        if (!placement.Visible)
        {
            if (_levelOpen)
            {
                _levelCancel = true;
                _levelFlyout?.Hide();
            }
            LevelButton.IsVisible = false;
            return;
        }
        LevelButton.IsVisible = true;
        MoveChild(LevelButton, FilterRow, 1);
        LevelButton.Width = placement.Width;
        Avalonia.Controls.Canvas.SetLeft(LevelButton, placement.Left);
        Avalonia.Controls.Canvas.SetTop(LevelButton, 0);
    }

    /// <summary>把控件移到目标面板的指定位置（已在目标面板时只调整次序之外的属性）。</summary>
    static void MoveChild(Control child, Panel target, int index)
    {
        if (ReferenceEquals(child.Parent, target))
        {
            return;
        }
        (child.Parent as Panel)?.Children.Remove(child);
        var position = Math.Clamp(index, 0, target.Children.Count);
        target.Children.Insert(position, child);
    }

    /// <summary>内嵌钮宽（过滤行 overlay 钮统一 18 DIP，悬浮于输入框右缘）。</summary>
    const double OverlayButtonWidth = 18;

    /// <summary>行首区「仅看标记」与高级条件入口的间距（与 FilterStartPanel 的 Spacing 一致）。</summary>
    const double StartPanelSpacing = 4;

    /// <summary>内嵌钮定位（方案甲）：右缘对齐 boxRight，纵向与输入框居中。</summary>
    void PlaceOverlayButton(Button button, double boxRight)
    {
        Avalonia.Controls.Canvas.SetLeft(button, boxRight - OverlayButtonWidth - 1);
        Avalonia.Controls.Canvas.SetTop(button, 2);
        button.Width = OverlayButtonWidth;
    }

    /// <summary>
    /// 带内嵌选项钮的条件列（design D12 方案甲）：输入框占满整列宽，钮悬浮框内右缘；
    /// 该维度列不存在时输入框与钮一并隐藏（spec 按列集推导的条件输入可用性）。
    /// </summary>
    void PlaceWithOverlayButton(Control box, Button button, string columnId)
    {
        var placement = FilterRowLayout.PlaceFor(_layout, columnId);
        box.IsVisible = placement.Visible;
        button.IsVisible = placement.Visible;
        if (!placement.Visible)
        {
            return;
        }
        Avalonia.Controls.Canvas.SetLeft(box, placement.Left);
        Avalonia.Controls.Canvas.SetTop(box, 0);
        box.Width = placement.Width;
        PlaceOverlayButton(button, placement.Left + placement.Width);
    }

    /// <summary>按维度列 id 定位条件控件（决策在 FilterRowLayout.PlaceFor）；该维度未声明时不呈现。</summary>
    void PlaceDimensionBox(Control control, string columnId)
    {
        var placement = FilterRowLayout.PlaceFor(_layout, columnId);
        control.IsVisible = placement.Visible;
        if (!placement.Visible)
        {
            return;
        }
        Avalonia.Controls.Canvas.SetLeft(control, placement.Left);
        Avalonia.Controls.Canvas.SetTop(control, 0);
        control.Width = placement.Width;
    }

    void PlaceBox(Control control, int column, double? width = null)
    {
        Avalonia.Controls.Canvas.SetLeft(control, LogCanvas.TextPadding + _layout.Start(column));
        Avalonia.Controls.Canvas.SetTop(control, 0);
        control.Width = Math.Max(0, width ?? _layout.Widths[column]);
    }

    /// <summary>
    /// 文本维度选项浮层（design D12）：组合方式（任一 / 全部）、区分大小写、排除。
    /// 勾选即经视图模型生效（走防抖与等价判定链路），浮层常驻状态与输入解耦。
    /// <paramref name="contentPanel"/> 回传内容面板，供追加收藏区（spec 收藏区入口）。
    /// </summary>
    void BuildTextOptionsFlyout(ref Flyout? flyout, string titleKey, ref RadioButton? opAny, ref RadioButton? opAll,
        ref CheckBox? caseCheck, ref CheckBox? excludeCheck, Action onChanged, out StackPanel? contentPanel)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Instance[titleKey],
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 2),
        });

        opAny = new RadioButton
        {
            GroupName = "op",
            Content = LocalizationService.Instance["Filter.Options.AnyValue"],
        };
        opAll = new RadioButton
        {
            GroupName = "op",
            Content = LocalizationService.Instance["Filter.Options.AllValues"],
        };
        opAny.Checked += (_, _) => onChanged();
        opAll.Checked += (_, _) => onChanged();
        panel.Children.Add(opAny);
        panel.Children.Add(opAll);

        caseCheck = new CheckBox { Content = LocalizationService.Instance["Filter.Options.CaseSensitive"] };
        excludeCheck = new CheckBox { Content = LocalizationService.Instance["Filter.Options.Exclude"] };
        caseCheck.Checked += (_, _) => onChanged();
        caseCheck.Unchecked += (_, _) => onChanged();
        excludeCheck.Checked += (_, _) => onChanged();
        excludeCheck.Unchecked += (_, _) => onChanged();
        panel.Children.Add(caseCheck);
        panel.Children.Add(excludeCheck);

        contentPanel = panel;
        flyout = new Flyout { Content = panel };
    }

    /// <summary>打开 Tag 选项浮层：先按当前选项同步勾选态。</summary>
    void OnTagOptionsClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        _tagOptionsFlyout ??= BuildTagOptionsFlyout();
        SyncTextOptionsFlyout(_vm.Filter.TagOptions, _tagOpAny, _tagOpAll, _tagCaseCheck, _tagExcludeCheck);
        _tagFavorites?.Refresh();
        _tagOptionsFlyout.ShowAt(TagOptionsButton);
    }

    Flyout BuildTagOptionsFlyout()
    {
        BuildTextOptionsFlyout(ref _tagOptionsFlyout, "Filter.Options.TagTitle",
            ref _tagOpAny, ref _tagOpAll, ref _tagCaseCheck, ref _tagExcludeCheck,
            () =>
            {
                if (_tagOpAny is not { } any || _tagOpAll is not { } all || _tagCaseCheck is not { } c || _tagExcludeCheck is not { } x)
                {
                    return;
                }
                _vm.TagOptions = new FilterTextOptions(all.IsChecked == true, c.IsChecked == true, x.IsChecked == true);
            }, out var content);
        _tagFavorites = CreateFavoritesPanel(FavoriteDimension.Tag);
        content!.Children.Add(_tagFavorites.Root);
        return _tagOptionsFlyout!;
    }

    /// <summary>打开正文选项浮层。</summary>
    void OnMessageOptionsClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        _messageOptionsFlyout ??= BuildMessageOptionsFlyout();
        SyncTextOptionsFlyout(_vm.Filter.MessageOptions, _msgOpAny, _msgOpAll, _msgCaseCheck, _msgExcludeCheck);
        _messageFavorites?.Refresh();
        _messageOptionsFlyout.ShowAt(MessageOptionsButton);
    }

    Flyout BuildMessageOptionsFlyout()
    {
        BuildTextOptionsFlyout(ref _messageOptionsFlyout, "Filter.Options.MessageTitle",
            ref _msgOpAny, ref _msgOpAll, ref _msgCaseCheck, ref _msgExcludeCheck,
            () =>
            {
                if (_msgOpAny is not { } any || _msgOpAll is not { } all || _msgCaseCheck is not { } c || _msgExcludeCheck is not { } x)
                {
                    return;
                }
                _vm.MessageOptions = new FilterTextOptions(all.IsChecked == true, c.IsChecked == true, x.IsChecked == true);
            }, out var content);
        _messageFavorites = CreateFavoritesPanel(FavoriteDimension.Message);
        content!.Children.Add(_messageFavorites.Root);
        return _messageOptionsFlyout!;
    }

    // ── 过滤收藏（spec next/filter-favorites） ──

    /// <summary>打开 APID 收藏浮层（仅收藏区；该维度无组合方式等文本选项）。</summary>
    void OnApidOptionsClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        if (_apidOptionsFlyout is null)
        {
            _apidOptionsFlyout = BuildFavoritesOnlyFlyout(FavoriteDimension.Apid, ref _apidFavorites);
        }
        _apidFavorites?.Refresh();
        _apidOptionsFlyout.ShowAt(ApidOptionsButton);
    }

    /// <summary>打开 CTID 收藏浮层（仅收藏区）。</summary>
    void OnCtidOptionsClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        if (_ctidOptionsFlyout is null)
        {
            _ctidOptionsFlyout = BuildFavoritesOnlyFlyout(FavoriteDimension.Ctid, ref _ctidFavorites);
        }
        _ctidFavorites?.Refresh();
        _ctidOptionsFlyout.ShowAt(CtidOptionsButton);
    }

    /// <summary>仅含收藏区的浮层（APID / CTID）。</summary>
    Flyout BuildFavoritesOnlyFlyout(FavoriteDimension dimension, ref FavoritesPanel? panel)
    {
        var content = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        panel = CreateFavoritesPanel(dimension);
        content.Children.Add(panel.Root);
        return new Flyout { Content = content };
    }

    FavoritesPanel CreateFavoritesPanel(FavoriteDimension dimension) => new(
        dimension,
        () => CurrentDimensionText(dimension),
        () => _vm.FavoritesFor(dimension),
        text => ToggleFavorite(dimension, text),
        text => ApplyFavorite(dimension, text),
        () => ClearFavoritesAsync(dimension));

    /// <summary>某维度的当前输入文本（收藏 / 移除动作与当前项标记的判据）。</summary>
    string CurrentDimensionText(FavoriteDimension dimension) => dimension switch
    {
        FavoriteDimension.Tag => _vm.TagText,
        FavoriteDimension.Message => _vm.FilterText,
        FavoriteDimension.Apid => _vm.ApidText,
        _ => _vm.CtidText,
    };

    /// <summary>收藏 / 取消收藏：走视图模型（状态栏反馈 + 落盘），随后刷新收藏区。</summary>
    void ToggleFavorite(FavoriteDimension dimension, string text)
    {
        _vm.ToggleFavorite(dimension, text);
        // 刷新延到下一轮事件循环：收藏区当前正处理收藏按钮的点击，先移除自身会打断派发
        Dispatcher.UIThread.Post(() => RefreshFavoritesPanel(dimension));
    }

    /// <summary>
    /// 应用某条收藏（spec 应用收藏）：写回该维度输入（沿用防抖自动生效），
    /// 收起浮层、焦点回输入框、光标置于末尾。
    /// </summary>
    void ApplyFavorite(FavoriteDimension dimension, string text)
    {
        switch (dimension)
        {
            case FavoriteDimension.Tag:
                _vm.TagText = text;
                break;
            case FavoriteDimension.Message:
                _vm.FilterText = text;
                break;
            case FavoriteDimension.Apid:
                _vm.ApidText = text;
                break;
            default:
                _vm.CtidText = text;
                break;
        }
        CloseFavoritesFlyout(dimension);
        // 浮层收起后再回焦与置尾（延一轮事件循环，避免浮层关闭过程抢回焦点）
        Dispatcher.UIThread.Post(() => FocusDimensionInput(dimension));
    }

    void CloseFavoritesFlyout(FavoriteDimension dimension)
    {
        switch (dimension)
        {
            case FavoriteDimension.Tag:
                _tagOptionsFlyout?.Hide();
                break;
            case FavoriteDimension.Message:
                _messageOptionsFlyout?.Hide();
                break;
            case FavoriteDimension.Apid:
                _apidOptionsFlyout?.Hide();
                break;
            default:
                _ctidOptionsFlyout?.Hide();
                break;
        }
    }

    /// <summary>焦点回该维度输入框，光标置于末尾。</summary>
    void FocusDimensionInput(FavoriteDimension dimension)
    {
        var box = dimension switch
        {
            FavoriteDimension.Tag => TagBox,
            FavoriteDimension.Message => FilterBox,
            FavoriteDimension.Apid => ApidBox,
            _ => CtidBox,
        };
        box.Focus();
        if (box is TextBox text)
        {
            text.CaretIndex = text.Text?.Length ?? 0;
        }
    }

    /// <summary>清空某维度收藏（模态确认通过后执行；反馈走状态栏）。</summary>
    async Task ClearFavoritesAsync(FavoriteDimension dimension)
    {
        if (!await ConfirmClearFavoritesAsync(dimension))
        {
            return;
        }
        _vm.ClearFavorites(dimension);
        RefreshFavoritesPanel(dimension);
    }

    /// <summary>刷新指定维度的收藏区（浮层展开 / 收藏变更后）。</summary>
    void RefreshFavoritesPanel(FavoriteDimension dimension)
    {
        var panel = dimension switch
        {
            FavoriteDimension.Tag => _tagFavorites,
            FavoriteDimension.Message => _messageFavorites,
            FavoriteDimension.Apid => _apidFavorites,
            _ => _ctidFavorites,
        };
        panel?.Refresh();
    }

    /// <summary>清空收藏确认（沿用既有模态确认窗口模式，文案随运行时语言切换）。</summary>
    async Task<bool> ConfirmClearFavoritesAsync(FavoriteDimension dimension)
    {
        var loc = LocalizationService.Instance;
        var ok = new Button { Content = loc["Capture.ClearConfirmOk"], IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = loc["Capture.ClearConfirmCancel"], IsCancel = true };
        var dialog = new Window
        {
            Title = loc["Filter.Favorites.ClearConfirmTitle"],
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = string.Format(loc["Filter.Favorites.ClearConfirmText"], _vm.FavoriteDimensionLabel(dimension)),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { ok, cancel },
                    },
                },
            },
        };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    static void SyncTextOptionsFlyout(FilterTextOptions options, RadioButton? opAny, RadioButton? opAll,
        CheckBox? caseCheck, CheckBox? excludeCheck)
    {
        if (opAny is not null)
        {
            opAny.IsChecked = !options.AllValues;
        }
        if (opAll is not null)
        {
            opAll.IsChecked = options.AllValues;
        }
        if (caseCheck is not null)
        {
            caseCheck.IsChecked = options.CaseSensitive;
        }
        if (excludeCheck is not null)
        {
            excludeCheck.IsChecked = options.Exclude;
        }
    }

    /// <summary>PID / TID 排除开关（design D12）：点击即切换，激活态以强调色边框呈现。</summary>
    void OnPidExcludeClick(object? sender, RoutedEventArgs e)
    {
        _vm.PidExclude = !_vm.PidExclude;
    }

    void OnTidExcludeClick(object? sender, RoutedEventArgs e)
    {
        _vm.TidExclude = !_vm.TidExclude;
    }

    /// <summary>内嵌选项钮视觉：激活（非缺省口径）前景转强调色（方案甲）。</summary>
    void UpdateFilterOptionVisuals()
    {
        SetActiveVisual(TagOptionsButton, !_vm.Filter.TagOptions.IsDefault);
        SetActiveVisual(MessageOptionsButton, !_vm.Filter.MessageOptions.IsDefault);
        SetActiveVisual(PidExcludeButton, _vm.Filter.PidExclude);
        SetActiveVisual(TidExcludeButton, _vm.Filter.TidExclude);
        UpdateAdvancedButtonVisual();
    }

    void SetActiveVisual(Button? button, bool active)
    {
        if (button is null)
        {
            return;
        }
        // 内嵌钮（方案甲）：无边框，以前景色区分激活态
        button.BorderThickness = new Thickness(0);
        button.Foreground = ThemeBrush(active ? "Accent" : "Text.Muted");
    }

    /// <summary>级别多选面板（design D5）：固定英文全称，勾选只更新选择，关闭时批量生效。</summary>
    void BuildLevelFlyout()
    {
        _levelPanel = new StackPanel { Spacing = 2, Margin = new Thickness(8) };
        _levelTitle = new TextBlock
        {
            Text = LocalizationService.Instance["Filter.Level.Title"],
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        };
        _levelPanel.Children.Add(_levelTitle);
        foreach (var level in FilterConditions.Levels)
        {
            var check = new CheckBox
            {
                Content = level.Label,
                Tag = level.Code,
                IsChecked = (_vm.LevelMask & FilterConditions.MaskForCode(level.Code)) != 0,
            };
            check.PropertyChanged += (_, args) =>
            {
                if (args.Property == CheckBox.IsCheckedProperty)
                {
                    OnLevelCheckChanged(check.Tag is int code ? code : 0, check.IsChecked == true);
                }
            };
            _levelChecks.Add(check);
            _levelPanel.Children.Add(check);
        }
        _levelPanel.AddHandler(KeyDownEvent, OnLevelPanelKeyDown, RoutingStrategies.Tunnel);
        _levelFlyout = new Flyout { Content = _levelPanel };
        _levelFlyout.Closed += (_, _) => OnLevelFlyoutClosed();
        UpdateLevelButtonVisual();
    }

    void OnLevelButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_levelFlyout is null)
        {
            return;
        }
        if (_levelOpen)
        {
            _levelFlyout.Hide();
            return;
        }
        SyncLevelChecks();
        _levelCancel = false;
        _levelSuppress = false;
        _vm.AutoApplySuspended = true;   // 面板展开期间不自动生效，关闭时统一提交
        _levelFlyout.ShowAt(LevelButton);
        _levelOpen = true;
        UpdateLevelButtonVisual();
    }

    void OnLevelCheckChanged(int code, bool selected)
    {
        if (_levelSuppress)
        {
            return;
        }
        var mask = _vm.LevelMask;
        var bit = FilterConditions.MaskForCode(code);
        _vm.LevelMask = selected ? mask | bit : mask & ~bit;
        UpdateLevelButtonVisual();
    }

    void OnLevelPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _levelCancel = true;
            _levelFlyout?.Hide();   // Esc 关闭放弃本次勾选（spec 级别多选的交互）
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down))
        {
            return;
        }
        var index = _levelChecks.FindIndex(check => check.IsKeyboardFocusWithin);
        if (index < 0)
        {
            index = 0;
        }
        var next = e.Key == Key.Down
            ? Math.Min(_levelChecks.Count - 1, index + 1)
            : Math.Max(0, index - 1);
        _levelChecks[next].Focus();
        e.Handled = true;
    }

    void OnLevelFlyoutClosed()
    {
        _levelOpen = false;
        _vm.AutoApplySuspended = false;
        var cancel = _levelCancel;
        var suppress = _levelSuppress;
        _levelCancel = false;
        _levelSuppress = false;
        if (cancel || suppress)
        {
            _vm.RestoreAppliedLevels();
            SyncLevelChecks();
            UpdateLevelButtonVisual();
            return;
        }
        UpdateLevelButtonVisual();
        _ = ApplyFilterFromInputAsync();
    }

    void SyncLevelChecks()
    {
        _levelSuppress = true;
        foreach (var check in _levelChecks)
        {
            check.IsChecked = (_vm.LevelMask & FilterConditions.MaskForCode(check.Tag is int code ? code : 0)) != 0;
        }
        _levelSuppress = false;
    }

    void UpdateLevelButtonVisual()
    {
        var active = FilterConditions.IsLevelEnabled(_vm.LevelMask);
        LevelButton.BorderBrush = ThemeBrush(active ? "Accent" : "Surface.Border");
        LevelButton.BorderThickness = new Thickness(1);
        var summary = FilterConditions.LevelSummary(_vm.LevelMask);
        ToolTip.SetTip(LevelButton, summary.Length > 0
            ? summary
            : LocalizationService.Instance["Filter.Level.Tooltip"]);
    }

    /// <summary>高级类别编码到既有类别名资源键（复用 Crash.Kind.*，design D6）。</summary>
    static string AdvancedKindKey(int kind) => kind switch
    {
        0 => "Crash.Kind.Java",
        1 => "Crash.Kind.Native",
        2 => "Crash.Kind.Anr",
        _ => "Crash.Kind.Tombstone",
    };

    /// <summary>
    /// 高级条件面板（design D8）：时间区间起止输入与四个崩溃类别复选框。
    /// 复用级别面板口径——面板内勾选与输入只更新状态，面板关闭统一生效；
    /// Esc 放弃本次修改，Enter 立即生效；时间区间对文件视图与采集视图都可用（本 change D4）。
    /// </summary>
    void BuildAdvancedFlyout()
    {
        var loc = LocalizationService.Instance;
        _advancedPanel = new StackPanel { Spacing = 6, Margin = new Thickness(10), MinWidth = 250 };
        _advancedTitle = new TextBlock
        {
            Text = loc["Filter.Advanced.Title"],
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 2),
        };
        _advancedPanel.Children.Add(_advancedTitle);

        _advancedFromBox = new TextBox { Watermark = loc["Filter.Advanced.TimeFrom"], Height = 26 };
        _advancedToBox = new TextBox { Watermark = loc["Filter.Advanced.TimeTo"], Height = 26 };
        _advancedFromBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                _vm.TimeFromText = _advancedFromBox.Text ?? "";
            }
        };
        _advancedToBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                _vm.TimeToText = _advancedToBox.Text ?? "";
            }
        };
        _advancedPanel.Children.Add(_advancedFromBox);
        _advancedPanel.Children.Add(_advancedToBox);

        for (var kind = 0; kind <= 3; kind++)
        {
            var check = new CheckBox
            {
                Content = loc[AdvancedKindKey(kind)],
                Tag = kind,
            };
            check.PropertyChanged += (_, args) =>
            {
                if (args.Property == CheckBox.IsCheckedProperty)
                {
                    OnAdvancedKindChanged();
                }
            };
            _advancedKindChecks.Add(check);
            _advancedPanel.Children.Add(check);
        }

        _advancedPanel.AddHandler(KeyDownEvent, OnAdvancedPanelKeyDown, RoutingStrategies.Tunnel);
        _advancedFlyout = new Flyout { Content = _advancedPanel };
        _advancedFlyout.Closed += (_, _) => OnAdvancedFlyoutClosed();
        UpdateAdvancedButtonVisual();
    }

    void OnAdvancedKindChanged()
    {
        if (_advancedSuppress)
        {
            return;
        }
        var kinds = new List<int>();
        foreach (var check in _advancedKindChecks)
        {
            if (check.IsChecked == true && check.Tag is int kind)
            {
                kinds.Add(kind);
            }
        }
        _vm.CrashKinds = kinds;
        UpdateAdvancedButtonVisual();
    }

    void OnAdvancedFilterClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;   // 无文档 / 查询进行中 / 收尾中不可展开（spec 高级条件入口与面板）
        }
        if (_advancedFlyout is null)
        {
            BuildAdvancedFlyout();
        }
        if (_advancedOpen)
        {
            _advancedFlyout!.Hide();
            return;
        }
        SyncAdvancedPanel();
        _advancedCancel = false;
        _vm.AutoApplySuspended = true;   // 面板展开期间文本条件不自动生效，关闭时统一提交（design D8）
        _advancedFlyout!.ShowAt(AdvancedFilterButton);
        _advancedOpen = true;
        UpdateAdvancedButtonVisual();
    }

    void SyncAdvancedPanel()
    {
        _advancedFromBox!.Text = _vm.TimeFromText;
        _advancedToBox!.Text = _vm.TimeToText;
        // 时间区间对文件视图与采集视图都可用（本 change D4）：入口可用性由文档与查询态决定，
        // 不再因采集态禁用；进入采集时该条件按快照保留。
        var enabled = _vm.FilterEnabled;
        _advancedFromBox.IsEnabled = enabled;
        _advancedToBox.IsEnabled = enabled;
        _advancedSuppress = true;
        foreach (var check in _advancedKindChecks)
        {
            check.IsChecked = check.Tag is int kind && _vm.CrashKinds.Contains(kind);
        }
        _advancedSuppress = false;
    }

    void OnAdvancedPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _advancedCancel = true;
            _advancedFlyout?.Hide();   // Esc 放弃本次修改（spec 高级条件入口与面板）
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            _advancedFlyout?.Hide();   // Enter 立即生效，等同关闭面板统一提交
            e.Handled = true;
        }
    }

    void OnAdvancedFlyoutClosed()
    {
        _advancedOpen = false;
        _vm.AutoApplySuspended = false;
        var cancel = _advancedCancel;
        _advancedCancel = false;
        if (cancel)
        {
            _vm.RestoreAppliedAdvanced();
            SyncAdvancedPanel();
            UpdateAdvancedButtonVisual();
            return;
        }
        UpdateAdvancedButtonVisual();
        _ = ApplyFilterFromInputAsync();
    }

    void UpdateAdvancedButtonVisual()
    {
        var active = _vm.Filter.TimeFromInput.Length > 0
            || _vm.Filter.TimeToInput.Length > 0
            || _vm.Filter.CrashKinds.Count > 0;
        AdvancedFilterButton.BorderBrush = ThemeBrush(active ? "Accent" : "Surface.Border");
        AdvancedFilterButton.BorderThickness = new Thickness(1);
    }

    /// <summary>高级面板文案随语言刷新（标题、占位、类别名）。</summary>
    void RefreshAdvancedTexts()
    {
        var loc = LocalizationService.Instance;
        if (_advancedTitle is not null)
        {
            _advancedTitle.Text = loc["Filter.Advanced.Title"];
        }
        if (_advancedFromBox is not null)
        {
            _advancedFromBox.Watermark = loc["Filter.Advanced.TimeFrom"];
        }
        if (_advancedToBox is not null)
        {
            _advancedToBox.Watermark = loc["Filter.Advanced.TimeTo"];
        }
        foreach (var check in _advancedKindChecks)
        {
            if (check.Tag is int kind)
            {
                check.Content = loc[AdvancedKindKey(kind)];
            }
        }
        UpdateAdvancedButtonVisual();
    }

    void UpdateErrorBorders()
    {
        var field = _vm.FilterErrorField;
        SetInvalid(FilterBox, field == FilterField.Message);
        SetInvalid(TagBox, field == FilterField.Tag);
        SetInvalid(PidBox, field == FilterField.Pid);
        SetInvalid(TidBox, field == FilterField.Tid);
        SetInvalid(MinuteBox, field == FilterField.Minute);
        SetInvalid(EcuBox, field == FilterField.Ecu);
        SetInvalid(SessionBox, field == FilterField.Session);
        SetInvalid(McntBox, field == FilterField.Mcnt);
        SetInvalid(NoarBox, field == FilterField.Noar);
        SetInvalid(TypeBox, field == FilterField.Type);
        SetInvalid(SubtypeBox, field == FilterField.Subtype);
        SetInvalid(ApidBox, field == FilterField.Apid);
        SetInvalid(CtidBox, field == FilterField.Ctid);
        if (_advancedFromBox is { } fromBox)
        {
            SetInvalid(fromBox, field is FilterField.TimeFrom or FilterField.TimeRange);
        }
        if (_advancedToBox is { } toBox)
        {
            SetInvalid(toBox, field is FilterField.TimeTo or FilterField.TimeRange);
        }
    }

    static void SetInvalid(TextBox box, bool invalid)
    {
        if (invalid)
        {
            box.Classes.Add("invalid");
        }
        else
        {
            box.Classes.Remove("invalid");
        }
    }

    bool IsFilterControlFocused() =>
        _conditionBoxes.Any(box => box.IsKeyboardFocusWithin)
        || LevelButton.IsKeyboardFocusWithin
        || AdvancedFilterButton.IsKeyboardFocusWithin
        || _levelOpen
        || _advancedOpen;

    /// <summary>列边界透明命中区与 1 DIP 分隔线（design D5），数量随当前列集（本 change D1）。</summary>
    void BuildSeparators()
    {
        for (var i = 0; i < _layout.FixedColumnCount; i++)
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

    /// <summary>列集变化时重建分隔线命中区：先移除旧命中区再按新列数生成。</summary>
    void RebuildSeparators()
    {
        _dragColumn = -1;
        _dragChanged = false;
        foreach (var slot in _separators)
        {
            HeaderCanvas.Children.Remove(slot.Hit);
        }
        _separators.Clear();
        BuildSeparators();
        LayoutHeader();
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
        UpdateLevelButtonVisual();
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
            AppStorage.Settings.SetColumnWidths(_vm.SourceFormat, _layout.WidthMap());
        }
        Scroller.Focus();
    }

    void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        Canvas.OffsetY = Scroller.Offset.Y;
        UpdateViewport();
        var following = _follow.Observe(Scroller.Offset.Y, MaxScroll());
        if (following != _vm.FollowEnabled)
        {
            _vm.FollowEnabled = following;   // 上滚自动关、回底自动开，复选框同步
        }
    }

    void OnScrollWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y > 0)
        {
            _vm.FollowEnabled = false;   // 立即关闭跟随，避免排队中的贴底把视图拽回底部
        }
    }

    double MaxScroll() => Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);

    /// <summary>跟随状态下列表贴底（必须在滚动范围更新后调用；已贴底时不再重复设置）。</summary>
    void ScrollToBottom()
    {
        var max = MaxScroll();
        if (Math.Abs(Scroller.Offset.Y - max) < 0.5)
        {
            return;
        }
        Scroller.Offset = new Vector(Scroller.Offset.X, max);
    }

    void UpdateViewport()
    {
        Canvas.ViewportHeight = Scroller.Viewport.Height;
        // 虚拟内容高度 = 当前视图行数 × 行高（命中视图的滚动范围与命中数一致）；
        // 只在高度真的变化时赋值，避免每次滚动 / 追加都触发一次布局重排。
        // 注意：初始 Height 是 NaN（Auto），NaN 比较恒为 false，必须先判 NaN 再赋值。
        var height = _vm.ViewRowCount > 0 ? _vm.ViewRowCount * RowHeight : 0;
        if (double.IsNaN(ScrollSpace.Height) || Math.Abs(ScrollSpace.Height - height) > 0.5)
        {
            ScrollSpace.Height = height;
        }
        // 采集视图按视口首行淘汰远期页（design D5）
        if (_vm.Provider is LivePageProvider live)
        {
            live.SetViewport((long)Math.Max(0, Scroller.Offset.Y / RowHeight));
        }
    }

    /// <summary>
    /// 统计弹窗联动（design D3/D9）：文档不可用（关闭 / 采集启动 / 装载开始）自动关窗；
    /// 口径版本变化（过滤生效 / 清除、换文件装载完成）触发弹窗刷新。
    /// </summary>
    void OnStatsWiringChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.StatsEnabled))
        {
            if (!_vm.StatsEnabled)
            {
                _statsWindow?.Close();
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.StatsScopeVersion))
        {
            _statsPanelVm?.OnScopeChanged();
        }
    }

    /// <summary>统计与崩溃入口：单实例弹窗（已开则前置），非模态与主窗口并存（design D1）。</summary>
    void OnStatsClick(object? sender, RoutedEventArgs e)
    {
        if (_statsWindow is { } existing && existing.IsVisible)
        {
            existing.Activate();
            return;
        }
        if (_statsPanelVm is null)
        {
            _statsPanelVm = _vm.CreateStatsPanelViewModel();
            _statsPanelVm.CrashActivated += OnStatsCrashActivated;
        }
        _statsWindow = new StatsPanelWindow(LocalizationService.Instance, _statsPanelVm);
        _statsWindow.Closed += (_, _) => _statsWindow = null;
        _statsWindow.Show(this);
    }

    /// <summary>
    /// 目录时间轴入口（dir-timeline spec「菜单入口与非模态弹窗」）：先选目录，再以非模态弹窗打开；
    /// 已开则前置。扫描在 core 线程推进，主界面照常可滚动、过滤与打开文档。
    /// </summary>
    async void OnDirTimelineClick(object? sender, RoutedEventArgs e)
    {
        if (_dirTimelineWindow is { } existing && existing.IsVisible)
        {
            existing.Activate();
            return;
        }
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = LocalizationService.Instance["DirTimeline.PickFolder"],
            AllowMultiple = false,
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path)
        {
            return;
        }
        var workspace = new DirWorkspaceController(DirWorkspaceStore.Default, path);
        var viewModel = new DirTimelineViewModel(LocalizationService.Instance, path);
        viewModel.OpenRequested += (fullPath, entry, jumpTime) =>
            _ = OpenDirDocumentAsync(workspace, fullPath, entry, jumpTime);
        _dirTimelineWindow = new DirTimelineWindow(LocalizationService.Instance, viewModel);
        _dirTimelineWindow.Closed += (_, _) => _dirTimelineWindow = null;
        _dirTimelineWindow.Show(this);
    }

    /// <summary>
    /// 打开目录内文档（dir-timeline 4.2）：先落盘当前文档状态，再装载目标（旧源被顶替，
    /// 不存在双文档并存）；随后按时刻跳转，或恢复该文件的每文件状态（4.3）。
    /// </summary>
    async Task OpenDirDocumentAsync(DirWorkspaceController workspace, string fullPath, string? entry, string? jumpTime)
    {
        if (_vm.CaptureActive)
        {
            _vm.ShowOpenDisabledWhileCapturing();
            return;
        }
        SaveDirWorkspaceState();   // 先落盘再关旧（切换发起时当前文档状态先行落盘）
        _dirWorkspace = workspace;
        workspace.OnOpened(fullPath);
        await _vm.LoadFileAsync(fullPath, entry: entry);
        if (_vm.ViewRowCount == 0)
        {
            return;
        }
        if (jumpTime is { } time)
        {
            JumpToDirTime(time);
            return;
        }
        // 无时刻打开：恢复每文件状态（过滤走既有生效链路；滚动仅全量视图）
        if (workspace.StateOf(fullPath) is { } state)
        {
            await _vm.RestoreDirWorkspaceSnapshotAsync(state.Filter);
            if (state.ScrollRow is { } row && !_vm.IsFilterActive && row < (long)_vm.ViewRowCount)
            {
                OnScrollRequested(row, 0);
            }
        }
    }

    /// <summary>跳转到时刻（dir-timeline 5.1）：定位首个 ≥ 时刻的行并走 jump-to-hit 链路。</summary>
    void JumpToDirTime(string time)
    {
        if (_vm.LocateDocRowForTime(time) is not { } row)
        {
            return;
        }
        _gesture.Select(row);
        OnScrollRequested(row, 0);
        Scroller.Focus();
    }

    /// <summary>
    /// 落盘当前目录工作区文档状态（dir-timeline 4.1）：过滤快照 + 滚动行；
    /// 标记由引擎按文档路径自持久化，不在此重复。未跟踪文档（非目录工作区打开）忽略。
    /// </summary>
    void SaveDirWorkspaceState()
    {
        if (_dirWorkspace is not { } workspace || workspace.CurrentRel is null || _vm.Provider is null)
        {
            return;
        }
        long? scroll = null;
        if (_vm.ViewRowCount > 0)
        {
            var first = (long)(Scroller.Offset.Y / RowHeight);
            scroll = Math.Clamp(first, 0, (long)_vm.ViewRowCount - 1);
        }
        workspace.PersistCurrent(_vm.CaptureDirWorkspaceSnapshot(), scroll);
    }

    /// <summary>目录内 LRU 循环切换（Ctrl+Tab / Ctrl+Shift+Tab，dir-timeline 4.2）。</summary>
    void CycleDirWorkspace(bool forward)
    {
        if (_dirWorkspace is not { } workspace || _vm.Provider is null)
        {
            return;
        }
        if (workspace.NextInLru(forward) is not { } rel)
        {
            return;
        }
        _ = OpenDirDocumentAsync(workspace, Path.Combine(workspace.Directory, rel.Replace('/', Path.DirectorySeparatorChar)), null, null);
    }

    /// <summary>滚动变化（dir-timeline 4.1）：防抖落盘滚动行，变更即落盘不待切换。</summary>
    void OnScrollerScrollChangedForWorkspace(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.Y == 0 || _dirWorkspace is not { CurrentRel: not null })
        {
            return;
        }
        _dirWorkspaceScrollSave?.Stop();
        _dirWorkspaceScrollSave?.Start();
    }

    /// <summary>崩溃条目定位（design D6）：全量视图直达，过滤视图经查询解析最近命中行。</summary>
    void OnStatsCrashActivated(long docRow)
    {
        if (_vm.ResolveCrashTarget(docRow) is not { } target)
        {
            _vm.ShowStatsTargetNotInScope();
            return;
        }
        _gesture.Select(target);
        OnScrollRequested(target, 0);
        Scroller.Focus();
    }

    void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.MarkView))
        {
            Canvas.MarkView = _vm.MarkView;
        }
        if (e.PropertyName == nameof(MainViewModel.Provider))
        {
            // 结果集整体替换分流（spec 行选择 / design D4）：先取收敛目标——取到且选择非空则收敛为
            // 单行（过滤生效 / 清除的选中行口径）；取不到或无选择则清空（打开 / 重新装载文件等）
            _gesture.TryConverge(_vm.ConsumeSelectionTarget());
            // 装载完成后焦点交回日志区；套用过滤时焦点留在输入框（design D7/D10）
            if (_vm.Provider is not null && !_vm.IsFilterActive && !IsFilterControlFocused())
            {
                Scroller.Focus();
            }
        }
        if (e.PropertyName is nameof(MainViewModel.FilterErrorField) or nameof(MainViewModel.FilterErrorText))
        {
            UpdateErrorBorders();
        }
        if (e.PropertyName is nameof(MainViewModel.TimeFromText) or nameof(MainViewModel.TimeToText)
            or nameof(MainViewModel.CrashKinds))
        {
            UpdateAdvancedButtonVisual();
        }
        if (e.PropertyName == nameof(MainViewModel.LevelMask))
        {
            SyncLevelChecks();
            UpdateLevelButtonVisual();
        }
        if (e.PropertyName is nameof(MainViewModel.MessageOptions) or nameof(MainViewModel.TagOptions)
            or nameof(MainViewModel.PidExclude) or nameof(MainViewModel.TidExclude))
        {
            UpdateFilterOptionVisuals();
        }
        if (e.PropertyName == nameof(MainViewModel.FilterEnabled) && !_vm.FilterEnabled && _levelOpen)
        {
            _levelSuppress = true;
            _levelFlyout?.Hide();
        }
        if (e.PropertyName == nameof(MainViewModel.CaptureState))
        {
            if (_vm.IsCapturing && !_captureWasActive)
            {
                _follow.Reset();
            }
            _captureWasActive = _vm.IsCapturing;
        }
        if (e.PropertyName == nameof(MainViewModel.FollowEnabled))
        {
            if (_vm.FollowEnabled)
            {
                _follow.Reset();
                Dispatcher.UIThread.Post(ScrollToBottom, DispatcherPriority.Loaded);
            }
            else
            {
                _follow.Pause();
            }
        }
        var rowsChanged = e.PropertyName is nameof(MainViewModel.ViewRowCount) or nameof(MainViewModel.CaptureState);
        Dispatcher.UIThread.Post(() =>
        {
            UpdateViewport();
            // 仅在行数增长（或采集状态切换）且仍跟随时贴底，避免其他属性变化也触发滚动
            if (rowsChanged && _vm.IsCapturing && _follow.ShouldFollowToBottom)
            {
                ScrollToBottom();
            }
        }, DispatcherPriority.Loaded);
    }

    async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // 焦点在任一条件输入或级别面板：日志快捷键一律让位（含 Ctrl+C / Ctrl+A / 方向键 / Ctrl+End），
        // 回车与 Esc 已由隧道处理器接管（design D10）
        if (IsFilterControlFocused())
        {
            return;
        }
        // Esc 不再清除过滤（本 change D8）：日志区按 Esc 不改变条件、视图与计数
        if (e.Key == Key.End && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Scroller.Extent.Height > 0)
        {
            // 跳转文件尾部：滚动到最大偏移，画布按新视口取尾页
            Scroller.Offset = new Vector(Scroller.Offset.X, Scroller.Extent.Height - Scroller.Viewport.Height);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            // 目录内 LRU 快速切换（dir-timeline 4.2）：Ctrl+Tab 向更旧、Ctrl+Shift+Tab 向更新
            CycleDirWorkspace(forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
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
        // F5 手动重新加载（design D6）：门控由 CanReloadFile 承载，禁用态无反应不提示
        if (e.Key == Key.F5 && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
        {
            if (_vm.CanReloadFile)
            {
                await _vm.ReloadCurrentFileAsync();
            }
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
            if (_vm.CaptureActive)
            {
                _vm.ShowMarkDisabledWhileCapturing();
            }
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
        OnScrollRequested(target, 0);
        Scroller.Focus();
    }

    /// <summary>目标视图行：选择锚点 → 选择集首行 → 视口首行（design D4；M 键与键盘唤出菜单共用）。</summary>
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
        return RowMenuTarget.ResolveViewRow(
            anchor,
            anchor is { } value && _selection.Contains(value),
            firstSelected,
            firstVisible,
            total);
    }

    /// <summary>「仅看标记」复选框：点击立即按当前锚点重建；焦点不离开日志区。</summary>
    async void OnMarkedOnlyClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.FilterEnabled)
        {
            return;
        }
        var anchor = CaptureFilterAnchor();
        await _vm.SetMarkedOnlyAsync(MarkedOnlyCheck.IsChecked == true, anchor.DocRow, anchor.RowOffset, anchor.HasSelection);
    }

    /// <summary>Ctrl+C：无选中不消费按键；成功 / 取数失败 / 剪贴板失败各自落状态栏（design D6）。</summary>
    async Task CopySelectionAsync(KeyEventArgs e)
    {
        if (_selection.IsEmpty || _vm.Provider is null)
        {
            return;
        }
        e.Handled = true;
        await CopySelectionCoreAsync();
    }

    /// <summary>
    /// 复制核心（design D14 + copy-source-text D1/D2）：Ctrl+C 与右键「复制」统一入口，
    /// 拼装按源格式分派——Logcat 源输出记录源文本原样，Dlt 源按可见列拼装
    /// （分号分隔、行首 0 基序号）；无选中不执行复制，进行中重入忽略。
    /// </summary>
    async Task CopySelectionCoreAsync()
    {
        if (_selection.IsEmpty || _vm.Provider is not { } provider)
        {
            return;
        }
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
            Func<IReadOnlyList<LogcorePageRow>, string> compose = rows =>
                TableCopyBuilder.Build(
                    rows, CopyDataColumns(), ColumnLayout.IsDltFormat(_vm.SourceFormat), _vm.LineNumbering);
            var result = await ClipboardCopy.CopyAsync(_selection, provider, new ClipboardSink(clipboard), compose);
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

    /// <summary>表格复制的列 id 序列（界面列序，不含行号列；正文列可见时含在末尾）。</summary>
    string[] CopyDataColumns()
    {
        var columns = _layout.ColumnIds.Skip(1).ToList();
        if (_layout.HasMessage)
        {
            columns.Add(ColumnLayout.MessageColumnId);
        }
        return columns.ToArray();
    }

    /// <summary>
    /// 日志区上下文菜单（design D1）：菜单实例只建一次，每次打开时按目标行、门控与选中行数重建全部项，
    /// 语言切换 / 标记变化 / 视图切换都不残留旧内容。留白右键只放两项复制；
    /// 命中行但记录未就绪、或键盘唤出解析不出目标行时不打开菜单（design D2/D3）。
    /// </summary>
    void BuildLogContextMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += OnLogMenuOpening;
        menu.Closed += (_, _) => _rightPressPoint = null;
        _logMenu = menu;
        Scroller.ContextMenu = menu;
    }

    /// <summary>
    /// 表头列选择菜单（本 change D7）：仅 DLT 源提供，按列池顺序列出数据列与勾选态，
    /// 文案取列声明；序号列不在可勾选项中。logcat 源打开右键时不出现菜单。
    /// </summary>
    void BuildHeaderContextMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += OnHeaderMenuOpening;
        _headerMenu = menu;
        HeaderCanvas.ContextMenu = menu;
    }

    void OnHeaderMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_headerMenu is not { } menu)
        {
            return;
        }
        menu.Items.Clear();
        var items = ColumnMenuModel.Build(
            _vm.ColumnVisibilitySupported, _vm.DeclaredColumns, _vm.IsColumnVisible, LabelKeyFor);
        if (items.Count == 0)
        {
            e.Cancel = true;   // logcat 源不提供列选择菜单
            return;
        }
        foreach (var item in items)
        {
            var menuItem = new MenuItem
            {
                Header = LocalizationService.Instance[item.LabelKey],
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = item.Visible,
            };
            var columnId = item.ColumnId;
            menuItem.Click += (_, _) => ToggleColumnVisibility(columnId);
            menu.Items.Add(menuItem);
        }
    }

    /// <summary>切换列显隐：即时重排列集并落盘；隐藏列时其已生效条件随之剔除并重建结果集。</summary>
    void ToggleColumnVisibility(string columnId)
    {
        var wasVisible = _vm.IsColumnVisible(columnId);
        _vm.SetColumnVisible(columnId, !wasVisible);
        if (!wasVisible)
        {
            return;   // 显示隐藏列不剔除维度，结果集不变
        }
        _ = ApplyFilterFromInputAsync(auto: true);
    }

    /// <summary>列显隐 / 消息类型勾选变化后的界面收敛：重排列集与类型勾选态。</summary>
    void OnColumnVisibilityChanged()
    {
        LayoutHeader();
        SyncDltTypeChecks();
    }

    /// <summary>DLT 消息类型四勾选（本 change D9）：打开设置子菜单时按设置刷新勾选态。</summary>
    void OnDltTypesMenuOpened(object? sender, RoutedEventArgs e) => SyncDltTypeChecks();

    void OnDltTypeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string name }
            || !Enum.TryParse<DltMessageType>(name, out var type))
        {
            return;
        }
        _vm.SetDltTypeEnabled(type, !_vm.IsDltTypeEnabled(type));
        SyncDltTypeChecks();
        _ = ApplyFilterFromInputAsync(auto: true);   // 即时重建结果集，不重新装载
    }

    void SyncDltTypeChecks()
    {
        foreach (var item in DltTypeMenuItems())
        {
            if (item.Item.Tag is string name && Enum.TryParse<DltMessageType>(name, out var type))
            {
                item.Item.IsChecked = _vm.IsDltTypeEnabled(type);
            }
        }
    }

    IEnumerable<(MenuItem Item, string Name)> DltTypeMenuItems() =>
        new[]
        {
            (DltTypeLogItem, nameof(DltMessageType.Log)),
            (DltTypeAppTraceItem, nameof(DltMessageType.AppTrace)),
            (DltTypeNwTraceItem, nameof(DltMessageType.NwTrace)),
            (DltTypeControlItem, nameof(DltMessageType.Control)),
        };

    void OnLogMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_logMenu is not { } menu)
        {
            return;
        }
        var pressPoint = _rightPressPoint;
        _rightPressPoint = null;
        long? viewRow;
        if (pressPoint is { } point)
        {
            viewRow = HitTestRow(point);   // null = 命中留白：菜单只保留两项复制
        }
        else
        {
            viewRow = ResolveTargetViewRow();
            if (viewRow is null)
            {
                e.Cancel = true;   // 键盘唤出取不到目标行：不打开菜单
                return;
            }
        }
        RowMenuTarget? target = null;
        LogcorePageRow? record = null;
        if (viewRow is { } row)
        {
            if (_vm.Provider?.TryGetCachedRow(row) is not { } cached)
            {
                e.Cancel = true;   // 记录未就绪：不出现半套菜单
                return;
            }
            record = cached;
            target = new RowMenuTarget(cached.Tag, cached.Pid, cached.Tid);
        }
        var marked = record is { } markedRow && _vm.IsMarked(markedRow.Ord, markedRow.IsMarked);
        menu.Items.Clear();
        foreach (var item in RowMenuLayout.Build(
                     target, _vm.TextFilterEnabled, _vm.MarksEnabled, marked, _selection.Count))
        {
            if (item.IsSeparator)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            var menuItem = new MenuItem
            {
                Header = string.Format(
                    LocalizationService.Instance[item.LabelKey], item.Args.ToArray()),
                IsEnabled = item.Enabled,
            };
            menuItem.Click += async (_, _) => await RunRowMenuAsync(item, target, record);
            menu.Items.Add(menuItem);
        }
    }

    /// <summary>
    /// 菜单项执行（design D5/D7/D8/D10）：过滤动作改写条件后由既有防抖自动生效，
    /// 标记与详情走既有通道，动作结束后焦点留在日志区。
    /// </summary>
    async Task RunRowMenuAsync(RowMenuItem item, RowMenuTarget? target, LogcorePageRow? record)
    {
        if (item.TryFilterDimension(out var dimension) && target is { } row)
        {
            _vm.ApplyRowMenuFilter(dimension, row.ValueOf(dimension));
        }
        else
        {
            switch (item.Kind)
            {
                case RowMenuItemKind.Copy:
                    await CopySelectionCoreAsync();
                    break;
                case RowMenuItemKind.ToggleMark when record is { } markRow:
                    _vm.ToggleMark(markRow.Ord);   // 过滤视图同样按源文件行号切换
                    break;
                case RowMenuItemKind.ViewDetail when record is { } detailRow:
                    await OpenRecordDetailAsync(detailRow);
                    break;
            }
        }
        Scroller.Focus();
    }

    /// <summary>
    /// 完整记录窗口（design D8）：双击非行号列与菜单「查看完整记录」共用同一构造与降级口径，
    /// 只用已渲染记录，不额外发起取数。
    /// </summary>
    async Task OpenRecordDetailAsync(LogcorePageRow record)
    {
        // 标题行号与 `#` 列同口径（对外行号），上下文锚点仍按文档行号取数
        var title = _vm.DetailTitleFor(record);
        var crash = record.CrashKind is { } kind
            ? new CrashDetailInfo(kind, record.ExceptionType, record.Package)
            : null;
        // 上下文读取器（design D3）：装载中 / 采集中 / 能力不支持为 null，窗口内降级说明
        await new RecordDetailWindow(
            title, CopyTextBuilder.RowText(record), crash,
            _vm.CreateRecordContext(), record.Ord).ShowDialog(this);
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
            // 右键位置留给菜单打开时命中目标行（design D2）：右键仍不参与选择，中键不打开菜单
            _rightPressPoint = point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed
                ? point.Position
                : null;
            return;
        }
        _rightPressPoint = null;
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
        await OpenRecordDetailAsync(record);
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

    void OnConditionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed)
        {
            _vm.AutoApplySuspended = true;   // 输入法组合期间：不自动生效，上屏后再计时
            return;   // 输入法组合期间：回车确认候选、Esc 取消候选，不触发过滤
        }
        _vm.AutoApplySuspended = false;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ApplyFilterFromInputAsync();
            return;
        }
        if (e.Key != Key.Escape)
        {
            return;
        }
        e.Handled = true;
        // 只有非空条件框的 Esc 清空该输入并按其余条件重新生效；
        // 空条件框 Esc 不清除过滤、不改变视图与快照（本 change D8）
        if (sender is TextBox box && !string.IsNullOrEmpty(box.Text))
        {
            ClearCondition(box);
            _ = ApplyFilterFromInputAsync();
        }
    }

    /// <summary>Esc 清当前条件框（spec 清除过滤）：只清该框，其余条件重新生效。</summary>
    void ClearCondition(TextBox box)
    {
        if (ReferenceEquals(box, FilterBox))
        {
            _vm.FilterText = "";
        }
        else if (ReferenceEquals(box, MinuteBox))
        {
            _vm.MinuteText = "";
        }
        else if (ReferenceEquals(box, PidBox))
        {
            _vm.PidText = "";
        }
        else if (ReferenceEquals(box, TidBox))
        {
            _vm.TidText = "";
        }
        else if (ReferenceEquals(box, TagBox))
        {
            _vm.TagText = "";
        }
    }

    async Task ApplyFilterFromInputAsync(bool auto = false)
    {
        if (!_vm.TextFilterEnabled)
        {
            return;
        }
        var anchor = CaptureFilterAnchor();
        var action = await _vm.ApplyFilterAsync(anchor.DocRow, anchor.RowOffset, anchor.HasSelection);
        if (!auto && action == FilterAction.Cleared)
        {
            Scroller.Focus();   // 显式提交导致全部条件为空时清除，焦点交回日志区（自动生效不抢焦点）
        }
    }

    void OnAutoApplyDue() => _ = ApplyFilterFromInputAsync(auto: true);

    /// <summary>
    /// 套用 / 清除过滤的锚点（design D5）：有选中行时为选择锚点行（MarkTarget 规则）及其相对视口顶部的行偏移；
    /// 无选中行时维持现状口径——可见首行文档行号（命中视图页未缓存回退上次锚点）。
    /// </summary>
    FilterAnchor CaptureFilterAnchor()
    {
        var provider = _vm.Provider;
        var total = provider is null ? 0 : (long)provider.TotalRows;
        var firstVisible = total > 0
            ? Math.Clamp((long)(Scroller.Offset.Y / RowHeight), 0, total - 1)
            : 0;
        var anchor = _gesture.Anchor;
        var firstSelected = _selection.IsEmpty ? (long?)null : _selection.OrderedRanges[0].Start;
        return FilterAnchorCapture.Capture(
            total,
            _vm.IsFilterActive,
            firstVisible,
            anchor,
            anchor is { } value && _selection.Contains(value),
            firstSelected,
            DocRowOfViewRow,
            _vm.LastAppliedAnchorDocRow);
    }

    /// <summary>视图行号 → 文档行号：全量视图恒等；命中视图取缓存页（未缓存返回 null）。</summary>
    long? DocRowOfViewRow(long viewRow)
    {
        var provider = _vm.Provider;
        if (provider is null)
        {
            return null;
        }
        return !_vm.IsFilterActive ? viewRow : provider.TryGetCachedRow(viewRow)?.Ord;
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

    void OnScrollRequested(long row, long rowOffset)
    {
        void Apply()
        {
            UpdateViewport();
            var max = Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
            // 钉屏偏移（design D2）：目标行相对视口顶部的行偏移换算像素，越界收敛到列表边界
            Scroller.Offset = new Vector(Scroller.Offset.X, Math.Clamp((row - rowOffset) * RowHeight, 0, max));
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

    // ── 设置 → 字号（spec next/desktop-integration / design D5/D6/D7）──

    void OnFontSizeMenuOpened(object? sender, RoutedEventArgs e) => SyncFontSizeChecks();

    void OnFontSizeClick(object? sender, RoutedEventArgs e)
    {
        if ((e.Source as Control)?.Tag is string tag
            && int.TryParse(tag, out var size))
        {
            ApplyLogFontSize(size);
        }
    }

    /// <summary>五档纯数字菜单：仅当前档为选中态。</summary>
    void SyncFontSizeChecks()
    {
        foreach (var item in FontSizeMenuItems())
        {
            item.IsChecked = int.TryParse(item.Tag?.ToString(), out var size) && size == _logFontSize;
        }
    }

    IEnumerable<MenuItem> FontSizeMenuItems() => FontSizeSubmenu.Items.OfType<MenuItem>();

    /// <summary>切字号：更新画布与行高，按视口首行锚定滚动并持久化；不改常规控件与列宽。</summary>
    void ApplyLogFontSize(int size)
    {
        if (!LogFontSizes.IsAllowed(size) || size == _logFontSize)
        {
            return;
        }
        var offset = FontSizeViewportAnchor.ComputeOffset(
            Scroller.Offset.Y, _logFontSize, size,
            _vm.ViewRowCount > long.MaxValue ? long.MaxValue : (long)_vm.ViewRowCount,
            Scroller.Viewport.Height);
        _logFontSize = size;
        Canvas.LogFontSize = size;
        UpdateViewport();
        Scroller.Offset = new Vector(Scroller.Offset.X, offset);
        Canvas.OffsetY = offset;
        Canvas.InvalidateVisual();
        AppStorage.Settings.SetLogFontSize(size);
        SyncFontSizeChecks();
    }

    /// <summary>设置 → 文件代理（design D4/D5）：独立模态对话框，保存走设置服务单一写入口。</summary>
    async void OnFileProxySettingsClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new FileProxySettingsWindow(AppStorage.Settings);
        await dialog.ShowDialog<bool>(this);
    }

    async void OnOpenClick(object? sender, RoutedEventArgs e) => await _vm.OpenFileAsync(this);

    /// <summary>「打开（指定编码）」子菜单（design D2）：Tag 携带线格式值；门控在 VM 内复检。</summary>
    async void OnOpenWithEncodingClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: { } tag }
            && Enum.TryParse(tag.ToString(), ignoreCase: false, out OpenEncoding encoding)
            && encoding != OpenEncoding.Auto)
        {
            await _vm.OpenFileWithEncodingAsync(this, encoding);
        }
        else if (sender is not null)
        {
            // Auto 项等同既有「打开」路径（design D2）：走同一选择与装载流程
            await _vm.OpenFileAsync(this);
        }
    }

    /// <summary>拖入悬停（design D2）：只按「含有文件数据」给 Copy 光标，不预判可否打开；
    /// 采集 / 导出态下光标仍为 Copy，松手由门控拒绝（已定取舍）。</summary>
    void OnFileDragEnterOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
        }
    }

    /// <summary>松手落放（design D3/D4）：取文件条目的本地路径候选交给 FileDropResolver，
    /// 无可用路径静默返回；有路径先按 OpenEnabled 门控，再走与菜单打开相同的 LoadFileAsync。</summary>
    void OnFileDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var items = e.DataTransfer.TryGetFiles();
        if (items is null)
        {
            return;   // 非文件数据：不装载、不提示（spec 拖入内容的接受范围）
        }
        var path = FileDropResolver.Resolve(items.Select(item => item.TryGetLocalPath()));
        if (path is null)
        {
            return;   // 只有目录 / 无本地路径条目：静默忽略
        }
        if (!_vm.OpenEnabled)
        {
            _vm.ShowOpenDisabledWhileCapturing();   // design D4/D5：沿用既有打开不可用提示
            return;
        }
        _ = _vm.LoadFileAsync(path);
    }

    async void OnExportMarkedClick(object? sender, RoutedEventArgs e) => await _vm.ExportMarkedAsync(this);

    /// <summary>
    /// 导出选项对话框（design D4）：模态居中，产出 null 表示用户取消；旧引擎能力由
    /// <see cref="MainViewModel.SupportsExportFormats"/> 判定后随请求传入。
    /// </summary>
    async Task<ExportOptionsResult?> OpenExportOptionsDialogAsync(ExportOptionsRequest request)
    {
        var dialog = new ExportOptionsWindow(request);
        return await dialog.ShowDialog<ExportOptionsResult?>(this);
    }

    async void OnExportResultSetClick(object? sender, RoutedEventArgs e) =>
        await _vm.ExportResultSetAsync(this, OpenExportOptionsDialogAsync);

    async void OnExportSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (_selection.IsEmpty || _vm.Provider is not { } provider)
        {
            return;
        }
        // 触发时刻的区间快照（design D3，与 Ctrl+C 同源）：闭区间 [Start, End] 转 [Start, Count)
        var ranges = _selection.OrderedRanges
            .Select(range => new ExportRowRange(range.Start, range.Length))
            .ToList();
        await _vm.ExportSelectionAsync(this, ranges, provider);
    }

    void OnExportCancelClick(object? sender, RoutedEventArgs e) => _vm.CancelExport();

    async void OnRefreshDevicesClick(object? sender, RoutedEventArgs e) =>
        await _vm.RefreshDevicesAsync();

    async void OnStartCaptureClick(object? sender, RoutedEventArgs e)
    {
        _follow.Reset();
        await _vm.StartCaptureAsync();
    }

    async void OnStopCaptureClick(object? sender, RoutedEventArgs e) =>
        await _vm.StopCaptureAsync();

    async void OnClearLogClick(object? sender, RoutedEventArgs e) =>
        await _vm.ClearLogAsync();

    /// <summary>采集态清空确认：确认文案与按钮随运行时语言切换即时刷新。</summary>
    async Task<bool> ConfirmClearCaptureLogAsync()
    {
        var ok = new Button { Content = _vm.ClearConfirmOk, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = _vm.ClearConfirmCancel, IsCancel = true };
        var dialog = new Window
        {
            Title = _vm.ClearConfirmTitle,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = _vm.ClearConfirmText, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { ok, cancel },
                    },
                },
            },
        };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    async void OnClearMarksClick(object? sender, RoutedEventArgs e) =>
        await _vm.ClearAllMarksAsync();

    /// <summary>清空全部标记确认：文案与按钮随运行时语言切换即时刷新（design D13）。</summary>
    async Task<bool> ConfirmClearMarksAsync()
    {
        var ok = new Button { Content = _vm.MarkClearConfirmOk, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = _vm.MarkClearConfirmCancel, IsCancel = true };
        var dialog = new Window
        {
            Title = _vm.MarkClearConfirmTitle,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = _vm.MarkClearConfirmText, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { ok, cancel },
                    },
                },
            },
        };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    async void OnSaveAsClick(object? sender, RoutedEventArgs e) =>
        await _vm.SaveAsAsync(this);

    async void OnReloadFileClick(object? sender, RoutedEventArgs e) =>
        await _vm.ReloadCurrentFileAsync();

    /// <summary>
    /// 外部变更确认对话框（design D3）：沿采集清空确认的内联构造模式；文件缺失时换用
    /// 「已不存在」文案。文案与按钮随运行时语言切换即时刷新。
    /// </summary>
    /// <summary>
    /// 容器 entry 选择对话框（压缩 change D3）：模态呈现，确认返回 entry 名、取消返回 null；
    /// 句柄生命周期由装载流程续管（取消 / 确认都交回 LoadFileAsync 决定）。
    /// </summary>
    async Task<string?> ShowEntrySelectAsync(
        LogcoreSource source, LogcoreCompressedPlan compressed, CancellationToken token)
    {
        var vm = new EntrySelectViewModel(LocalizationService.Instance, source, compressed, token);
        var dialog = new EntrySelectWindow(LocalizationService.Instance, vm);
        try
        {
            return await dialog.ShowDialog<string?>(this);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                // 语言切换订阅随 Closed 解绑；无收尾动作
            }
        }
    }

    async Task<bool> ConfirmFileChangedAsync(string path, bool missing)
    {
        var ok = new Button { Content = _vm.FileChangeConfirmOk, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = _vm.FileChangeConfirmCancel, IsCancel = true };
        var dialog = new Window
        {
            Title = _vm.FileChangeConfirmTitle,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = string.Format(missing ? _vm.FileChangeMissingText : _vm.FileChangeConfirmText, path),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { ok, cancel },
                    },
                },
            },
        };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    /// <summary>超大文件确认（design D7）：文案本地化，取消即不受理装载。</summary>
    async Task<bool> ConfirmHugeFileAsync(long estimatedSize)
    {
        var ok = new Button
        {
            Content = _vm.HugeFileConfirmOk,
            IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var cancel = new Button { Content = _vm.HugeFileConfirmCancel, IsCancel = true };
        var dialog = new Window
        {
            Title = _vm.HugeFileConfirmTitle,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = _vm.HugeFileConfirmText(estimatedSize),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { ok, cancel },
                    },
                },
            },
        };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    async void OnRetryCaptureClick(object? sender, RoutedEventArgs e) =>
        await _vm.RetryCaptureRecoveryAsync();

    /// <summary>
    /// 重建「最近打开」子菜单（design D5/D10，next-recent-menu-fit D4）：
    /// 按当前窗口与屏幕可用宽度同源推导菜单限宽与省略预算；可见性、省略与禁用都由无 UI
    /// 依赖的构建函数决定；本地缺失条目上报后从记录中移除，网络路径不探测存在性。
    /// </summary>
    void RebuildRecentMenu()
    {
        var scale = Math.Max(1.0, RenderScaling);
        var screen = Screens.ScreenFromVisual(this);
        var screenLogicalWidth = screen is not null ? screen.WorkingArea.Width / scale : 1280.0;
        var leftLogical = Math.Max(0.0, Position.X / scale);
        var maxAllowedWidth = Math.Max(RecentFilesMenu.MinMenuWidth, screenLogicalWidth - leftLogical - 24.0);
        var availableWidth = Math.Max(RecentFilesMenu.MinMenuWidth, Bounds.Width - 48.0);
        var layout = RecentFilesMenu.DeriveLayout(availableWidth, maxAllowedWidth);
        RecentFilesSubmenu.MaxWidth = layout.MenuMaxWidth;

        var model = RecentFilesMenu.Build(AppStorage.Settings.RecentFiles, File.Exists, layout.DisplayWidthBudget);
        if (model.MissingLocalPaths.Count > 0)
        {
            AppStorage.Settings.RemoveRecentFiles(model.MissingLocalPaths);   // 事件会触发下一次重建
        }
        RecentFilesSubmenu.Items.Clear();
        RecentFilesSubmenu.IsEnabled = model.IsEnabled;
        foreach (var entry in model.Entries)
        {
            var header = new TextBlock
            {
                Text = entry.DisplayText,
                MaxWidth = layout.HeaderMaxWidth,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var item = new MenuItem { Header = header, Tag = entry.FullPath };
            ToolTip.SetTip(item, entry.FullPath);
            item.Click += OnRecentFileClick;
            RecentFilesSubmenu.Items.Add(item);
        }
    }

    void OnRecentFilesSubmenuOpened(object? sender, RoutedEventArgs e) => RebuildRecentMenu();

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
        // 菜单项在每次打开时按当前语言重建，此处无需重建菜单实例
        // 索引器通知（"Item"）触发文案刷新；状态栏非绑定路径由 VM 自刷
        if (e.PropertyName == "Item")
        {
            Dispatcher.UIThread.Post(() =>
            {
                _vm.RefreshStatusOnLanguageChanged();
                RefreshHeaderTexts();
                RefreshLevelTexts();
                RefreshAdvancedTexts();
                // 收藏区文案随语言切换即时刷新（浮层内容由代码构造，不走 XAML 绑定）
                _tagFavorites?.Refresh();
                _messageFavorites?.Refresh();
                _apidFavorites?.Refresh();
                _ctidFavorites?.Refresh();
            });
        }
    }

    void RefreshLevelTexts()
    {
        if (_levelTitle is not null)
        {
            _levelTitle.Text = LocalizationService.Instance["Filter.Level.Title"];
        }
        UpdateLevelButtonVisual();
    }
}
