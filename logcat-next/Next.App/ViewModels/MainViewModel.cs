using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.App.ViewModels;

/// <summary>
/// 主窗状态：打开文件 → plan/commit → 轮询事件至装载完成 → 行数与页供给就绪；
/// 过滤输入 → 后台查询 → 命中视图替换（过滤状态由 <see cref="FilterController"/> 承载）。
/// 文案经 LocalizationService 取（Error.&lt;CODE&gt; 映射，design D4），语言切换时重建。
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    LogcoreSource? _source;
    MarkController? _marks;
    /// <summary>采集期「仅看标记」叠加视图（本 change D5）：非空时取代命中视图作为呈现供给。</summary>
    MarkedIntersectionView? _markedOverlay;
    /// <summary>最近一次装载 / 采集就绪后启动的过滤恢复任务（测试 seam 用于等待收口）。</summary>
    Task? _filterRestore;
    IViewRowSource? _fullView;
    IViewRowSource? _provider;
    ulong _totalRows;
    ulong _viewRowCount;
    string? _statusKey = "Status.Ready";
    object?[] _statusArgs = [];
    CancellationTokenSource? _loadCts;
    readonly LocalizationService _loc;
    readonly FilterController _filter;
    long _generation;
    LoadProgressView? _progress;
    string? _progressPath;

    readonly IAdbService _adb;
    readonly Func<string, ICaptureSession>? _openCaptureSession;
    readonly Func<EngineCapabilities> _capabilitiesProvider;
    EngineCapabilities? _capabilities;
    string? _descriptorEncoding;
    string? _descriptorChannel;
    /// <summary>当前文档的对外行号口径（# 列、详情标题与上下文行号按它换算）。</summary>
    LogcoreLineNumbering _lineNumbering = LogcoreLineNumbering.Document;
    bool _proxyLoad;
    CaptureController? _capture;
    LivePageProvider? _liveProvider;
    CaptureState _captureState = CaptureState.Idle;
    AdbDevice? _selectedDevice;
    string? _captureFilePath;
    string? _openedFilePath;
    /// <summary>当前文档来自容器 entry 时的选择（压缩 change D3）：F5 重载保留。</summary>
    string? _openedEntry;
    string? _fallbackCopyPath;
    bool _captureDeviceLost;
    bool _followEnabled = true;

    readonly Func<TimeSpan, Action, IDisposable>? _scheduleAutoApply;
    IDisposable? _pendingAutoApply;
    bool _autoApplyDirty;
    bool _autoApplySuspended;
    bool _autoApplyWhileSuspended;

    readonly Func<Task> _waitForMaintenance;
    bool _statsLastFilterActive;

    readonly Func<string, IQueryPageSource> _openQueryForExport;
    readonly Func<string, IQueryPageSource>? _openQueryForStats;
    bool _exportActive;
    (long Written, long Total)? _exportProgress;
    CancellationTokenSource? _exportCts;
    bool _hasSelection;

    readonly Func<string, FileChangeMonitor>? _createFileMonitor;
    FileChangeMonitor? _fileMonitor;
    string? _monitoredPath;

    /// <summary>当前文档源格式（描述符格式轴取值；未打开 / 采集 / 描述符缺省为 logcat）。</summary>
    string _sourceFormat = NextSettingsService.LogcatFormat;

    /// <summary>当前文档源格式（描述符格式轴取值；未打开 / 采集 / 描述符缺省为 logcat）。</summary>
    public string SourceFormat => _sourceFormat;

    /// <summary>当前源格式数据列 id 序列（可见数据列，正文列除外；描述符缺列集回退 logcat）。</summary>
    IReadOnlyList<string> _dataColumnIds = ColumnLayout.LogcatDataColumns;

    /// <summary>当前描述符声明的列（含文案键与缺省可见标记；列选择菜单与文案取用）。</summary>
    IReadOnlyList<LogcoreColumnDef> _columnDefs = [];

    /// <summary>当前被列显隐设置隐藏的数据列 id（含正文列；按源格式记录）。</summary>
    IReadOnlyList<string> _hiddenColumnIds = [];

    /// <summary>解码警告快照（装载收敛时从描述符带出；非空才提示）。</summary>
    IReadOnlyList<LogcoreWarning> _decodeWarnings = [];

    /// <summary>最近一次装载完成文案的行数（警告提示段与装载行数同源重建）。</summary>
    ulong _loadedStatusRows;

    /// <summary>
    /// 源格式列集落定（装载收敛或回到采集视图）：参数为格式轴取值与数据列 id 序列
    /// （正文列除外）。窗口据此换列布局、重建表头与过滤行。
    /// </summary>
    public event Action<string, IReadOnlyList<string>>? ColumnSetApplied;

    /// <summary>列显隐或消息类型勾选变化（窗口据此刷新菜单勾选态并重建过滤输入）。</summary>
    public event Action? ColumnVisibilityChanged;

    /// <summary>
    /// 本地化服务可注入（design D10）；过滤查询开启可注入假实现（测试 seam），
    /// 缺省在已装载源上开启真实查询。防抖调度器同样可注入，缺省不排程（无窗口环境）。
    /// 生命周期服务可注入（测试用独立实例控制维护完成时点），缺省接生产单例。
    /// </summary>
    public MainViewModel(
        LocalizationService? localization = null,
        Func<string, IQueryPageSource>? openQuery = null,
        Func<TimeSpan, Action, IDisposable>? scheduleAutoApply = null,
        AppLifecycle? lifecycle = null,
        IAdbService? adb = null,
        Func<string, ICaptureSession>? openCaptureSession = null,
        Func<string, FileChangeMonitor>? createFileMonitor = null,
        Func<EngineCapabilities>? capabilitiesProvider = null)
    {
        _loc = localization ?? LocalizationService.Instance;
        _capabilitiesProvider = capabilitiesProvider ?? ProbeEngineCapabilities;
        _filter = new FilterController(_loc, openQuery ?? OpenQueryFromSource);
        _filter.Changed += OnFilterChanged;
        _scheduleAutoApply = scheduleAutoApply;
        var service = lifecycle ?? AppLifecycle.Current;
        _waitForMaintenance = service is null
            ? static () => Task.CompletedTask
            : service.WaitForMaintenanceAsync;
        _adb = adb ?? new AdbService(new AdvancedAdbGateway());
        _openCaptureSession = openCaptureSession;
        _openQueryForExport = openQuery ?? OpenQueryFromSource;
        _openQueryForStats = openQuery;
        _createFileMonitor = createFileMonitor;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>自动生效时点到达（窗口据此用当前过滤锚点执行生效，design D5）。</summary>
    public event Action? AutoApplyDue;

    /// <summary>当前视图供给（全量视图或命中视图）。</summary>
    public IViewRowSource? Provider
    {
        get => _provider;
        private set { _provider = value; Raise(); }
    }

    /// <summary>
    /// 当前文档的对外行号口径（descriptor.lineNumbering）：文本源为 0 基物理行号，
    /// 无物理行源与未打开文档为 0 基文档行号（换算恒等）。
    /// </summary>
    public LogcoreLineNumbering LineNumbering
    {
        get => _lineNumbering;
        private set { _lineNumbering = value; Raise(); }
    }

    /// <summary>文档记录行数（状态栏「共 N 行」；装载完成文案同源）。</summary>
    public ulong TotalRows
    {
        get => _totalRows;
        private set { _totalRows = value; Raise(); Raise(nameof(HasRows)); Raise(nameof(FilterEnabled)); Raise(nameof(TextFilterEnabled)); Raise(nameof(MarksEnabled)); Raise(nameof(MarkedOnlyEnabled)); Raise(nameof(CanSaveAs)); Raise(nameof(StatsEnabled)); }
    }

    /// <summary>当前视图总行数（滚动范围与命中测试依据）。</summary>
    public ulong ViewRowCount
    {
        get => _viewRowCount;
        private set { _viewRowCount = value; Raise(); }
    }

    /// <summary>状态栏文案：键经本地化 + 参数格式化；语言切换时自动重建。</summary>
    public string StatusText
    {
        get
        {
            // 装载中优先呈现进度（design D5）：阶段存键不存译文，语言切换时随本属性重建
            if (_progress is { } progress && _progressPath is { } path)
            {
                // 追逐态（实收超过预计大小）：百分比分母失效，驻留拉取上界并改显已接收字节数。
                if (progress.ReceivedBytes is { } received)
                {
                    var chase = _loc["Status.LoadingProxyGrowing"];
                    try
                    {
                        return string.Format(chase, path, FormatBytes(received));
                    }
                    catch (FormatException)
                    {
                        return chase;
                    }
                }
                var stage = _loc[progress.StageKey];
                var template = _loc[progress.Percent is null ? "Status.LoadingStage" : "Status.LoadingProgress"];
                try
                {
                    return progress.Percent is { } percent
                        ? string.Format(template, path, stage, percent)
                        : string.Format(template, path, stage);
                }
                catch (FormatException)
                {
                    return template;
                }
            }
            if (_exportProgress is { } exportProgress)
            {
                return string.Format(_loc["Export.Progress"], exportProgress.Written, exportProgress.Total);
            }
            if (_filter.HasError && FilterErrorText is { } error)
            {
                return error;
            }
            if (_filter.IsFiltering)
            {
                return _loc[_captureState == CaptureState.Capturing
                    ? "Status.CaptureFilterSwitching"
                    : "Status.Filtering"];
            }
            // 无命中 / 无标记提示（本 change D6/D8）：优先于采集状态与装载完成，
            // 复制反馈、保存结果、错误等临时信息仍优先于提示
            if (FilterStatusHint() is { } hint)
            {
                return _loc[hint];
            }
            var text = _statusKey is null ? "" : _loc[_statusKey];
            try
            {
                text = _statusArgs.Length == 0 ? text : string.Format(text, _statusArgs);
            }
            catch (FormatException)
            {
                // 保留模板原文
            }
            // 装载完成且携带编码回执：追加当前文档编码段（design D7）；未知值不显示。
            // 存线格式值不存译文，语言切换时随本属性重建。
            if (_statusKey is "Status.Loaded" or "Status.Empty")
            {
                var encoding = EncodingLabels.StatusSuffix(_descriptorEncoding, _loc);
                if (encoding is not null)
                {
                    text = string.Concat(text, encoding);
                }
            }
            // 装载完成且携带解码警告：按当前语言在装载文案后追加各已知码的计数提示；
            // 存快照不存译文，语言切换时随本属性重建。未知码在装载收敛处记诊断日志并忽略。
            if (_statusKey is "Status.Loaded" or "Status.Empty" && _decodeWarnings.Count > 0)
            {
                var warnings = DecodeWarningText();
                if (warnings.Length > 0)
                {
                    text = string.Concat(text, " ", warnings);
                }
            }
            return text;
        }
    }

    /// <summary>
    /// 无命中 / 无标记提示的文案键（本 change D6）：过滤生效且没有可呈现行时给出；
    /// 「仅看标记」叠加为空时区分「源无标记」与「过滤无命中」。临时信息（复制、保存、错误）
    /// 优先于提示——仅在静息状态文案上叠加。
    /// </summary>
    string? FilterStatusHint()
    {
        if (!_filter.IsActive)
        {
            return null;
        }
        if (_statusKey is not (null or ""
            or "Status.Loaded" or "Status.Empty"
            or "Status.CaptureRunning" or "Status.CaptureEmpty" or "Status.CapturePromoted"
            or "Status.CaptureDeviceLostPromoted" or "Status.CaptureRecovered"
            or "Status.ClearLogCaptureRestarted" or "Status.ClearLogPartial"))
        {
            return null;
        }
        if (_markedOverlay is { } overlay)
        {
            if (overlay.TotalRows > 0)
            {
                return null;
            }
            return overlay.SourceHasNoMarks ? "Status.MarkedOnlyNoMarks" : "Status.FilterNoHits";
        }
        return _filter.HitCount == 0 ? "Status.FilterNoHits" : null;
    }

    /// <summary>
    /// 渠道状态区文案（spec next/file-proxy 渠道状态区）：直接读 / 文件代理读 / 设备采集三态互斥；
    /// 无文档或拉取失败复位为空文本占位（区域不隐藏）。存线值不存译文，随语言切换重建。
    /// </summary>
    public string ChannelText => _descriptorChannel switch
    {
        "Local" => _loc["Channel.Local"],
        "FileProxy" => _loc["Channel.FileProxy"],
        "AdbCapture" => _loc["Channel.Capture"],
        _ => "",
    };

    /// <summary>
    /// 存储降级明示（spec next/app-storage 根路径与降级的明示）：应用所在目录不可写进入仅会话内时
    /// 非空，含本地化类别文案与探测失败的消息摘要；正常持久化时为 null（状态栏槽位隐藏）。
    /// 存探测结果不存译文，语言切换时随本属性重建。仅会话内诊断日志不落盘，明示只走本通道。
    /// </summary>
    public string? StorageNoticeText
    {
        get
        {
            if (AppStorage.StorageFallback is not { } fallback)
            {
                return null;
            }
            var category = fallback.Failure switch
            {
                DirectoryProbeFailure.Unauthorized => _loc["Storage.FallbackReason.Unauthorized"],
                DirectoryProbeFailure.IoError => _loc["Storage.FallbackReason.IoError"],
                _ => _loc["Storage.FallbackReason.Other"],
            };
            var detail = string.IsNullOrWhiteSpace(fallback.Detail) ? "" : $"（{fallback.Detail}）";
            var template = _loc["Storage.SessionOnlyNotice"];
            try
            {
                return string.Format(template, category + detail);
            }
            catch (FormatException)
            {
                return template;
            }
        }
    }

    /// <summary>状态栏降级槽位可见性（与 StorageNoticeText 同源；null 隐藏、不占位）。</summary>
    public bool HasStorageNotice => AppStorage.StorageFallback is not null;

    void SetChannel(string? channel)
    {
        if (_descriptorChannel == channel)
        {
            return;
        }
        _descriptorChannel = channel;
        Raise(nameof(ChannelText));
    }

    /// <summary>解码警告段：已知码逐个本地化计数（spec 解码警告呈现）。
    /// DLT_SKIP_* 细分码族（dlt-decode-diagnostics 只追加）有意走未知码回退：
    /// 用户可见计数由聚合码承载，细分码不重复展示，出现时记 StartupLog 便于发现。</summary>
    string DecodeWarningText()
    {
        var parts = new List<string>();
        foreach (var warning in _decodeWarnings)
        {
            var key = warning.Code switch
            {
                "DLT_RECORD_SKIPPED" => "Warn.DltRecordSkipped",
                "DLT_TRUNCATED" => "Warn.DltTruncated",
                _ => null,
            };
            if (key is null)
            {
                StartupLog.Write("WARN", $"忽略未知解码警告码：{warning.Code}（{warning.Count}）");
                continue;
            }
            try
            {
                parts.Add(string.Format(_loc[key], warning.Count));
            }
            catch (FormatException)
            {
                // 缺占位符的文案按原文呈现，不中断
                parts.Add(_loc[key]);
            }
        }
        return string.Join(" ", parts);
    }

    /// <summary>计数区（右端固定）：命中数 / 文档行数 / 本次耗时；未过滤时为空。</summary>
    public string CounterText
    {
        get
        {
            if (!_filter.IsActive || _filter.Elapsed is not { } elapsed)
            {
                return "";
            }
            var duration = FilterDuration.Format(elapsed, key => _loc[key]);
            try
            {
                // 采集期「仅看标记」叠加时命中数取交集大小（本 change D5）
                var hits = _markedOverlay?.TotalRows ?? _filter.HitCount;
                return string.Format(_loc["Filter.Counter"], hits, TotalRows, duration);
            }
            catch (FormatException)
            {
                return "";
            }
        }
    }

    /// <summary>过滤失败文案：已识别原因给具体说明，未识别错误码回退通用文案（design D8）。采集态无原因错误静默，不经过此文案。</summary>
    public string? FilterErrorText =>
        !_filter.HasError
            ? null
            : _filter.ErrorReasonKey is { } reason
                ? string.Format(_loc["Error.FilterFailedReason"], _loc[reason])
                : _loc["Error.FilterFailed"];

    public bool HasRows => TotalRows > 0;

    /// <summary>画布读取标记状态的读面；无文档 / 装载中 / 标记能力不可用为 null。</summary>
    public IMarkView? MarkView => _marks;

    /// <summary>
    /// 目标行标记状态的只读查询（design D7）：与画布同口径（存储优先、页标记兜底），
    /// 无标记能力时按页快照回答。菜单据此决定文案是「标记」还是「取消标记」。
    /// </summary>
    public bool IsMarked(long docRow, bool pageFlag) => _marks?.IsMarked(docRow, pageFlag) ?? pageFlag;

    /// <summary>当前源标记总数（「仅看标记」文案与标记计数）。</summary>
    public ulong MarkCount => _marks?.Count ?? 0;

    /// <summary>标记入口与导航的可用性（采集期间同样可用）。</summary>
    public bool MarksEnabled => HasRows && _marks is not null;

    /// <summary>「仅看标记」复选框可用性：采集期可用（由宿主叠加求交，本 change D5）；导出中禁用。</summary>
    public bool MarkedOnlyEnabled => MarksEnabled && !ExportActive;

    /// <summary>装载渐进进行中（导出门控；与状态栏装载进度同源）。</summary>
    public bool IsLoading => _progress is not null;

    /// <summary>导出进行中（发起 → 终态复位，design D6）。</summary>
    public bool ExportActive => _exportActive;

    /// <summary>画布是否存在选中行（窗口在选择变化时回填，导出门控用）。</summary>
    public bool HasSelection
    {
        get => _hasSelection;
        private set
        {
            if (_hasSelection == value)
            {
                return;
            }
            _hasSelection = value;
            Raise();
            Raise(nameof(CanExportSelection));
        }
    }

    /// <summary>窗口在选择变化时回填选中状态。</summary>
    internal void SetSelectionState(bool hasSelection) => HasSelection = hasSelection;

    /// <summary>
    /// 选择集合变为非空（窗口在选择变化后调用）：采集启动中与运行中暂停跟随，
    /// 新行到达不再贴底，选中记录得以停留查看（spec 选中记录暂停跟随）。
    /// 停止收尾与非采集态不动作；选择清空不触发本入口，也不自动恢复跟随。
    /// </summary>
    internal void NotifySelectionNonEmpty()
    {
        if (_captureState is CaptureState.Starting or CaptureState.Capturing)
        {
            FollowEnabled = false;
        }
    }

    /// <summary>导出进度快照（状态栏文案用；null = 非导出中）。</summary>
    internal (long Written, long Total)? ExportProgressSnapshot => _exportProgress;

    /// <summary>「导出标记行」可用性（spec 导出入口与门控：采集 / 装载 / 导出中均置灰）。</summary>
    public bool CanExportMarked => MarkCount > 0 && !CaptureActive && !IsLoading && !ExportActive;

    /// <summary>「导出选择行」可用性（spec 导出入口与门控：采集 / 装载 / 导出中均置灰）。</summary>
    public bool CanExportSelection => HasSelection && !CaptureActive && !IsLoading && !ExportActive;

    /// <summary>设备下拉（只含在线设备）。</summary>
    public ObservableCollection<AdbDevice> Devices { get; } = [];

    /// <summary>当前选中设备；采集期间不可更改。</summary>
    public AdbDevice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (ReferenceEquals(_selectedDevice, value))
            {
                return;
            }
            _selectedDevice = value;
            Raise();
            Raise(nameof(CanStartCapture));
            Raise(nameof(CanClearLog));
        }
    }

    /// <summary>采集状态机状态（design D9）。</summary>
    public CaptureState CaptureState => _captureState;

    /// <summary>启动中 / 采集中 / 停止中。</summary>
    public bool CaptureActive =>
        _captureState is CaptureState.Starting or CaptureState.Capturing or CaptureState.Stopping;

    /// <summary>启动中或采集中（可停止）。</summary>
    public bool IsCapturing => _captureState is CaptureState.Starting or CaptureState.Capturing;

    public bool DeviceSelectionEnabled => !CaptureActive;

    public bool CanStartCapture => SelectedDevice is not null && !CaptureActive;

    public bool CanStopCapture => IsCapturing;

    public bool CanClearLog => SelectedDevice is not null && !ExportActive
        && _captureState is not (CaptureState.Starting or CaptureState.Stopping);

    /// <summary>另存为：有内容且未在采集 / 收尾中。</summary>
    public bool CanSaveAs => HasRows && !CaptureActive && (_captureFilePath is not null || _openedFilePath is not null);

    /// <summary>「打开文件」入口可用性：采集与导出期间禁用（spec 采集会话与文件视图互斥、导出入口与门控）。</summary>
    public bool OpenEnabled => !CaptureActive && !ExportActive;

    /// <summary>引擎能力快照（design D5）：菜单与详情窗口共用同一份结果；探测失败按未知降级。</summary>
    public EngineCapabilities Capabilities => _capabilities ??= _capabilitiesProvider();

    /// <summary>
    /// 「打开（指定编码）」入口可用性（spec encoding-override）：既有打开门控之上，
    /// 还要求引擎明确支持编码覆盖；不支持或未知时不可用，Auto 打开不受影响。
    /// </summary>
    public bool OpenWithEncodingEnabled => OpenEnabled && Capabilities.EncodingOverride == CapabilitySupport.Supported;

    /// <summary>
    /// 「完整记录」窗口标题（spec 查看完整记录）：行号与 `#` 列同口径（文本源为 0 基物理行号）。
    /// </summary>
    public string DetailTitleFor(LogcorePageRow record) =>
        string.Format(_loc["Detail.Title"], LineNumbering.ToDisplay(record.Ord));

    /// <summary>
    /// 详情窗口上下文读取器（spec 记录上下文窗口）：仅文档已装载且不在采集 / 装载中、
    /// 引擎明确支持上下文窗口时可用；否则返回 null，窗口显示本地化不可用说明。
    /// </summary>
    public RecordContextReader? CreateRecordContext()
    {
        if (IsLoading || CaptureActive || Capabilities.ContextWindow != CapabilitySupport.Supported)
        {
            return null;
        }
        var source = _source;
        return source is null ? null : new RecordContextReader(source, LineNumbering);
    }

    /// <summary>进程级能力探测：dll 缺失或探测异常按未知降级，不阻断（design D1）。</summary>
    static EngineCapabilities ProbeEngineCapabilities()
    {
        try
        {
            return EngineCapabilities.Probe(LogcoreLibrary.Load());
        }
        catch (Exception)
        {
            return EngineCapabilities.Unknown;
        }
    }

    /// <summary>采集跟随开关：上滚自动关闭，勾选后立即回到最新行并恢复跟随。</summary>
    public bool FollowEnabled
    {
        get => _followEnabled;
        set
        {
            if (_followEnabled == value)
            {
                return;
            }
            _followEnabled = value;
            if (value && _captureState == CaptureState.Capturing)
            {
                // 跟随与选择互斥（spec 选中记录暂停跟随）：恢复跟随（重新勾选或回底自动恢复）
                // 清空选择集合；窗口订阅后清空选择手势
                FollowResumedWhileCapturing?.Invoke();
            }
            Raise();
        }
    }

    /// <summary>采集运行中恢复跟随（跟随与选择互斥）：窗口据此清空选择集合与锚点。</summary>
    public event Action? FollowResumedWhileCapturing;

    /// <summary>失败兜底复制失败时允许重试。</summary>
    public bool CaptureCanRetry =>
        _captureState == CaptureState.Failed && !string.IsNullOrWhiteSpace(_captureFilePath);

    /// <summary>「仅看标记」开关状态（双向绑定）；查询由窗口点击后触发。</summary>
    public bool MarkedOnly
    {
        get => _filter.MarkedOnly;
        set
        {
            if (_filter.MarkedOnly == value)
            {
                return;
            }
            _filter.MarkedOnly = value;
            Raise();
        }
    }

    /// <summary>开关文案：本地化格式 + 当前源标记总数。</summary>
    public string MarkedOnlyText => string.Format(_loc["Filter.MarkedOnly"], MarkCount);

    /// <summary>复选框说明文字：方括号包裹当前源标记总数（如 `[3]`）。</summary>
    public string MarkedOnlyCheckText => string.Format(_loc["Filter.MarkedOnlyShort"], MarkCount);

    /// <summary>级别入口与「仅看标记」的可用性：采集期两者均可用；导出中整体禁用。</summary>
    public bool FilterEnabled => HasRows && !_filter.IsFiltering && !(_captureState is CaptureState.Starting or CaptureState.Stopping) && !ExportActive;

    /// <summary>五个文本条件的可用性：采集运行中可用；启动 / 停止收尾与查询进行中保持可编辑。</summary>
    public bool TextFilterEnabled => HasRows && !(_captureState is CaptureState.Starting or CaptureState.Stopping) && !ExportActive;

    /// <summary>采集期自动生效防抖（design D3）：约 1 秒；文件视图维持 300 ms。</summary>
    internal int AutoApplyDelayMilliseconds => IsCapturing ? 1000 : 300;

    public bool IsFiltering => _filter.IsFiltering;

    public bool IsFilterActive => _filter.IsActive;

    /// <summary>统计与崩溃入口可用性（spec statistics-panel 入口）：仅文件视图可用——
    /// 已装载内容、非采集三态、装载收敛；导出中只读不阻断，保持可用。</summary>
    public bool StatsEnabled => HasRows && !CaptureActive && !IsLoading;

    /// <summary>统计口径版本：口径可能变化（过滤生效 / 清除、装载完成）时递增，弹窗据此刷新。</summary>
    public long StatsScopeVersion { get; private set; }

    /// <summary>当前统计口径载荷：过滤生效为已生效条件载荷，未过滤为 null（全量文档）。</summary>
    public string? StatsScopePayload => _filter.ScopePayload;

    /// <summary>过滤输入原文（生效后不回写；清除时清空）。</summary>
    public string FilterText
    {
        get => _filter.Input;
        set
        {
            if (_filter.Input == value)
            {
                return;
            }
            _filter.Input = value;
            _filter.ClearErrorOnInputChange();
            Raise();
            ScheduleAutoApply();
        }
    }

    /// <summary>PID 条件原文（design D2）。</summary>
    public string PidText
    {
        get => _filter.PidInput;
        set
        {
            if (_filter.PidInput == value)
            {
                return;
            }
            _filter.PidInput = value;
            _filter.ClearErrorOnInputChange();
            Raise();
            ScheduleAutoApply();
        }
    }

    /// <summary>正文语义选项（design D12）：变化即条件变化，走既有防抖与等价判定链路。</summary>
    public FilterTextOptions MessageOptions
    {
        get => _filter.MessageOptions;
        set
        {
            if (_filter.MessageOptions == value)
            {
                return;
            }
            _filter.MessageOptions = value;
            _filter.ClearErrorOnInputChange();
            Raise(nameof(MessageOptions));
            ScheduleAutoApply();
        }
    }

    /// <summary>Tag 语义选项（design D12）。</summary>
    public FilterTextOptions TagOptions
    {
        get => _filter.TagOptions;
        set
        {
            if (_filter.TagOptions == value)
            {
                return;
            }
            _filter.TagOptions = value;
            _filter.ClearErrorOnInputChange();
            Raise(nameof(TagOptions));
            ScheduleAutoApply();
        }
    }

    /// <summary>PID 排除开关（design D12）。</summary>
    public bool PidExclude
    {
        get => _filter.PidExclude;
        set
        {
            if (_filter.PidExclude == value)
            {
                return;
            }
            _filter.PidExclude = value;
            _filter.ClearErrorOnInputChange();
            Raise(nameof(PidExclude));
            ScheduleAutoApply();
        }
    }

    /// <summary>TID 排除开关（design D12）。</summary>
    public bool TidExclude
    {
        get => _filter.TidExclude;
        set
        {
            if (_filter.TidExclude == value)
            {
                return;
            }
            _filter.TidExclude = value;
            _filter.ClearErrorOnInputChange();
            Raise(nameof(TidExclude));
            ScheduleAutoApply();
        }
    }

    /// <summary>TID 条件原文。</summary>
    public string TidText
    {
        get => _filter.TidInput;
        set
        {
            if (_filter.TidInput == value)
            {
                return;
            }
            _filter.TidInput = value;
            _filter.ClearErrorOnInputChange();
            Raise();
            ScheduleAutoApply();
        }
    }

    /// <summary>Tag 条件原文。</summary>
    public string TagText
    {
        get => _filter.TagInput;
        set
        {
            if (_filter.TagInput == value)
            {
                return;
            }
            _filter.TagInput = value;
            _filter.ClearErrorOnInputChange();
            Raise();
            ScheduleAutoApply();
        }
    }

    /// <summary>分钟条件原文（0–59）。</summary>
    public string MinuteText
    {
        get => _filter.MinuteInput;
        set
        {
            if (_filter.MinuteInput == value)
            {
                return;
            }
            _filter.MinuteInput = value;
            _filter.ClearErrorOnInputChange();
            Raise();
            ScheduleAutoApply();
        }
    }

    /// <summary>DLT ECU 条件原文。</summary>
    public string EcuText
    {
        get => _filter.EcuInput;
        set => SetFilterInput(_filter.EcuInput, value, v => _filter.EcuInput = v);
    }

    /// <summary>DLT 会话标识条件原文。</summary>
    public string SessionText
    {
        get => _filter.SessionInput;
        set => SetFilterInput(_filter.SessionInput, value, v => _filter.SessionInput = v);
    }

    /// <summary>DLT 消息计数条件原文。</summary>
    public string McntText
    {
        get => _filter.McntInput;
        set => SetFilterInput(_filter.McntInput, value, v => _filter.McntInput = v);
    }

    /// <summary>DLT Noar 条件原文。</summary>
    public string NoarText
    {
        get => _filter.NoarInput;
        set => SetFilterInput(_filter.NoarInput, value, v => _filter.NoarInput = v);
    }

    /// <summary>DLT Type 条件原文。</summary>
    public string TypeText
    {
        get => _filter.TypeInput;
        set => SetFilterInput(_filter.TypeInput, value, v => _filter.TypeInput = v);
    }

    /// <summary>DLT Subtype 条件原文。</summary>
    public string SubtypeText
    {
        get => _filter.SubtypeInput;
        set => SetFilterInput(_filter.SubtypeInput, value, v => _filter.SubtypeInput = v);
    }

    /// <summary>DLT APID 条件原文。</summary>
    public string ApidText
    {
        get => _filter.ApidInput;
        set => SetFilterInput(_filter.ApidInput, value, v => _filter.ApidInput = v);
    }

    /// <summary>DLT CTID 条件原文。</summary>
    public string CtidText
    {
        get => _filter.CtidInput;
        set => SetFilterInput(_filter.CtidInput, value, v => _filter.CtidInput = v);
    }

    /// <summary>时间区间起始原文（design D8）：面板内输入不自动生效，不走防抖；面板关闭统一校验生效。</summary>
    public string TimeFromText
    {
        get => _filter.TimeFromInput;
        set
        {
            var next = value ?? "";
            if (_filter.TimeFromInput == next)
            {
                return;
            }
            _filter.TimeFromInput = next;
            _filter.ClearErrorOnInputChange();
            Raise();
        }
    }

    /// <summary>时间区间结束原文。</summary>
    public string TimeToText
    {
        get => _filter.TimeToInput;
        set
        {
            var next = value ?? "";
            if (_filter.TimeToInput == next)
            {
                return;
            }
            _filter.TimeToInput = next;
            _filter.ClearErrorOnInputChange();
            Raise();
        }
    }

    /// <summary>崩溃类别勾选（0–3）：面板内勾选只更新状态，面板关闭统一生效。</summary>
    public IReadOnlyList<int> CrashKinds
    {
        get => _filter.CrashKinds;
        set
        {
            if (_filter.CrashKinds.SequenceEqual(value))
            {
                return;
            }
            _filter.CrashKinds = value;
            _filter.ClearErrorOnInputChange();
            Raise();
        }
    }

    /// <summary>条件原文的共同写入路径：变化时清错误、通知并安排自动生效。</summary>
    void SetFilterInput(string current, string? value, Action<string> set)
    {
        var next = value ?? "";
        if (current == next)
        {
            return;
        }
        set(next);
        _filter.ClearErrorOnInputChange();
        Raise();
        ScheduleAutoApply();
    }

    /// <summary>级别位掩码（双向绑定）；面板内切换只改这里，不发起查询。</summary>
    public int LevelMask
    {
        get => _filter.LevelMask;
        set
        {
            if (_filter.LevelMask == value)
            {
                return;
            }
            _filter.LevelMask = value;
            _filter.ClearErrorOnInputChange();
            Raise();
            Raise(nameof(LevelSummary));
        }
    }

    /// <summary>已生效的级别位掩码；面板 Esc 取消时恢复到此值。</summary>
    public int AppliedLevelMask => _filter.AppliedLevelMask;

    /// <summary>级别按钮提示：已选级别英文全称；未启用为空。</summary>
    public string LevelSummary => FilterConditions.LevelSummary(LevelMask);

    /// <summary>出错字段（红框定位）；无错误为 None。</summary>
    public FilterField FilterErrorField => _filter.ErrorField;

    /// <summary>级别面板 Esc 取消：恢复已生效的级别选择，不发起查询。</summary>
    public void RestoreAppliedLevels()
    {
        if (_filter.LevelMask == _filter.AppliedLevelMask)
        {
            return;
        }
        _filter.LevelMask = _filter.AppliedLevelMask;
        Raise(nameof(LevelMask));
        Raise(nameof(LevelSummary));
    }

    /// <summary>高级面板 Esc 取消：恢复到已生效的时间区间与崩溃类别（design D8）。</summary>
    public void RestoreAppliedAdvanced()
    {
        _filter.TimeFromInput = _filter.AppliedTimeFrom;
        _filter.TimeToInput = _filter.AppliedTimeTo;
        _filter.CrashKinds = _filter.AppliedCrashKinds;
        Raise(nameof(TimeFromText));
        Raise(nameof(TimeToText));
        Raise(nameof(CrashKinds));
    }

    /// <summary>过滤套用 / 清除后的滚动目标（视图行号 + 屏幕行偏移，design D2）；窗口据此移动滚动条。</summary>
    public event Action<long, long>? ScrollRequested;

    /// <summary>打开文件对话框 → 装载。窗口层提供 StorageProvider。</summary>
    public async Task OpenFileAsync(TopLevel topLevel)
    {
        if (!OpenEnabled)
        {
            SetStatus("Status.OpenDisabledWhileCapturing");
            return;
        }
        var path = await PickLogFileAsync(topLevel, _loc["Menu.Open"]);
        if (path is null)
        {
            return;
        }
        await LoadFileAsync(path);
    }

    /// <summary>
    /// 「打开（指定编码）」：显式编码随本次打开写入 <c>options.encoding</c>，不持久化
    /// （spec encoding-override）。能力不支持或未知时给出说明并保持当前文档；取消文件
    /// 选择不发起装载、不改变当前文档、状态栏无错误提示。
    /// </summary>
    public async Task OpenFileWithEncodingAsync(TopLevel topLevel, OpenEncoding encoding)
    {
        if (!OpenEnabled)
        {
            SetStatus("Status.OpenDisabledWhileCapturing");
            return;
        }
        if (Capabilities.EncodingOverride != CapabilitySupport.Supported)
        {
            SetStatus("Status.EncodingUnsupported");
            return;
        }
        var path = await PickLogFileAsync(topLevel, _loc["Menu.OpenWithEncoding"]);
        if (path is null)
        {
            return;
        }
        await LoadFileAsync(path, encoding);
    }

    /// <summary>文件选择对话框（打开与指定编码共用）；取消返回 null（design D2）。</summary>
    async Task<string?> PickLogFileAsync(TopLevel topLevel, string title)
    {
        // 压缩扩展名按能力放行（压缩 change D6）：能力支持才入过滤引导；旧引擎仍可经
        // 「所有文件」选择压缩文件，引擎按既有嗅探明确拒收，行为自洽
        string[] patterns = Capabilities.CompressedOpen == CapabilitySupport.Supported
            ? ["*.log", "*.txt", "*.dlt", "*.gz", "*.zip", "*.tar.gz", "*.tgz", "*.7z"]
            : ["*.log", "*.txt", "*.dlt"];
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = title,
                // 日志文件过滤项为引导增强；保留所有文件兜底，不改变可打开集合（本 change D6）
                FileTypeFilter =
                [
                    new FilePickerFileType(_loc["Open.FileTypeLog"])
                    {
                        Patterns = patterns,
                    },
                    new FilePickerFileType(_loc["Open.FileTypeAll"]) { Patterns = ["*.*"] },
                ],
            });
        return files.Count > 0 && files[0].Path is { } path ? path.LocalPath : null;
    }

    /// <summary>
    /// 装载流程：plan →（容器源：entry 选择）→ commit → 轮询事件至 done；错误落在状态栏
    /// （spec 数据来源不可用）。容器 entry 选择发生在视图重置之前：取消选择不改变当前文档。
    /// </summary>
    public async Task LoadFileAsync(string path, OpenEncoding encoding = OpenEncoding.Auto, string? entry = null)
    {
        if (CaptureActive)
        {
            SetStatus("Status.OpenDisabledWhileCapturing");
            return;
        }
        // 进入源获取前等待启动维护结束（design D4/D8）：已完成时不产生额外等待，未完成时不冻结界面
        await _waitForMaintenance();
        await Dispatcher.UIThread.InvokeAsync(() => _loadCts?.Cancel());

        var cts = new CancellationTokenSource();
        long generation = 0;
        var progress = new Progress<LogcoreProgress>(p => ApplyProgress(generation, path, p));
        var proxyRoute = false;
        try
        {
            var token = cts.Token;
            var source = LogFileLoader.Plan(path, AppStorage.Roots, encoding, AppStorage.Settings.FileProxy);
            proxyRoute = source.PlanInfo.Route == "ProxySpool";
            string? selected;
            try
            {
                selected = entry;
                if (selected is null)
                {
                    var resolution = await ResolveEntryAsync(source, token);
                    if (resolution.Cancelled)
                    {
                        // 用户取消 entry 选择：整体取消，不进入装载、不重置视图
                        source.Dispose();
                        return;
                    }
                    selected = resolution.Entry;
                }
            }
            catch
            {
                // entry 解析失败（含无宿主的多 entry 容器）：句柄尚未移交，就地释放
                source.Dispose();
                throw;
            }
            // 超大文件确认（design D7）：plan 后、commit 前拦截；取消释放句柄，不产生暂存目录。
            if (!await ShouldProceedWithHugeFileAsync(source.PlanInfo.Route, source.PlanInfo.EstimatedSize))
            {
                if (proxyRoute)
                {
                    StartupLog.Write("INFO", $"文件代理拉取取消（超大文件确认）：{path}");
                }
                source.Dispose();
                return;
            }
            if (proxyRoute)
            {
                // 分流决策留痕（spec next/file-proxy 诊断留痕）：自动=直读失败转代理，开启=强制。
                var mode = FileProxyConfig.ParseMode(AppStorage.Settings.FileProxy?.Mode);
                StartupLog.Write("INFO", mode == FileProxyMode.Auto
                    ? $"文件代理分流：自动模式直读失败转代理：{path}"
                    : $"文件代理分流：开启模式强制经代理：{path}");
            }
            // commit 点（压缩 D3）：此后按既有装载流程呈现
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _loadCts = cts;
                ResetForLoad();
                // 拉取进行中即显示文件代理渠道；装载完成后以描述符渠道为准。
                SetChannel(proxyRoute ? "FileProxy" : "Local");
                generation = BeginLoad(path, proxyRoute);
            });
            // 装载成功才回调记录最近文件（含 0 行文件）；失败 / 取消不记录（design D4）
            var outcome = await LogFileLoader.FinishAsync(
                source, path, selected, AppStorage.Settings.AddRecentFile, token, progress);
            if (proxyRoute)
            {
                StartupLog.Write("INFO", $"文件代理拉取完成：{path}，行数 {outcome.Rows}");
            }
            var old = _source;
            _source = outcome.Source;
            _ = Task.Run(() => old?.Dispose());

            var rows = outcome.Rows;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _openedFilePath = path;
                _openedEntry = selected;
                _captureFilePath = null;
                // 状态栏编码段随装载回执（design D7）；失败 / 取消不写入（ResetForLoad 已清）
                _descriptorEncoding = outcome.Descriptor.Encoding;
                SetChannel(outcome.Descriptor.Channel);
                ApplyColumnSet(outcome.Descriptor);
                LineNumbering = outcome.Descriptor.LineNumbering;
                _decodeWarnings = outcome.Descriptor.Warnings;
                TotalRows = rows;
                if (rows > 0)
                {
                    _fullView = new LogPageProvider(outcome.Source, rows);
                    ViewRowCount = rows;
                    Provider = _fullView;
                    SetMarks(CreateMarkController(outcome.Source));
                    SetStatus("Status.Loaded", rows);
                }
                else
                {
                    SetStatus("Status.Empty");
                }
            _loadedStatusRows = rows;
            // 装载完成启动监测（design D5/D7/D12）：仅打开文件文档；代理文档显式豁免
            StartFileMonitorForLocalDocument(path);
            // 新文档口径就绪（换文件 / 首次装载）：弹窗打开时按新文件全量刷新（design D9）
            _statsLastFilterActive = _filter.IsActive;
            RaiseStatsScopeVersion();
            // 按目标格式恢复过滤（本 change D3/D4）：列集、provider 与标记源均已就绪
            if (rows > 0)
            {
                _filterRestore = RestoreFilterForFormatAsync(_sourceFormat);
            }
            });
        }
        catch (OperationCanceledException)
        {
            // 被下一次装载顶替，静默（监测由新装载接管）；代理拉取取消留痕。
            if (proxyRoute)
            {
                StartupLog.Write("INFO", $"文件代理拉取取消：{path}");
            }
        }
        catch (LogcoreUnavailableException e)
        {
            // 组件缺失（design D2）：呈现面只带探测路径，开发者指引进诊断日志
            await Dispatcher.UIThread.InvokeAsync(StopFileMonitor);   // 装载失败停监测（design D7）
            StartupLog.Write("ERROR", $"logcore 原生库不可用：{e.Message}", e);
            await SetErrorAsync("Error.LogcoreMissing", e.ProbePath);
        }
        catch (LogcoreException e)
        {
            // 文件原因的装载失败：移除该最近条目（design D9）；取消与组件不可用不移除
            await Dispatcher.UIThread.InvokeAsync(StopFileMonitor);   // 装载失败停监测（design D7）
            if (IsProxyFailureCode(e.Code))
            {
                StartupLog.Write("WARN", $"文件代理拉取失败：{e.CodeName} {path}");
            }
            AppStorage.Settings.RemoveRecentFiles([path]);
            if (e.Code == LogcoreErrorCodes.DltDecodeFailed)
            {
                // 解码失败：错误说明指明解码失败与失败位置，不回退通用文案（本 change D7）
                var offset = e.Params.TryGetValue("offset", out var value)
                    && value.ValueKind == JsonValueKind.Number
                    && value.TryGetInt64(out var position)
                    ? position
                    : -1;
                await SetErrorAsync("Error.Load.DltDecodeFailed", offset);
            }
            else
            {
                // 已知码映射本地化说明（design D3）；未知码回退通用文案，码名与消息进诊断日志
                var key = LoadFailureStatusKey(e.Code);
                if (key == "Error.LoadFailed")
                {
                    StartupLog.Write("ERROR", $"装载失败：{e.CodeName} {e.Message}", e);
                }
                await SetErrorAsync(key);
            }
        }
        catch (Exception e)
        {
            await Dispatcher.UIThread.InvokeAsync(StopFileMonitor);   // 装载失败停监测（design D7）
            AppStorage.Settings.RemoveRecentFiles([path]);
            await SetErrorAsync("Error.OpenFailed", e.Message);
        }
    }

    /// <summary>
    /// 按描述符落定源格式与数据列集：呈现顺序沿用界面既有列序（已知列），未知列 id 按
    /// 声明序追加其后；缺列集或形状不符回退 logcat（spec 列集随源格式）。
    /// DLT 源按列显隐设置（缺失时取描述符缺省可见列）决定可见数据列（本 change D7）。
    /// </summary>
    void ApplyColumnSet(LogcoreDescriptor descriptor)
    {
        var format = string.IsNullOrWhiteSpace(descriptor.Format)
            ? NextSettingsService.LogcatFormat
            : descriptor.Format;
        IReadOnlyList<LogcoreColumnDef> declared;
        try
        {
            declared = descriptor.Columns;
        }
        catch (Exception)
        {
            declared = [];
        }
        var declaredDataIds = declared
            .Select(c => c.Id)
            .Where(id => id != ColumnLayout.MessageColumnId && id != ColumnLayout.RowColumnId)
            .ToArray();
        if (declaredDataIds.Length == 0)
        {
            format = NextSettingsService.LogcatFormat;
            declared = [];
        }

        _sourceFormat = format;
        _columnDefs = declared;
        _hiddenColumnIds = ResolveHiddenColumns(format, declared);
        _dataColumnIds = ResolveVisibleColumns(format, declared);
        _filter.HiddenColumns = _hiddenColumnIds;
        ApplyDltTypeFilter();
        ColumnSetApplied?.Invoke(format, _dataColumnIds);
    }

    /// <summary>logcat 数据列按宿主既有界面序；DLT 按声明序剔除被隐藏列（本 change D7）。</summary>
    IReadOnlyList<string> ResolveVisibleColumns(string format, IReadOnlyList<LogcoreColumnDef> declared)
    {
        var ids = declared
            .Select(c => c.Id)
            .Where(id => id != ColumnLayout.MessageColumnId && id != ColumnLayout.RowColumnId)
            .ToArray();
        if (ids.Length == 0)
        {
            return ColumnLayout.LogcatDataColumns;
        }
        if (ColumnLayout.IsDltFormat(format))
        {
            var hidden = _hiddenColumnIds.ToHashSet(StringComparer.Ordinal);
            return ids.Where(id => !hidden.Contains(id)).ToArray();
        }
        var declaredSet = ids.ToHashSet(StringComparer.Ordinal);
        var ordered = ColumnLayout.KnownColumnOrder
            .Where(declaredSet.Contains)
            .ToList();
        ordered.AddRange(ids.Where(id => !ColumnLayout.KnownColumnOrder.Contains(id)));
        return ordered;
    }

    /// <summary>当前生效的隐藏列集合：DLT 有记录以记录为准，无记录取描述符缺省不可见列。</summary>
    IReadOnlyList<string> ResolveHiddenColumns(string format, IReadOnlyList<LogcoreColumnDef> declared)
    {
        if (!ColumnLayout.IsDltFormat(format) || declared.Count == 0)
        {
            return [];
        }
        if (AppStorage.Current is { } settings && settings.HasHiddenColumns(format))
        {
            return settings.HiddenColumnsFor(format);
        }
        return declared.Where(c => !c.DefaultVisible).Select(c => c.Id).ToArray();
    }

    /// <summary>消息类型显示筛选只对 DLT 源生效（logcat 源结果集不受影响，本 change D9）。</summary>
    void ApplyDltTypeFilter()
    {
        _filter.ExcludedTypes = ColumnLayout.IsDltFormat(_sourceFormat) && AppStorage.Current is { } settings
            ? DltMessageTypes.UncheckedNames(settings.DltTypes)
            : [];
    }

    /// <summary>当前描述符声明的列（列选择菜单按列池顺序取用）。</summary>
    public IReadOnlyList<LogcoreColumnDef> DeclaredColumns => _columnDefs;

    /// <summary>列显隐是否可用：仅 DLT 源且描述符已声明列（logcat 不提供列选择，本 change D7）。</summary>
    public bool ColumnVisibilitySupported =>
        ColumnLayout.IsDltFormat(_sourceFormat) && _columnDefs.Count > 0;

    /// <summary>某列当前是否可见（含正文列）。</summary>
    public bool IsColumnVisible(string columnId) =>
        !_hiddenColumnIds.Contains(columnId, StringComparer.Ordinal);

    /// <summary>正文列是否呈现（列显隐设置可隐藏末列）。</summary>
    public bool MessageColumnVisible =>
        ColumnVisibilitySupported ? IsColumnVisible(ColumnLayout.MessageColumnId) : true;

    /// <summary>某列的文案键（描述符声明值；未声明为空串，调用方回退缺省键）。</summary>
    public string ColumnLabelKey(string columnId) =>
        _columnDefs.FirstOrDefault(c => c.Id == columnId)?.LabelKey ?? "";

    /// <summary>消息类型某类是否勾选显示（设置缺失按全勾选）。</summary>
    public bool IsDltTypeEnabled(DltMessageType type) =>
        AppStorage.Current?.DltTypes.IsEnabled(type) ?? true;

    /// <summary>
    /// 切换某数据列的显隐（本 change D7）：按源格式落盘、即时重排列集，
    /// 不重新装载文档；已生效条件中该维度随之剔除。
    /// </summary>
    public void SetColumnVisible(string columnId, bool visible)
    {
        if (!ColumnVisibilitySupported)
        {
            return;
        }
        var hidden = _hiddenColumnIds.ToList();
        if (visible)
        {
            hidden.RemoveAll(id => id == columnId);
        }
        else if (!hidden.Contains(columnId))
        {
            hidden.Add(columnId);
        }
        AppStorage.Current?.SetHiddenColumns(_sourceFormat, hidden);
        _hiddenColumnIds = hidden;
        _dataColumnIds = ResolveVisibleColumns(_sourceFormat, _columnDefs);
        // 级别维度随列剔除（本 change D3/D4）：入口消失后不得留下无入口的级别条件，
        // 选择状态同步复位为未启用，避免重新勾选级别列时面板显示上次勾选却实际未生效。
        if (!visible && columnId == "level")
        {
            LevelMask = 0;
        }
        _filter.HiddenColumns = hidden;
        ColumnSetApplied?.Invoke(_sourceFormat, _dataColumnIds);
        ColumnVisibilityChanged?.Invoke();
    }

    /// <summary>切换某类 DLT 消息类型的显示勾选并落盘（本 change D9）：不重新装载文档。</summary>
    public void SetDltTypeEnabled(DltMessageType type, bool enabled)
    {
        AppStorage.Current?.SetDltType(type, enabled);
        ApplyDltTypeFilter();
        ColumnVisibilityChanged?.Invoke();
    }

    /// <summary>测试 seam：当前源格式（列集落定断言）。</summary>
    internal string SourceFormatForTest => _sourceFormat;

    /// <summary>测试 seam：当前源格式数据列 id 序列（列集落定断言）。</summary>
    internal IReadOnlyList<string> DataColumnIdsForTest => _dataColumnIds;

    /// <summary>测试 seam：直接落定列集（真实装载流程走 core）。</summary>
    internal void ApplyColumnSetForTest(LogcoreDescriptor descriptor) => ApplyColumnSet(descriptor);

    /// <summary>测试 seam：回到装载前状态（采集回退列集断言走采集重置）。</summary>
    internal void ResetForCaptureForTest() => ResetForCapture();

    /// <summary>测试 seam：注入解码警告快照（状态栏提示断言）。</summary>
    internal void SetDecodeWarningsForTest(params LogcoreWarning[] warnings)
    {
        _decodeWarnings = warnings;
        Raise(nameof(StatusText));
    }

    // ── 设备采集（design D2/D4/D9） ──

    /// <summary>刷新在线设备列表；采集期间拒绝。</summary>
    public async Task RefreshDevicesAsync()
    {
        if (CaptureActive)
        {
            return;
        }
        try
        {
            var devices = await Task.Run(() => _adb.ListOnlineDevicesAsync(CancellationToken.None));
            var previous = SelectedDevice?.Serial;
            Devices.Clear();
            foreach (var device in devices)
            {
                Devices.Add(device);
            }
            SelectedDevice = Devices.FirstOrDefault(d => d.Serial == previous) ?? Devices.FirstOrDefault();
            SetStatus(devices.Count == 0 ? "Status.NoDevices" : "Status.DevicesRefreshed", devices.Count);
        }
        catch (Exception error)
        {
            SetStatus("Status.DeviceListFailed", error.Message);
        }
    }

    /// <summary>开始采集：结束当前文档，建 Device 源并进入实时视图。</summary>
    public async Task StartCaptureAsync()
    {
        if (SelectedDevice is not { } device || CaptureActive)
        {
            return;
        }
        if (_capture is { } stale)
        {
            // 上次失败留下的控制器（失败态下仍可能持有采集句柄）：重新开始前释放，避免句柄与文件泄漏
            UnhookCapture(stale);
            stale.Dispose();
            _capture = null;
        }
        await Dispatcher.UIThread.InvokeAsync(() => ResetForCapture());
        _captureDeviceLost = false;
        SetCaptureState(CaptureState.Starting);
        SetStatus("Status.CaptureStarting", device.Display);

        var controller = new CaptureController(
            _adb, AppStorage.Roots.TempDir, _openCaptureSession);
        controller.Changed += OnCaptureChanged;
        controller.StreamEnded += OnCaptureStreamEnded;
        _capture = controller;
        try
        {
            await controller.StartAsync(device.Serial);
            await Dispatcher.UIThread.InvokeAsync(() => AttachCaptureView(controller));
        }
        catch (Exception error)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                UnhookCapture(controller);
                controller.Dispose();
                _capture = null;
                SetCaptureState(CaptureState.Idle);
                StartupLog.Write("ERROR", $"采集启动失败：{error.Message}", error);
                // 引擎失败带回原始原因（错误码 + path/osError）：引导语本地化、原因保持原文
                if (EngineDetail(error) is { Length: > 0 } detail)
                {
                    SetStatus("Status.CaptureFailed", detail);
                }
                else
                {
                    // 未知异常（design D2）：通用文案，原始消息进诊断日志，不直达状态栏
                    SetStatus("Status.CaptureFailedGeneric");
                }
            });
        }
    }

    /// <summary>停止采集：停取流 → 推残余 → 排空 → 原地提升；零行走空闲，失败走复制兜底。</summary>
    public async Task StopCaptureAsync()
    {
        var controller = _capture;
        if (controller is null || !CanStopCapture)
        {
            return;
        }
        CancelAutoApply();   // 停止收尾取消尚未到点的自动过滤
        while (_filter.IsFiltering)
        {
            await Task.Delay(10);   // 已开始的回填不可中断，等待在途切换完成后再收尾
        }
        SetCaptureState(CaptureState.Stopping);
        SetStatus("Status.CaptureStopping");
        CaptureStopOutcome outcome;
        try
        {
            outcome = await controller.StopAsync();
        }
        catch (Exception error)
        {
            outcome = new CaptureStopOutcome(CaptureStopResult.Failed, controller.Rows, controller.CapturePath, error);
        }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            switch (outcome.Result)
            {
                case CaptureStopResult.Promoted:
                    FinishStopPromoted(controller, outcome);
                    break;
                case CaptureStopResult.Empty:
                    FinishStopEmpty(controller);
                    break;
                case CaptureStopResult.Aborted:
                    FinishStopAborted(controller, outcome);
                    break;
                default:
                    _ = FinishStopFailedAsync(controller, outcome);
                    break;
            }
        });
    }

    /// <summary>
    /// 清空当前选中设备的日志缓冲区（显式动作）。采集运行中先确认，再丢弃已采集内容并清缓冲、重开采集；
    /// 非采集态维持直清。确认委托由窗口注入，缺省直接通过（无界面测试口径）。
    /// </summary>
    public Func<Task<bool>>? ConfirmCaptureClear { get; set; }

    /// <summary>清空全部标记确认对话框委托（窗口注入，测试可替换）；取消零副作用。</summary>
    public Func<Task<bool>>? ConfirmClearMarks { get; set; }

    /// <summary>
    /// entry 选择界面委托（压缩 change D3）：容器源多 entry 时在 plan 与 commit 之间
    /// 由窗口宿主提供选择；返回 null 表示用户取消。无宿主注册时多 entry 容器按
    /// ENTRY_NOT_SELECTED 明确失败，不猜测 entry。
    /// </summary>
    Func<LogcoreSource, LogcoreCompressedPlan, CancellationToken, Task<string?>>? _entrySelector;

    public void SetEntrySelector(
        Func<LogcoreSource, LogcoreCompressedPlan, CancellationToken, Task<string?>> selector)
    {
        _entrySelector = selector;
    }

    /// <summary>外部变更确认对话框委托（窗口注入，测试可替换）；参数为路径与「文件已缺失」标记；缺省视为确认。</summary>
    public Func<string, bool, Task<bool>>? ConfirmFileChanged { get; set; }

    /// <summary>超大文件确认委托（design D7）：参数为预计大小；缺省视为确认（无界面测试口径）。</summary>
    public Func<long, Task<bool>>? ConfirmHugeFile { get; set; }

    public string HugeFileConfirmTitle => _loc["FileProxy.HugeConfirmTitle"];
    public string HugeFileConfirmOk => _loc["FileProxy.HugeConfirmOk"];
    public string HugeFileConfirmCancel => _loc["FileProxy.Cancel"];

    /// <summary>超大文件确认正文（含可读大小），随语言切换重建。</summary>
    public string HugeFileConfirmText(long bytes) =>
        string.Format(_loc["FileProxy.HugeConfirmText"], FormatBytes(bytes));

    /// <summary>plan 后、commit 前的大文件门控：仅经代理装载且预计大小达阈值时询问。</summary>
    internal async Task<bool> ShouldProceedWithHugeFileAsync(string route, long? estimatedSize)
    {
        if (route != "ProxySpool" || !FileProxyConfig.NeedsHugeFileConfirm(estimatedSize))
        {
            return true;
        }
        return ConfirmHugeFile is { } confirm
            ? await confirm(estimatedSize!.Value)
            : true;
    }

    /// <summary>外部变更确认文案（窗口据此构造对话框，随语言切换即时刷新，design D3）。</summary>
    public string FileChangeConfirmTitle => _loc["FileChange.ConfirmTitle"];
    public string FileChangeConfirmText => _loc["FileChange.ConfirmText"];
    public string FileChangeMissingText => _loc["FileChange.MissingText"];
    public string FileChangeConfirmOk => _loc["FileChange.ConfirmOk"];
    public string FileChangeConfirmCancel => _loc["Capture.ClearConfirmCancel"];

    /// <summary>「清空全部标记」入口可用性：标记入口可用且当前有标记（design D13）。</summary>
    public bool CanClearMarks => MarksEnabled && MarkCount > 0;

    /// <summary>
    /// 清空当前源全部标记（design D13）：确认后作用于底层标记存储（含持久化），
    /// 「仅看标记」结果集沿冻结口径不自动重建；失败走状态栏，标记与计数保持不变。
    /// </summary>
    public async Task ClearAllMarksAsync()
    {
        if (!CanClearMarks)
        {
            return;
        }
        var confirmed = ConfirmClearMarks is { } confirm ? await confirm() : true;
        if (!confirmed)
        {
            return;
        }
        try
        {
            _marks!.Clear();
            SetStatus("Mark.Cleared");
        }
        catch (Exception)
        {
            SetStatus("Mark.Failed");
        }
    }

    /// <summary>测试 seam：无窗口环境用假重开代替 StartCaptureAsync 的 UI 调度。</summary>
    internal Func<Task>? RestartCaptureForTest { get; set; }

    /// <summary>测试 seam：停流阶段失败的既有收尾（无窗口环境用假收尾代替）。</summary>
    internal Func<Task>? StopFallbackForTest { get; set; }

    /// <summary>采集态清空确认对话框的本地化文案（窗口据此构造，语言切换即时刷新）。</summary>
    public string ClearConfirmTitle => _loc["Capture.ClearConfirmTitle"];
    public string ClearConfirmText => _loc["Capture.ClearConfirmText"];
    public string ClearConfirmOk => _loc["Capture.ClearConfirmOk"];
    public string ClearConfirmCancel => _loc["Capture.ClearConfirmCancel"];

    /// <summary>清空全部标记确认文案（design D13）：随语言切换即时刷新。</summary>
    public string MarkClearConfirmTitle => _loc["Mark.ClearConfirmTitle"];
    public string MarkClearConfirmText => _loc["Mark.ClearConfirmText"];
    public string MarkClearConfirmOk => _loc["Capture.ClearConfirmOk"];
    public string MarkClearConfirmCancel => _loc["Capture.ClearConfirmCancel"];

    public async Task ClearLogAsync()
    {
        if (SelectedDevice is not { } device || !CanClearLog)
        {
            return;
        }
        if (_captureState != CaptureState.Capturing)
        {
            try { await ClearDeviceLogAsync(device.Serial); } catch { /* 状态已由 ClearDeviceLogAsync 落 */ }
            return;
        }

        var confirmed = ConfirmCaptureClear is { } confirm
            ? await confirm()
            : true;
        if (!confirmed)
        {
            return;   // 取消确认零副作用
        }

        var controller = _capture;
        try
        {
            if (controller is not null)
            {
                UnhookCapture(controller);
                await controller.DiscardAsync();
                controller.Dispose();
                _capture = null;
            }
        }
        catch (Exception error)
        {
            // 停流阶段失败：内容尚未丢弃，按既有掉线收尾提升为文件视图
            if (controller is not null)
            {
                _capture = controller;
                controller.Changed += OnCaptureChanged;
                controller.StreamEnded += OnCaptureStreamEnded;
                if (StopFallbackForTest is { } fallback)
                {
                    await fallback();
                }
                else
                {
                    await StopCaptureAsync();
                }
            }
            SetStatus("Status.ClearLogStopFailed", error.Message);
            return;
        }

        Exception? clearError = null;
        try
        {
            await ClearDeviceLogAsync(device.Serial);
        }
        catch (Exception error)
        {
            clearError = error;   // 清缓冲失败不影响重开
        }
        SetCaptureState(CaptureState.Idle);
        try
        {
            if (RestartCaptureForTest is { } restart)
            {
                await restart();
            }
            else
            {
                await StartCaptureAsync();
            }
            SetStatus(clearError is null
                ? "Status.ClearLogCaptureRestarted"
                : "Status.ClearLogPartial", clearError?.Message ?? "");
        }
        catch (Exception error)
        {
            SetCaptureState(CaptureState.Idle);
            SetStatus("Status.ClearLogRestartFailed", error.Message);
        }
    }

    async Task ClearDeviceLogAsync(string serial)
    {
        try
        {
            await Task.Run(() => _adb.ClearLogAsync(serial, CancellationToken.None));
            SetStatus("Status.ClearLogSucceeded");
        }
        catch (Exception error)
        {
            SetStatus("Status.ClearLogFailed", error.Message);
            throw;
        }
    }

    /// <summary>失败兜底复制失败后的重试入口。</summary>
    public async Task RetryCaptureRecoveryAsync()
    {
        var controller = _capture;
        if (controller is null || !CaptureCanRetry)
        {
            return;
        }
        await FinishStopFailedAsync(
            controller,
            new CaptureStopOutcome(CaptureStopResult.Failed, controller.Rows, controller.CapturePath, null));
    }

    /// <summary>
    /// 另存为（design D11）：采集与收尾中禁用；提升后可用；保存先于关闭采集源。
    /// 覆盖确认由系统保存对话框承担，取消时目标文件不变。
    /// </summary>
    public async Task SaveAsAsync(TopLevel topLevel)
    {
        if (!CanSaveAs)
        {
            if (CaptureActive)
            {
                SetStatus("Status.SaveAsDisabledWhileCapturing");
            }
            return;
        }
        var sourcePath = _captureFilePath ?? _openedFilePath;
        if (sourcePath is null)
        {
            return;
        }
        var suggested = CaptureSaveFile.DefaultFileName(
            SelectedDevice?.Serial ?? "device", DateTime.Now);
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                Title = _loc["Capture.SaveAs"],
                SuggestedFileName = suggested,
                DefaultExtension = "log",
            });
        if (file?.Path is not { } target)
        {
            return;
        }
        try
        {
            await CaptureSaveFile.CopyAsync(sourcePath, target.LocalPath, overwrite: true);
            SetStatus("Status.SaveAsSucceeded", target.LocalPath);
        }
        catch (Exception error)
        {
            SetStatus("Status.SaveAsFailed", error.Message);
        }
    }

    /// <summary>采集期间尝试标记：只提示，不改标记。</summary>
    public void ShowMarkDisabledWhileCapturing() => SetStatus("Status.MarkDisabledWhileCapturing");

    /// <summary>测试 seam：导出目标路径覆盖（跳过保存对话框）；返回 null 视为用户取消。</summary>
    internal Func<string, string?>? ExportTargetOverride;

    /// <summary>导出进度放行的最小间隔（毫秒）。</summary>
    internal const int ExportProgressIntervalMilliseconds = 200;

    /// <summary>
    /// 「导出标记行…」（design D2）：门控 → markedOnly 查询快照（core 规范：装载中开查询
    /// 被拒，装载期入口已置灰）→ 保存对话框 → 后台导出。查询句柄随导出终态释放。
    /// </summary>
    public async Task ExportMarkedAsync(TopLevel topLevel)
    {
        if (!CanExportMarked)
        {
            return;
        }
        IQueryPageSource query;
        try
        {
            query = _openQueryForExport(FilterKeywords.BuildPayload([], markedOnly: true));
        }
        catch (SourceNotLoadedException)
        {
            // 专属文案（design D4）：不透传内部异常消息
            SetStatus("Export.NoSourceLoaded");
            return;
        }
        catch (Exception error)
        {
            SetStatus("Export.OpenQueryFailed", error.Message);
            return;
        }
        var total = query.RowCount;
        if (total == 0)
        {
            FreeQueryQuietly(query);
            SetStatus("Export.NothingToExport");
            return;
        }
        var target = await PickExportTargetAsync(SuggestedExportName(SourcePathForName, marked: true), topLevel);
        if (target is null)
        {
            FreeQueryQuietly(query);
            return;
        }
        await RunExportAsync(
            new RowSetExporter(new FileExportGateway()),
            [new ExportRowRange(0, (long)total)],
            new MarkedRowExportSource(query),
            target,
            total,
            query);
    }

    /// <summary>
    /// 「导出选择行…」（design D3）：区间快照由窗口在触发时刻固定后传入，与 Ctrl+C 同源；
    /// 视图取行源引用一并传入（导出中过滤已冻结，引用保持有效）。
    /// </summary>
    internal async Task ExportSelectionAsync(
        TopLevel topLevel,
        IReadOnlyList<ExportRowRange> ranges,
        IViewRowSource viewSource)
    {
        if (!CanExportSelection || ranges.Count == 0)
        {
            return;
        }
        var target = await PickExportTargetAsync(SuggestedExportName(SourcePathForName, marked: false), topLevel);
        if (target is null)
        {
            return;
        }
        var total = 0L;
        foreach (var range in ranges)
        {
            total += range.Count;
        }
        await RunExportAsync(
            new RowSetExporter(new FileExportGateway()),
            ranges,
            new ViewRowExportSource(viewSource),
            target,
            (ulong)total,
            null);
    }

    /// <summary>取消进行中的导出（状态栏取消入口）：行集合导出走取消令牌，结果集导出由 runner 置位引擎取消。</summary>
    public void CancelExport() => _exportCts?.Cancel();

    // ── 导出当前结果集（design D1–D8） ──

    /// <summary>测试 seam：exportFormats 能力覆盖（null = 读引擎符号存在性）。</summary>
    internal bool? SupportsExportFormatsOverride;

    /// <summary>
    /// exportFormats 能力（design D2/D8）：新导出符号存在即支持；引擎缺失或能力无法确认时
    /// 为 false，选项面只呈现 Text（不静默按结构化选项导出）。
    /// </summary>
    public bool SupportsExportFormats
    {
        get
        {
            if (SupportsExportFormatsOverride is { } overridden)
            {
                return overridden;
            }
            try
            {
                return LogcoreLibrary.Load().SupportsExportFormats;
            }
            catch (LogcoreUnavailableException)
            {
                return false;
            }
        }
    }

    /// <summary>测试 seam：结果集导出 runner 覆盖（真实实现走 core 作业事件轮询）。</summary>
    internal IResultSetExportRunner ResultSetRunner { get; set; } = new ResultSetExportRunner();

    /// <summary>「导出当前结果集」可用性（spec：文档装载完成且无导出进行中即可用，不依赖标记与选择）。</summary>
    public bool CanExportResultSet =>
        _openedFilePath is not null && !CaptureActive && !IsLoading && !ExportActive;

    /// <summary>
    /// 「导出当前结果集…」（design D1/D4）：门控 → 选项对话框 → 保存对话框 → 开临时查询
    /// → core 带选项导出作业。取消任一对话框不产生文件；临时查询由 runner 受理后释放。
    /// </summary>
    internal async Task ExportResultSetAsync(
        TopLevel topLevel,
        Func<ExportOptionsRequest, Task<ExportOptionsResult?>> openOptions)
    {
        if (!CanExportResultSet)
        {
            return;
        }
        var columns = DescriptorExportColumns();
        var request = new ExportOptionsRequest(SupportsExportFormats, columns);
        var options = await openOptions(request);
        if (options is null)
        {
            return;
        }
        var filtered = _filter.ScopePayload is not null;
        var suggested = ResultSetExportName.Suggest(SourcePathForName, filtered, options);
        var target = await PickExportTargetAsync(suggested, topLevel, options.Format, options.Gzip);
        if (target is null)
        {
            return;
        }
        IQueryPageSource query;
        try
        {
            query = _openQueryForExport(_filter.ScopePayload ?? FilterKeywords.BuildPayload([]));
        }
        catch (SourceNotLoadedException)
        {
            SetStatus("Export.NoSourceLoaded");
            return;
        }
        catch (Exception error)
        {
            SetStatus("Export.OpenQueryFailed", error.Message);
            return;
        }
        await RunResultSetExportAsync(
            new ResultSetExportInvocation(query, target, Overwrite: true, options.ToInteropOptions()));
    }

    /// <summary>描述符声明列（design D5）；描述符缺列集或引擎不可用时为空（对话框不提供列选择）。</summary>
    IReadOnlyList<LogcoreColumnDef> DescriptorExportColumns()
    {
        try
        {
            return _source?.GetDescriptor().Columns ?? [];
        }
        catch (LogcoreException)
        {
            return [];
        }
    }

    internal async Task RunResultSetExportAsync(ResultSetExportInvocation invocation)
    {
        _exportActive = true;
        _exportProgress = (0, (long)invocation.Query.RowCount);
        _exportCts = new CancellationTokenSource();
        RaiseExportGates();
        var throttle = new ExportProgressThrottle(ExportProgressIntervalMilliseconds);
        var cts = _exportCts;
        var result = await ResultSetRunner.RunAsync(
            invocation,
            (written, total) =>
            {
                if (!throttle.TryNext(written, total, out _))
                {
                    return;
                }
                _exportProgress = (written, total);
                Raise(nameof(StatusText));
            },
            cts.Token).ConfigureAwait(false);
        _exportActive = false;
        _exportProgress = null;
        _exportCts.Dispose();
        _exportCts = null;
        RaiseExportGates();
        switch (result.Outcome)
        {
            case ResultSetExportOutcome.Completed:
                if (result.Warnings.Count > 0)
                {
                    SetStatus("Export.CompletedWithWarnings", result.Rows, result.TargetPath,
                        result.Warnings.Sum(w => w.Count));
                }
                else
                {
                    SetStatus("Export.Completed", result.Rows, result.TargetPath);
                }
                break;
            case ResultSetExportOutcome.Cancelled:
                SetStatus("Export.Cancelled", result.WrittenRows);
                break;
            default:
                SetStatus("Export.Failed", result.ReasonKey is not null ? _loc[result.ReasonKey] : result.Error ?? "");
                break;
        }
    }


    internal async Task RunExportAsync(
        RowSetExporter exporter,
        IReadOnlyList<ExportRowRange> ranges,
        IExportRowSource source,
        string targetPath,
        ulong total,
        object? queryLease)
    {
        _exportActive = true;
        _exportProgress = (0, (long)total);
        _exportCts = new CancellationTokenSource();
        RaiseExportGates();
        RowExportResult result;
        try
        {
            var throttle = new ExportProgressThrottle(ExportProgressIntervalMilliseconds);
            var cts = _exportCts;
            // 整体放后台线程：标记源取页是同步 native 调用，不得阻塞 UI（design D5）
            result = await Task.Run(() => exporter.ExportAsync(
                ranges,
                source,
                targetPath,
                (written, totalRows) =>
                {
                    if (!throttle.TryNext(written, totalRows, out _))
                    {
                        return;
                    }
                    _exportProgress = (written, totalRows);
                    Raise(nameof(StatusText));
                },
                cts.Token)).ConfigureAwait(false);
        }
        finally
        {
            if (queryLease is IDisposable disposable)
            {
                try { disposable.Dispose(); } catch { /* 释放失败不影响终态 */ }
            }
        }
        _exportActive = false;
        _exportProgress = null;
        _exportCts.Dispose();
        _exportCts = null;
        RaiseExportGates();
        switch (result.Outcome)
        {
            case RowExportOutcome.Completed:
                SetStatus("Export.Completed", result.WrittenRows, result.TargetPath);
                break;
            case RowExportOutcome.Cancelled:
                SetStatus("Export.Cancelled", result.WrittenRows);
                break;
            default:
                // 已登记原因按键取本地化说明（design D2）；环境类消息（I/O 等）原样作参数
                SetStatus("Export.Failed", result.ReasonKey is not null ? _loc[result.ReasonKey] : result.Error ?? "");
                break;
        }
    }

    internal async Task<string?> PickExportTargetAsync(string suggested, TopLevel topLevel) =>
        await PickExportTargetAsync(suggested, topLevel, LogcoreExportFormat.Text, gzip: false);

    /// <summary>
    /// 保存对话框（design D4）：覆盖确认由系统对话框承担；文件类型随导出格式变化，
    /// gzip 追加压缩扩展名。取消返回 null（不产生文件）。
    /// </summary>
    internal async Task<string?> PickExportTargetAsync(
        string suggested, TopLevel topLevel, LogcoreExportFormat format, bool gzip)
    {
        if (ExportTargetOverride is { } overridePath)
        {
            return overridePath(suggested);
        }
        string defaultExtension;
        string[] patterns;
        string typeKey;
        switch (format)
        {
            case LogcoreExportFormat.Csv:
                defaultExtension = "csv";
                patterns = gzip ? ["*.csv.gz", "*.csv"] : ["*.csv"];
                typeKey = "Export.FileTypeCsv";
                break;
            case LogcoreExportFormat.Json:
                defaultExtension = "json";
                patterns = gzip ? ["*.json.gz", "*.json"] : ["*.json"];
                typeKey = "Export.FileTypeJson";
                break;
            default:
                defaultExtension = "txt";
                patterns = gzip ? ["*.txt.gz", "*.txt"] : ["*.log", "*.txt"];
                typeKey = "Export.FileTypeText";
                break;
        }
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _loc["Export.SaveAsTitle"],
            SuggestedFileName = suggested,
            DefaultExtension = defaultExtension,
            FileTypeChoices =
            [
                new FilePickerFileType(_loc[typeKey]) { Patterns = patterns },
            ],
        });
        return file?.Path.LocalPath;
    }

    /// <summary>默认导出文件名（design D8）：源文件名 + 范围后缀。</summary>
    internal static string SuggestedExportName(string? sourcePath, bool marked) =>
        $"{(string.IsNullOrWhiteSpace(sourcePath) ? "logcat" : Path.GetFileNameWithoutExtension(sourcePath))}_{(marked ? "marked" : "selected")}";

    string? SourcePathForName => _captureFilePath ?? _openedFilePath;

    static void FreeQueryQuietly(IQueryPageSource query)
    {
        if (query is IDisposable disposable)
        {
            try { disposable.Dispose(); } catch { /* 释放失败不影响提示路径 */ }
        }
    }


    /// <summary>采集期间尝试打开文件：只提示。</summary>
    public void ShowOpenDisabledWhileCapturing() => SetStatus("Status.OpenDisabledWhileCapturing");

    // ── 文件外部变更监测与重新加载（design D3–D7） ──

    /// <summary>
    /// 「重新加载当前文件」可用性（design D6）：打开的文件文档装载完成、非采集、非导出中、
    /// 装载中不可用；禁用态不产生额外提示（采集 / 导出期间菜单置灰、F5 无反应）。
    /// </summary>
    public bool CanReloadFile => _openedFilePath is not null && !CaptureActive && !ExportActive && !IsLoading;

    /// <summary>手动重新加载（design D4）：以同一路径重走既有装载流程，文件无变化也整份重载。</summary>
    public async Task ReloadCurrentFileAsync()
    {
        if (!CanReloadFile)
        {
            return;
        }
        // F5 重载保留 entry 选择（压缩 D3）：entry 不复存在按装载失败呈现（spec「重载保留 entry」）
        await LoadFileAsync(_openedFilePath!, entry: _openedEntry);
    }

    /// <summary>装载成功后启动监测（design D5/D7）：启动前停止旧监测，以新装载为基线。</summary>
    /// <summary>
    /// 代理文档不启动本地文件戳监测（design D12 / spec next/file-change-reload）：
    /// 本地路径可能不可读，本地变化也不代表远端内容；F5 手动重载仍可整份重新拉取。
    /// </summary>
    void StartFileMonitorForLocalDocument(string path)
    {
        if (_descriptorChannel == "FileProxy")
        {
            StopFileMonitor();
            return;
        }
        StartFileMonitor(path);
    }

    void StartFileMonitor(string path)
    {
        StopFileMonitor();
        var monitor = _createFileMonitor is { } create ? create(path) : new FileChangeMonitor(path);
        monitor.Changed += (changedPath, kind) => OnFileChangedExternally(monitor, changedPath, kind);
        _fileMonitor = monitor;
        _monitoredPath = path;
    }

    /// <summary>停止并释放监测（换文件、开始采集、文档关闭、重载开始与失败，design D7）。</summary>
    void StopFileMonitor()
    {
        if (_fileMonitor is not { } monitor)
        {
            return;
        }
        // 不显式退订：Dispose 后 Tick 短路不再发事件；回调侧另有 sender 身份校验兜底
        monitor.Dispose();
        _fileMonitor = null;
    }

    /// <summary>
    /// 外部变更回调（design D3/D7）：代次与路径校验后一次性提示——确认走既有装载流程整份
    /// 重载，取消则本装载周期静默（监测已停止，不再提示）。
    /// </summary>
    void OnFileChangedExternally(object? sender, string path, FileChangeKind kind)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            // 旧监测回调丢弃（design D7）：监测器已换代或路径不匹配直接忽略
            if (!ReferenceEquals(sender, _fileMonitor) || path != _monitoredPath)
            {
                return;
            }
            StopFileMonitor();   // 提示产生即停（一次性）；删除 / 改名提示后同样不再轮询
            var confirmed = ConfirmFileChanged is { } confirm
                ? await confirm(path, kind == FileChangeKind.Missing)
                : true;
            if (!confirmed || path != _monitoredPath || CaptureActive)
            {
                return;   // 取消静默；文档已切换或已开始采集不重载
            }
            // 外部变更整份重载保留 entry 选择（压缩 change D3 / spec「重载保留 entry」）：
            // entry 不复存在按装载失败呈现（core 同步或终态明确拒收）
            await LoadFileAsync(path, entry: _openedEntry);
        });
    }

    /// <summary>窗口关闭：取消自动生效并停止文件监测（文档生命周期收尾）。</summary>
    public void OnWindowClosed()
    {
        CancelAutoApply();
        StopFileMonitor();
    }

    /// <summary>测试 seam：当前文件监测器（监测生命周期断言）。</summary>
    internal FileChangeMonitor? FileMonitorForTest => _fileMonitor;

    internal void StartFileMonitorIfLocalForTest(string path) =>
        StartFileMonitorForLocalDocument(path);

    /// <summary>测试 seam：当前被监测路径（监测生命周期断言）。</summary>
    internal string? MonitoredPathForTest => _monitoredPath;

    /// <summary>测试 seam：直接投递外部变更回调（模拟监测器触发，不经真实文件事件）。</summary>
    internal void RaiseFileChangedForTest(FileChangeMonitor? sender, string path, FileChangeKind kind) =>
        OnFileChangedExternally(sender, path, kind);

    void ResetForCapture()
    {
        CancelAutoApply();
        var old = _source;
        _source = null;
        if (old is not null)
        {
            _ = Task.Run(() => old.Dispose());
        }
        _captureFilePath = null;
        _filter.LiveMode = false;
        ResetForLoad();
        // 采集源恒为 logcat 格式：回到采集视图即恢复 logcat 列集与过滤维度（spec 列集随源格式）
        _decodeWarnings = [];
        ApplyColumnSet(new LogcoreDescriptor());
    }

    void AttachCaptureView(CaptureController controller)
    {
        var session = controller.Session;
        if (session is null)
        {
            SetCaptureState(CaptureState.Idle);
            SetStatus("Status.CaptureSessionUnavailable");
            return;
        }
        var live = new LivePageProvider(session, controller.Rows);
        _liveProvider = live;
        _fullView = live;
        TotalRows = controller.Rows;
        ViewRowCount = controller.Rows;
        Provider = live;
        SetMarks(session.Source is { } source ? CreateMarkController(source) : null);
        FollowEnabled = true;
        _filter.LiveMode = false;   // 采集开始已清空过滤；后续套用时再置位
        SetCaptureState(CaptureState.Capturing);
        SetChannel("AdbCapture");
        SetStatus("Status.CaptureRunning", SelectedDevice?.Display ?? "", controller.Rows);
        // 采集视图就绪后按 logcat 快照恢复过滤（本 change D3/D4）：不隐式清除既有条件
        _filterRestore = RestoreFilterForFormatAsync(_sourceFormat);
    }

    void OnCaptureChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var controller = _capture;
            if (controller is null)
            {
                return;
            }
            if (_captureState == CaptureState.Capturing)
            {
                var rows = controller.Rows;
                _liveProvider?.UpdateTotalRows(rows);
                TotalRows = rows;
                if (_filter.IsActive)
                {
                    var counts = controller.FilterCounts;
                    _filter.UpdateLiveCounts(counts.MatchedTotalRows, counts.DocTotalRows);
                    if (_markedOverlay is { } overlay)
                    {
                        // 增量只复检新增水位之后的标记行（本 change D5），命中数取交集大小
                        overlay.RefreshAppended();
                        RefreshMarkedOverlay();
                    }
                    else
                    {
                        // 命中视图行数取命中数，不用文档行数覆盖
                        ViewRowCount = _filter.View?.TotalRows ?? 0;
                        if (FollowEnabled && counts.MatchedRows > 0)
                        {
                            ScrollRequested?.Invoke((long)ViewRowCount - 1, 0);
                        }
                    }
                }
                else
                {
                    ViewRowCount = rows;
                }
                SetStatus("Status.CaptureRunning", SelectedDevice?.Display ?? "", rows);
            }
            SetCaptureState(controller.State);
        });
    }

    void OnCaptureStreamEnded()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_capture is null)
            {
                return;
            }
            _captureDeviceLost = true;
            _ = StopCaptureAsync();   // 掉线 / 取流结束：自动走停止收尾
        });
    }

    void FinishStopPromoted(CaptureController controller, CaptureStopOutcome outcome)
    {
        _filter.LiveMode = false;   // 提升后改条件走文件查询路径
        ReleaseMarkedOverlay();     // 提升后不再是采集视图，叠加求交随之释放（本 change D5）
        var source = controller.TakePromotedSource();
        if (source is null)
        {
            // 替身会话或取句柄失败：保留采集视图，状态仍记为已提升
            SetCaptureState(CaptureState.Promoted);
            SetStatus(_captureDeviceLost ? "Status.CaptureDeviceLostPromoted" : "Status.CapturePromoted",
                SelectedDevice?.Display ?? "", outcome.Rows);
            return;
        }
        _source = source;
        _captureFilePath = outcome.CapturePath;
        _openedFilePath = null;
        _captureDeviceLost = false;
        // 提升后成为文件源：行号口径改取提升后文档（采集文件中无空行 / 横幅行时数值不变）
        ApplyPromotedLineNumbering(source);
        _liveProvider?.UpdateTotalRows(outcome.Rows);
        TotalRows = outcome.Rows;
        ViewRowCount = outcome.Rows;
        SetMarks(CreateMarkController(source));
        UnhookCapture(controller);
        controller.Dispose();
        _capture = null;
        SetCaptureState(CaptureState.Promoted);
        SetStatus("Status.CapturePromoted", SelectedDevice?.Display ?? "", outcome.Rows);
    }

    /// <summary>
    /// 提升为文件源后的行号口径（design §2.7）：取提升后文档描述；描述不可读时保守回退
    /// 文档行号，不影响已提升内容的可用性。
    /// </summary>
    void ApplyPromotedLineNumbering(LogcoreSource source)
    {
        try
        {
            LineNumbering = source.GetDescriptor().LineNumbering;
        }
        catch (Exception e)
        {
            StartupLog.Write("WARN", $"提升后行号口径读取失败，按文档行号呈现：{e.Message}");
            LineNumbering = LogcoreLineNumbering.Document;
        }
    }

    void FinishStopEmpty(CaptureController controller)
    {
        ResetCaptureDocument(controller);
        SetStatus("Status.CaptureEmpty");
    }

    /// <summary>
    /// 失败且没有可恢复的采集文件（典型为启动受理失败）：关闭句柄回到未打开，
    /// 提示本地化引导语 + 引擎原始原因；不复制不存在的文件、不保留伪视图。
    /// </summary>
    void FinishStopAborted(CaptureController controller, CaptureStopOutcome outcome)
    {
        var detail = EngineDetail(outcome.Error);
        StartupLog.Write("ERROR", $"采集失败且无已落盘内容：{detail}", outcome.Error);
        ResetCaptureDocument(controller);
        if (detail.Length > 0)
        {
            SetStatus("Status.CaptureFailedNoContent", detail);
        }
        else
        {
            SetStatus("Status.CaptureFailedGeneric");
        }
    }

    /// <summary>关闭采集源并清除采集视图（零行停止、失败无内容、失败重试前共用）。</summary>
    void ResetCaptureDocument(CaptureController controller)
    {
        _filter.LiveMode = false;
        ReleaseMarkedOverlay();
        _filter.Reset();   // 源关闭：过滤与命中视图一并清除
        UnhookCapture(controller);
        controller.Dispose();
        _capture = null;
        _captureFilePath = null;
        _liveProvider = null;
        _fullView = null;
        Provider = null;
        TotalRows = 0;
        ViewRowCount = 0;
        SetMarks(null);
        SetCaptureState(CaptureState.Idle);
    }

    /// <summary>失败原因：仅引擎失败带原始原因（错误码 + path/osError）；其余异常走通用文案。</summary>
    static string EngineDetail(Exception? error) =>
        error is CaptureEngineFailureException failure ? failure.Detail : "";

    async Task FinishStopFailedAsync(CaptureController controller, CaptureStopOutcome outcome)
    {
        var capturePath = outcome.CapturePath;
        if (string.IsNullOrWhiteSpace(capturePath) || !File.Exists(capturePath))
        {
            // 采集文件不存在（受理阶段就失败）：无可复制内容，不得报「无法复制」的文件错误
            FinishStopAborted(controller, outcome);
            return;
        }
        // 失败态保留源路径：用户仍可「另存为」落盘，或「重试恢复」再复制一次
        _captureFilePath = capturePath;
        Raise(nameof(CanSaveAs));
        Raise(nameof(CaptureCanRetry));
        string? copy = null;
        try
        {
            copy = await Task.Run(() => CaptureFallback.CopyToTemp(capturePath, AppStorage.Roots.TempDir));
            var loaded = await LogFileLoader.LoadAsync(
                copy, AppStorage.Roots, onLoaded: null, CancellationToken.None);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _filter.LiveMode = false;
                ReleaseMarkedOverlay();
                _filter.Reset();   // 落盘失败兜底：清空过滤与命中视图，不重放旧条件
                _fallbackCopyPath = copy;
                _source = loaded.Source;
                _captureFilePath = null;
                _openedFilePath = copy;   // 兜底副本作为当前文档，另存为仍可用
                var provider = new LogPageProvider(loaded.Source, loaded.Rows);
                _fullView = provider;
                _liveProvider = null;
                TotalRows = loaded.Rows;
                ViewRowCount = loaded.Rows;
                Provider = provider;
                SetMarks(CreateMarkController(loaded.Source));
                UnhookCapture(controller);
                controller.Dispose();
                _capture = null;
                SetCaptureState(CaptureState.Failed);
                SetChannel("AdbCapture");
                SetStatus("Status.CaptureRecovered");
                // 兜底副本作为文件视图：按 logcat 快照重新判定副本（本 change D7，不重放旧命中对象）
                _filterRestore = RestoreFilterForFormatAsync(_sourceFormat);
            });
        }
        catch (Exception error)
        {
            CaptureFallback.DeleteCopy(copy);
            StartupLog.Write("ERROR", $"采集失败兜底复制失败：path={capturePath}，{error.Message}", error);
            SetCaptureState(CaptureState.Failed);
            SetStatus("Status.CaptureFallbackFailed", error.Message);
        }
    }

    void UnhookCapture(CaptureController controller)
    {
        controller.Changed -= OnCaptureChanged;
        controller.StreamEnded -= OnCaptureStreamEnded;
    }

    void SetCaptureState(CaptureState state)
    {
        if (_captureState == state)
        {
            return;
        }
        _captureState = state;
        if (state == CaptureState.Promoted && FollowEnabled)
        {
            FollowEnabled = false;   // 提升为文件视图：无跟随语义，「跟随」开关复位（spec 提升后跟随开关复位）
        }
        Raise(nameof(CaptureState));
        Raise(nameof(CaptureActive));
        Raise(nameof(IsCapturing));
        Raise(nameof(DeviceSelectionEnabled));
        Raise(nameof(CanStartCapture));
        Raise(nameof(CanStopCapture));
        Raise(nameof(CanClearLog));
        Raise(nameof(StatsEnabled));
        Raise(nameof(CanSaveAs));
        Raise(nameof(OpenEnabled));
        Raise(nameof(OpenWithEncodingEnabled));
        Raise(nameof(MarksEnabled));
        Raise(nameof(MarkedOnlyEnabled));
        Raise(nameof(CaptureCanRetry));
        Raise(nameof(CanReloadFile));
    }


    public async Task<FilterAction> ApplyFilterAsync(long anchorDocRow, long rowOffset = 0, bool hasSelection = false)
    {
        if (_captureState is CaptureState.Starting or CaptureState.Stopping)
        {
            return FilterAction.Unchanged;   // 启动中与停止收尾不接受过滤切换
        }
        _pendingAutoApply?.Dispose();
        _pendingAutoApply = null;
        var live = _captureState == CaptureState.Capturing;
        _filter.LiveMode = live;
        if (live)
        {
            // 叠加引用的是旧命中集：切换条件前先释放，避免沿用已退役结果集（本 change D5）
            ReleaseMarkedOverlay();
            // 跟随态过滤生效跳到命中视图末尾；暂停态沿用调用方给的锚点。
            // 跟随与选择互斥（spec 采集态）：跟随态选择集合为空，防御性复位入参。
            if (FollowEnabled)
            {
                anchorDocRow = (long)TotalRows;
                rowOffset = 0;
                hasSelection = false;
            }
            // 释放旧查询前排空残留事件，避免旧条件计数污染新结果集
            _capture?.DrainEvents();
        }
        var action = await _filter.ApplyAsync(anchorDocRow, TotalRows, rowOffset, hasSelection);
        if (action == FilterAction.Applied)
        {
            PersistFilterSnapshot();   // 成功生效：按该源格式记录条件（本 change D2）
            // 采集期「仅看标记」由宿主叠加（本 change D5）：引擎命中集作底表，视图取标记交集
            RebuildMarkedOverlayIfNeeded(live);
            if (live)
            {
                // 命中视图已用新查询开启命中数建立（opened.Hits），此处不再用 FilterCounts 覆盖；
                // 旧条件的残留计数已在切过滤前由 DrainEvents 复位（design D6）
                _followTailOnce = FollowEnabled;
            }
            else
            {
                SetStatus("");
            }
        }
        else if (action == FilterAction.Cleared)
        {
            ClearFilterSnapshot();   // 清空全部条件后生效：该格式快照一并清空（本 change D2/D8）
            ReleaseMarkedOverlay();
            RestoreStatusAfterClear();
        }
        if (action != FilterAction.Busy)
        {
            _autoApplyDirty = false;
        }
        return action;
    }

    bool _followTailOnce;

    /// <summary>挂起自动生效（输入法组合 / 级别面板展开）；恢复时若期间有变更则重新计时。</summary>
    public bool AutoApplySuspended
    {
        get => _autoApplySuspended;
        set
        {
            if (_autoApplySuspended == value)
            {
                return;
            }
            _autoApplySuspended = value;
            if (value)
            {
                _autoApplyWhileSuspended |= _pendingAutoApply is not null;
                _pendingAutoApply?.Dispose();
                _pendingAutoApply = null;
            }
            else if (_autoApplyWhileSuspended)
            {
                _autoApplyWhileSuspended = false;
                ScheduleAutoApply();
            }
        }
    }

    /// <summary>取消尚未到点的自动生效（显式提交 / 装载 / 面板展开 / 窗口关闭）。</summary>
    public void CancelAutoApply()
    {
        _pendingAutoApply?.Dispose();
        _pendingAutoApply = null;
        _autoApplyDirty = false;
        _autoApplyWhileSuspended = false;
    }

    void ScheduleAutoApply()
    {
        if (_scheduleAutoApply is null || !HasRows)
        {
            return;
        }
        if (_autoApplySuspended)
        {
            _autoApplyWhileSuspended = true;
            return;
        }
        _pendingAutoApply?.Dispose();
        _pendingAutoApply = _scheduleAutoApply(
            TimeSpan.FromMilliseconds(AutoApplyDelayMilliseconds), OnAutoApplyDue);   // 采集期 1 s / 文件视图 300 ms
    }

    void OnAutoApplyDue()
    {
        _pendingAutoApply = null;
        if (_autoApplySuspended)
        {
            _autoApplyWhileSuspended = true;
            return;
        }
        if (_filter.IsFiltering)
        {
            _autoApplyDirty = true;
            return;
        }
        _autoApplyDirty = false;
        AutoApplyDue?.Invoke();
    }

    /// <summary>Esc / 清除控件：恢复全量视图，返回结果供窗口交回焦点。</summary>
    public FilterAction ClearFilter(long? visibleFirstDocRow, long rowOffset = 0, bool hasSelection = false)
    {
        CancelAutoApply();
        if (_captureState == CaptureState.Capturing && FollowEnabled)
        {
            // 采集中跟随态清除过滤贴底；跟随与选择互斥，选中行恢复口径不适用
            visibleFirstDocRow = (long)TotalRows - 1;
            rowOffset = 0;
            hasSelection = false;
        }
        var action = _filter.Clear(visibleFirstDocRow, rowOffset, hasSelection);
        if (action == FilterAction.Cleared)
        {
            ClearFilterSnapshot();   // 显式清除：该格式快照一并清空（spec 清除过滤后不再恢复）
            ReleaseMarkedOverlay();
            RestoreStatusAfterClear();
        }
        return action;
    }

    /// <summary>
    /// 采集期「仅看标记」叠加的建立 / 释放（本 change D5）：引擎命中集作底表，
    /// 视图取「标记行 ∩ 命中集」；关闭开关或非采集视图时释放叠加回到引擎命中视图。
    /// </summary>
    void RebuildMarkedOverlayIfNeeded(bool live)
    {
        var hadOverlay = _markedOverlay is not null;
        ReleaseMarkedOverlay();
        if (!live || !_filter.MarkedOnly || _marks is null || _filter.View is not FilterPageProvider hits)
        {
            if (hadOverlay)
            {
                // 释放叠加后回到引擎命中视图（全量视图在无命中时兜底）
                var fallback = _filter.View ?? _fullView;
                if (!ReferenceEquals(Provider, fallback))
                {
                    Provider = fallback;
                }
                ViewRowCount = _filter.IsActive ? _filter.View?.TotalRows ?? 0 : TotalRows;
            }
            return;
        }
        var overlay = new MarkedIntersectionView(hits, _marks);
        _markedOverlay = overlay;
        Provider = overlay;
        ViewRowCount = overlay.TotalRows;
        if (FollowEnabled && overlay.TotalRows > 0)
        {
            ScrollRequested?.Invoke((long)overlay.TotalRows - 1, 0);
        }
    }

    void ReleaseMarkedOverlay()
    {
        var overlay = _markedOverlay;
        _markedOverlay = null;
        overlay?.Dispose();
    }

    /// <summary>交集变化后刷新呈现供给与计数（本 change D5）：跟随态贴到末条交集命中。</summary>
    void RefreshMarkedOverlay()
    {
        if (_markedOverlay is not { } overlay)
        {
            return;
        }
        Provider = overlay;
        ViewRowCount = overlay.TotalRows;
        Raise(nameof(CounterText));
        if (FollowEnabled && overlay.TotalRows > 0)
        {
            ScrollRequested?.Invoke((long)overlay.TotalRows - 1, 0);
        }
    }

    /// <summary>
    /// 记录当前源格式的过滤快照（本 change D2）：只写成功生效过的条件与开关；
    /// 未挂源（无文档 / 无采集会话）时不记录，避免脱附视图写入跨文档的设置。
    /// </summary>
    void PersistFilterSnapshot()
    {
        if (_source is null && _capture is null)
        {
            return;
        }
        AppStorage.Current?.SetFilterState(_sourceFormat, _filter.CaptureSnapshot());
        DirWorkspaceStateChanged?.Invoke();
    }

    /// <summary>清空当前源格式的过滤快照（显式清除过滤时调用）。</summary>
    void ClearFilterSnapshot()
    {
        if (_source is null && _capture is null)
        {
            return;
        }
        AppStorage.Current?.SetFilterState(_sourceFormat, null);
        DirWorkspaceStateChanged?.Invoke();
    }

    /// <summary>目录工作区状态变更信号（dir-timeline 4.1）：过滤生效 / 清除后触发，宿主即时落盘当前文档状态。</summary>
    public event Action? DirWorkspaceStateChanged;

    /// <summary>捕获当前过滤快照（dir-timeline 4.1）：无有效条件返回 null（不落键）。</summary>
    public FilterSnapshotSettings? CaptureDirWorkspaceSnapshot() =>
        _filter.CaptureSnapshot() is { IsEmpty: false } snapshot ? snapshot : null;

    /// <summary>恢复目录工作区的过滤快照（dir-timeline 4.3）：写回输入并走既有生效链路；null 不动。</summary>
    public async Task RestoreDirWorkspaceSnapshotAsync(FilterSnapshotSettings? snapshot)
    {
        if (snapshot is not { IsEmpty: false } value)
        {
            return;
        }
        _filter.LoadSnapshot(value);
        RaiseFilterInputs();
        await ApplyFilterAsync(0);
    }

    /// <summary>
    /// 时间 → 行定位（dir-timeline 5.1）：全量视图按源取页换算首个 ≥ 时刻的文档行；
    /// 无文档 / 无行 / 时刻不可解析返回 null（调用方仅打开不跳转）。
    /// </summary>
    public long? LocateDocRowForTime(string time) =>
        _source is IPageFetcher fetcher && TotalRows > 0 && !IsFilterActive
            ? DirTimeLocator.LocateRow(fetcher, (long)TotalRows, time)
            : null;

    /// <summary>
    /// 按目标源格式恢复过滤快照（本 change D3/D4）：调用时列集与视图须已就绪
    /// （文件装载完成 / 采集视图就绪 / 兜底副本就绪），写回输入与开关后走既有生效链路，
    /// 复用维度裁剪与空条件回落；无快照时保持全量视图。
    /// </summary>
    async Task RestoreFilterForFormatAsync(string format)
    {
        if (AppStorage.Current?.FilterStateFor(format) is not { IsEmpty: false } snapshot)
        {
            return;
        }
        _filter.LoadSnapshot(snapshot);
        RaiseFilterInputs();
        await ApplyFilterAsync(0);
    }

    /// <summary>「仅看标记」开关切换后立即按当前锚点重建视图（查询进行中忽略）。</summary>
    public async Task<FilterAction> SetMarkedOnlyAsync(bool value, long anchorDocRow, long rowOffset = 0, bool hasSelection = false)
    {
        if (_filter.IsFiltering)
        {
            return FilterAction.Busy;
        }
        CancelAutoApply();
        MarkedOnly = value;
        return await ApplyFilterAsync(anchorDocRow, rowOffset, hasSelection);
    }

    /// <summary>取走选择收敛目标（design D4）：窗口在供给替换时消费，决定收敛或清空。</summary>
    public long? ConsumeSelectionTarget() => _filter.ConsumeSelectionTarget();

    /// <summary>
    /// 行右键过滤动作（design D5）：门控不满足时不改写条件；改写只写条件文本与排除开关，
    /// 生效沿用既有防抖自动生效链路（不强制立即查询），条件等值时由等价判定吸收。
    /// </summary>
    public void ApplyRowMenuFilter(RowMenuFilterDimension dimension, string value)
    {
        if (!TextFilterEnabled)
        {
            return;
        }
        var next = new RowMenuFilterState(TagText, TagOptions, PidText, PidExclude, TidText, TidExclude)
            .Replace(dimension, value);
        // 未涉及维度写回等值：属性 setter 提前返回，不重复调度自动生效
        TagText = next.TagText;
        TagOptions = next.TagOptions;
        PidText = next.PidText;
        PidExclude = next.PidExclude;
        TidText = next.TidText;
        TidExclude = next.TidExclude;
    }

    /// <summary>切换目标行标记：返回切换后状态；无文档或失败返回 null 并落状态栏。</summary>
    public bool? ToggleMark(long docRow)
    {
        if (_marks is not { } marks || !HasRows)
        {
            return null;
        }
        try
        {
            var marked = marks.Toggle(docRow);
            SetStatus(marked ? "Mark.Marked" : "Mark.Unmarked", docRow + 1);
            return marked;
        }
        catch (Exception)
        {
            SetStatus("Mark.Failed");
            return null;
        }
    }

    /// <summary>
    /// 源级标记导航：返回目标源文件行号；过滤视图、无结果或失败时落状态栏并返回 null。
    /// </summary>
    public long? NavigateMark(bool forward, long anchor)
    {
        if (_filter.IsActive)
        {
            SetStatus("Mark.NavDisabledInFilter");
            return null;
        }
        if (_marks is not { } marks || !HasRows)
        {
            return null;
        }
        long target;
        try
        {
            target = forward ? marks.TryNext(anchor) : marks.TryPrev(anchor);
        }
        catch (Exception)
        {
            SetStatus("Mark.Failed");
            return null;
        }
        if (target < 0)
        {
            SetStatus(forward ? "Mark.NoNext" : "Mark.NoPrev");
            return null;
        }
        return target;
    }

    /// <summary>目标行数据未就绪（无法确定源文件行号）：提示且不改标记。</summary>
    public void ShowMarkTargetNotReady() => SetStatus("Mark.TargetNotReady");

    /// <summary>过滤视图中标记导航不可用：提示原因。</summary>
    public void ShowMarkNavDisabledInFilter() => SetStatus("Mark.NavDisabledInFilter");

    /// <summary>统计弹窗提示：目标行不在当前结果集（spec statistics-panel 定位）。</summary>
    public void ShowStatsTargetNotInScope() => SetStatus("Stats.TargetNotInScope");

    /// <summary>
    /// 崩溃条目定位的目标视图行（spec statistics-panel 条目定位）：全量视图行号即文档行号；
    /// 过滤视图经查询把文档行解析为最近命中行；无法定位（无文档 / 越界 / 空结果集）返回 null。
    /// </summary>
    internal long? ResolveCrashTarget(long docRow)
    {
        if (!HasRows || Provider is null)
        {
            return null;
        }
        if (Provider is FilterPageProvider filtered)
        {
            return filtered.ResolveDocRow(docRow);
        }
        return docRow >= 0 && (ulong)docRow < ViewRowCount ? docRow : null;
    }

    /// <summary>
    /// 创建统计弹窗视图模型（窗口惰性调用一次）：复用注入的查询开启路径（生产路径返回
    /// LogcoreQuery，同时实现 IQueryStatsSource），口径取当前生效条件载荷，失败落状态栏。
    /// </summary>
    internal StatsPanelViewModel CreateStatsPanelViewModel()
    {
        var openStats = new Func<string, IQueryStatsSource>(json =>
        {
            var query = (_openQueryForStats ?? OpenQueryFromSource)(json);
            return query is IQueryStatsSource stats
                ? stats
                : throw new QueryHandleUnsupportedException();
        });
        return new StatsPanelViewModel(
            _loc,
            new StatsQueryService(openStats),
            () => StatsScopePayload,
            (key, args) => SetStatus(key, args));
    }

    /// <summary>命中视图首行未缓存时，套用锚点的回退值。</summary>
    public long LastAppliedAnchorDocRow => _filter.AppliedAnchorDocRow;

    /// <summary>测试 seam：过滤状态机（不经文件装载即可驱动）。</summary>
    internal FilterController Filter => _filter;

    /// <summary>测试 seam：按目标格式执行过滤快照恢复（真实路径由装载 / 采集就绪 / 兜底触发）。</summary>
    internal Task RestoreFilterForFormatForTest(string format) => RestoreFilterForFormatAsync(format);

    /// <summary>测试 seam：等待最近一次恢复任务收口。</summary>
    internal Task FilterRestoreTaskForTest => _filterRestore ?? Task.CompletedTask;

    /// <summary>测试 seam：直接切换采集状态（可用性断言）。</summary>
    internal void SetCaptureStateForTest(CaptureState state) => SetCaptureState(state);

    /// <summary>状态栏编码段测试接缝：直设回执线格式值与装载完成态（design D7）。</summary>
    internal void SetDescriptorEncodingForTest(string? wire) => _descriptorEncoding = wire;

    /// <summary>测试 seam：直接落定行号口径（模拟提升为文件源后的描述读取结果）。</summary>
    internal void SetLineNumberingForTest(LogcoreLineNumbering numbering) => LineNumbering = numbering;

    internal void SetDescriptorChannelForTest(string? channel) => SetChannel(channel);

    /// <summary>测试 seam：设置状态栏消息键（模拟采集启动 / 刷新设定的消息，静默回落恢复断言）。</summary>
    internal void SetStatusForTest(string key, params object[] args) => SetStatus(key, args);

    /// <summary>测试 seam：注入采集控制器（丢弃 / 停流失败分支）。</summary>
    internal void SetCaptureControllerForTest(CaptureController controller)
    {
        _capture = controller;
        controller.Changed += OnCaptureChanged;
        controller.StreamEnded += OnCaptureStreamEnded;
    }

    /// <summary>测试 seam：当前采集文件路径（另存为 / 兜底断言）。</summary>
    internal string? CaptureFilePathForTest => _captureFilePath;

    /// <summary>测试 seam：设置文档来源路径（另存为可用性断言）。</summary>
    internal void SetPathsForTest(string? capturePath, string? openedPath)
    {
        _captureFilePath = capturePath;
        _openedFilePath = openedPath;
        Raise(nameof(CanSaveAs));
    }

    /// <summary>测试 seam：直接挂载一个已装载文档的视图与可选的标记源（真实装载流程走 core）。</summary>
    internal void AttachDocumentForTest(IViewRowSource fullView, ulong rows, IMarkStore? marks = null)
    {
        _filter.Reset();
        _fullView = fullView;
        TotalRows = rows;
        ViewRowCount = rows;
        Provider = fullView;
        SetMarks(marks is null ? null : new MarkController(marks));
        SetStatus("Status.Loaded", rows);
        // 与真实装载完成同口径：新文档口径就绪，弹窗打开时按新文件全量刷新
        _statsLastFilterActive = _filter.IsActive;
        RaiseStatsScopeVersion();
    }

    /// <summary>
    /// 装载开始（也是测试 seam）：清空视图与标记源，避免旧文件的标记泄漏到新文件。
    /// </summary>
    /// <summary>统计口径版本递增并通知（弹窗在打开状态时据此刷新）。</summary>
    void RaiseStatsScopeVersion()
    {
        StatsScopeVersion++;
        Raise(nameof(StatsScopeVersion));
    }

    internal void ResetForLoad()
    {
        StopFileMonitor();
        CancelAutoApply();
        CaptureFallback.DeleteCopy(_fallbackCopyPath);
        _fallbackCopyPath = null;
        _captureFilePath = null;
        _openedFilePath = null;
        _openedEntry = null;
        _descriptorEncoding = null;
        // 未打开文档：行号口径回到文档行号（换算恒等）
        LineNumbering = LogcoreLineNumbering.Document;
        SetChannel(null);
        _proxyLoad = false;
        _liveProvider = null;
        SetCaptureState(CaptureState.Idle);
        var retired = _fullView as IDisposable;
        _fullView = null;
        if (retired is not null)
        {
            _ = Task.Run(retired.Dispose);
        }
        ReleaseMarkedOverlay();
        _filter.Reset();
        Provider = null;
        ViewRowCount = 0;
        TotalRows = 0;
        SetMarks(null);
    }

    static MarkController? CreateMarkController(IMarkStore store)
    {
        try
        {
            return new MarkController(store);
        }
        catch (Exception)
        {
            // 标记能力降级不阻断查看（spec 标记的持久化与生命周期）
            return null;
        }
    }

    void SetMarks(MarkController? marks)
    {
        if (ReferenceEquals(_marks, marks))
        {
            return;
        }
        if (_marks is not null)
        {
            _marks.Changed -= OnMarksChanged;
        }
        _marks = marks;
        if (_marks is not null)
        {
            _marks.Changed += OnMarksChanged;
        }
        Raise(nameof(MarkView));
        Raise(nameof(MarkCount));
        Raise(nameof(MarkedOnlyText));
        Raise(nameof(MarkedOnlyCheckText));
        Raise(nameof(MarksEnabled));
    }

    void OnMarksChanged()
    {
        Raise(nameof(MarkCount));
        Raise(nameof(MarkedOnlyText));
        Raise(nameof(MarkedOnlyCheckText));
        Raise(nameof(MarksEnabled));
        Raise(nameof(CanClearMarks));
        // 打标 / 取消即时反映到交集视图（本 change D5）：无需重新判定关键词
        if (_markedOverlay is { } overlay && _captureState == CaptureState.Capturing)
        {
            overlay.Refresh();
            RefreshMarkedOverlay();
        }
    }

    async Task SetErrorAsync(string key, params object?[] args)
    {
        await Dispatcher.UIThread.InvokeAsync(() => SetStatus(key, args));
    }

    /// <summary>
    /// 装载失败已知码 → 本地化键（design D3/D8）；未登记码回退通用键（状态栏不呈现码名）。
    /// 代理五类失败各自单列（未连接 / 拉起失败 / 拉起超时 / 连接中断 / 协议不符，design D8）；
    /// DLT 解码失败在调用点单独处理，不进此表。
    /// </summary>
    internal static string LoadFailureStatusKey(int code) => code switch
    {
        LogcoreErrorCodes.NotFound => "Error.Load.NotFound",
        LogcoreErrorCodes.UnsupportedFormat => "Error.Load.UnsupportedFormat",
        LogcoreErrorCodes.IoError => "Error.Load.IoError",
        LogcoreErrorCodes.EntryNotSelected => "Error.Load.EntryNotSelected",
        LogcoreErrorCodes.EntryNotFound => "Error.Load.EntryNotFound",
        LogcoreErrorCodes.EntryUnsupported => "Error.Load.EntryUnsupported",
        LogcoreErrorCodes.ProxyNotConnected => "Error.Load.ProxyNotConnected",
        LogcoreErrorCodes.ProxyLaunchFailed => "Error.Load.ProxyLaunchFailed",
        LogcoreErrorCodes.ProxyLaunchTimeout => "Error.Load.ProxyLaunchTimeout",
        LogcoreErrorCodes.ProxyDisconnect => "Error.Load.ProxyDisconnect",
        LogcoreErrorCodes.ProxyProtocolMismatch => "Error.Load.ProxyProtocolMismatch",
        _ => "Error.LoadFailed",
    };

    /// <summary>代理类失败码（用于诊断留痕，不改变呈现）。</summary>
    internal static bool IsProxyFailureCode(int code) => code is
        LogcoreErrorCodes.ProxyNotConnected
        or LogcoreErrorCodes.ProxyLaunchFailed
        or LogcoreErrorCodes.ProxyLaunchTimeout
        or LogcoreErrorCodes.ProxyDisconnect
        or LogcoreErrorCodes.ProxyProtocolMismatch;

    /// <summary>
    /// 容器 entry 选择解析（压缩 change D3）：单 entry 容器免选择；多 entry 弹选择框；
    /// 流式列举型（tar.gz）清单与时间范围都随扫描渐进。返回 null = 用户取消。
    /// </summary>
    /// <summary>entry 解析结果：Entry 为 null 且 Cancelled 为 false 表示无需选择（普通文件 / gzip）。</summary>
    private readonly record struct EntryResolution(string? Entry, bool Cancelled);

    async Task<EntryResolution> ResolveEntryAsync(LogcoreSource source, CancellationToken token)
    {
        var compressed = source.PlanInfo.Compressed;
        if (compressed is null || compressed.Kind == "Gzip")
        {
            // 无需选择：直接进入装载（gzip 无 entry 维度）
            return new EntryResolution(null, false);
        }
        if (compressed.Listing == "Directory" && compressed.Entries.Count == 1)
        {
            // 单 entry 容器免选择（压缩 D3）；核心侧同样会自动补全，双保险
            return new EntryResolution(compressed.Entries[0].Name, false);
        }
        var selector = _entrySelector;
        if (selector is null)
        {
            throw new LogcoreException(
                LogcoreErrorCodes.EntryNotSelected,
                new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal));
        }
        var chosen = await selector(source, compressed, token);
        return new EntryResolution(chosen, chosen is null);
    }

    /// <summary>
    /// 打开对话框日志过滤模式（压缩 change D6）：能力支持才追加压缩扩展名引导；
    /// 「所有文件」兜底恒在，旧引擎经它选择压缩文件按既有嗅探明确拒收。
    /// </summary>
    internal static string[] OpenFilterPatterns(CapabilitySupport compressedOpen) =>
        compressedOpen == CapabilitySupport.Supported
            ? ["*.log", "*.txt", "*.dlt", "*.gz", "*.zip", "*.tar.gz", "*.tgz", "*.7z"]
            : ["*.log", "*.txt", "*.dlt"];

    /// <summary>装载开始：递增代次、清空进度并回到通用加载文案（design D8/D9）。</summary>
    internal long BeginLoad(string path, bool proxy = false)
    {
        _generation++;
        _proxyLoad = proxy;
        SetStatus("Status.Loading", path);
        return _generation;
    }

    /// <summary>进度回调：只接受当前代次；阶段与百分比都未变化时不刷新（design D9）。</summary>
    internal void ApplyProgress(long generation, string path, LogcoreProgress snapshot)
    {
        if (generation != _generation)
        {
            return;
        }
        var view = LoadProgressView.From(snapshot, _proxyLoad);
        if (_progress == view && _progressPath == path)
        {
            return;
        }
        _progress = view;
        _progressPath = path;
        Raise(nameof(StatusText));
        RaiseExportGates(); // IsLoading 翻转（装载开始 / 进度）联动导出门控
    }

    void SetStatus(string key, params object?[] args)
    {
        _progress = null;
        _progressPath = null;
        _statusKey = key;
        _statusArgs = args;
        Raise(nameof(StatusText));
        RaiseExportGates(); // IsLoading / ExportActive 随终态文案翻转（装载完成、导出终态）
    }

    void RaiseExportGates()
    {
        Raise(nameof(IsLoading));
        Raise(nameof(ExportActive));
        Raise(nameof(CanExportMarked));
        Raise(nameof(CanExportSelection));
        Raise(nameof(CanExportResultSet));
        Raise(nameof(OpenEnabled));
        Raise(nameof(OpenWithEncodingEnabled));
        Raise(nameof(FilterEnabled));
        Raise(nameof(TextFilterEnabled));
        Raise(nameof(MarkedOnlyEnabled));
        Raise(nameof(StatsEnabled));
        Raise(nameof(CanReloadFile));
    }

    /// <summary>清除过滤后消息区回到装载完成信息（spec 清除过滤与恢复位置）。</summary>
    void RestoreLoadedStatus()
    {
        if (TotalRows > 0)
        {
            SetStatus("Status.Loaded", TotalRows);
        }
        else if (_fullView is not null)
        {
            SetStatus("Status.Empty");
        }
    }

    /// <summary>清除过滤后：采集态恢复采集状态，文件视图恢复装载完成信息。</summary>
    void RestoreStatusAfterClear()
    {
        if (_captureState == CaptureState.Capturing)
        {
            SetStatus("Status.CaptureRunning", SelectedDevice?.Display ?? "", TotalRows);
        }
        else
        {
            RestoreLoadedStatus();
        }
    }

    /// <summary>复制成功：状态栏「已复制 N 行」（选中记录数，当前区域千分位）。</summary>
    public void ShowCopied(long rows) => SetStatus("Status.Copied", rows);

    /// <summary>
    /// 某维度的过滤收藏（最近在前）：设置层只读视图。
    /// </summary>
    public IReadOnlyList<string> FavoritesFor(FavoriteDimension dimension) =>
        AppStorage.Settings.FavoritesFor(dimension);

    /// <summary>
    /// 收藏 / 取消收藏当前文本（spec 收藏与取消收藏）：空文本不可收藏，
    /// 反馈走状态栏并标明所属维度。
    /// </summary>
    public bool ToggleFavorite(FavoriteDimension dimension, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            SetStatus("Status.FavoriteEmpty");
            return false;
        }

        var added = AppStorage.Settings.ToggleFavorite(dimension, text);
        SetStatus(
            added ? "Status.FavoriteAdded" : "Status.FavoriteRemoved",
            FavoriteDimensionLabel(dimension),
            text.Trim());
        return added;
    }

    /// <summary>清空某维度的收藏（确认由调用方负责），反馈标明维度。</summary>
    public void ClearFavorites(FavoriteDimension dimension)
    {
        AppStorage.Settings.ClearFavorites(dimension);
        SetStatus("Status.FavoriteCleared", FavoriteDimensionLabel(dimension));
    }

    /// <summary>维度名（反馈与确认文案用）：复用既有列名文案。</summary>
    public string FavoriteDimensionLabel(FavoriteDimension dimension) => dimension switch
    {
        FavoriteDimension.Tag => _loc["column.tag"],
        FavoriteDimension.Message => _loc["column.message"],
        FavoriteDimension.Apid => _loc["column.apid"],
        _ => _loc["column.ctid"],
    };

    /// <summary>选区内有页取数失败：整体失败，不写剪贴板。</summary>
    public void ShowCopyFetchFailed() => SetStatus("Status.CopyFetchFailed");

    /// <summary>剪贴板写入失败：应用保持可用。</summary>
    public void ShowCopyClipboardFailed() => SetStatus("Status.CopyClipboardFailed");

    /// <summary>条件输入与开关的界面刷新：快照回填后立即呈现，不必等查询完成。</summary>
    void RaiseFilterInputs()
    {
        Raise(nameof(FilterText));
        Raise(nameof(PidText));
        Raise(nameof(TidText));
        Raise(nameof(TagText));
        Raise(nameof(MinuteText));
        Raise(nameof(EcuText));
        Raise(nameof(SessionText));
        Raise(nameof(McntText));
        Raise(nameof(NoarText));
        Raise(nameof(TypeText));
        Raise(nameof(SubtypeText));
        Raise(nameof(ApidText));
        Raise(nameof(CtidText));
        Raise(nameof(TimeFromText));
        Raise(nameof(TimeToText));
        Raise(nameof(CrashKinds));
        Raise(nameof(LevelMask));
        Raise(nameof(MarkedOnly));
    }

    void OnFilterChanged()
    {
        // 统计口径跟随已生效条件（design D3）：仅在生效 / 清除翻转时通知弹窗刷新，
        // 输入原文变化不触发（未生效的输入不是口径）。
        var filterActiveNow = _filter.IsActive;
        if (_statsLastFilterActive != filterActiveNow)
        {
            _statsLastFilterActive = filterActiveNow;
            RaiseStatsScopeVersion();
        }
        // 结果集未替换（同一供给对象）时不重复通知：采集期实时计数刷新不再触发
        // 窗口按 Provider 变化清空选择（spec 采集期实时刷新不清空行选择）
        var overlay = _markedOverlay;
        var nextProvider = (IViewRowSource?)overlay ?? _filter.View ?? _fullView;
        if (!ReferenceEquals(Provider, nextProvider))
        {
            Provider = nextProvider;
        }
        ViewRowCount = overlay is not null
            ? overlay.TotalRows
            : _filter.IsActive ? _filter.View?.TotalRows ?? 0 : TotalRows;
        RaiseFilterInputs();
        Raise(nameof(AppliedLevelMask));
        Raise(nameof(LevelSummary));
        Raise(nameof(FilterErrorField));
        Raise(nameof(FilterEnabled));
        Raise(nameof(TextFilterEnabled));
        Raise(nameof(MarkedOnlyText));
        Raise(nameof(IsFiltering));
        Raise(nameof(IsFilterActive));
        Raise(nameof(StatusText));
        Raise(nameof(CounterText));
        Raise(nameof(FilterErrorText));
        var filterRow = _filter.ConsumeScrollRow();
        var filterOffset = filterRow is null ? 0 : _filter.ConsumeScrollOffset();
        if (_followTailOnce)
        {
            _followTailOnce = false;
            filterRow = Math.Max(filterRow ?? 0, (long)ViewRowCount - 1);   // 过滤生效贴到命中末尾
            filterOffset = 0;
        }
        if (filterRow is { } row)
        {
            ScrollRequested?.Invoke(row, filterOffset);
        }
        if (!_filter.IsFiltering && _autoApplyDirty && HasRows)
        {
            _autoApplyDirty = false;
            AutoApplyDue?.Invoke();
        }
    }

    IQueryPageSource OpenQueryFromSource(string filterJson)
    {
        if (_source is { } source)
        {
            return source.OpenQuery(filterJson);
        }
        // 采集态：在同一采集句柄上开启实时查询（core 允许采集运行 / 排空 / 停止态开查询）
        if (_capture?.Session?.Source is { } captureSource)
        {
            return captureSource.OpenQuery(filterJson);
        }
        throw new SourceNotLoadedException();
    }

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>字节数展示（追逐态文案用）：按量级取 GB / MB / KB / B。</summary>
    static string FormatBytes(long bytes)
    {
        const double Kb = 1024d;
        const double Mb = Kb * 1024d;
        const double Gb = Mb * 1024d;
        if (bytes >= Gb) return (bytes / Gb).ToString("0.#") + " GB";
        if (bytes >= Mb) return (bytes / Mb).ToString("0.#") + " MB";
        if (bytes >= Kb) return (bytes / Kb).ToString("0.#") + " KB";
        return bytes + " B";
    }

    /// <summary>语言切换后重建状态栏与计数区文案（界面其余部分由绑定自动刷新）。</summary>
    public void RefreshStatusOnLanguageChanged()
    {
        Raise(nameof(StatusText));
        Raise(nameof(ChannelText));
        Raise(nameof(StorageNoticeText));
        Raise(nameof(CounterText));
        Raise(nameof(FilterErrorText));
        Raise(nameof(FilterErrorField));
        Raise(nameof(LevelSummary));
        Raise(nameof(MarkedOnlyText));
        Raise(nameof(MarkedOnlyCheckText));
    }
}
