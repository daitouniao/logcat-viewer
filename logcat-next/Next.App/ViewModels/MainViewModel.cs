using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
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

    /// <summary>文本条件自动生效的尾沿防抖（design D1）。</summary>
    internal const int AutoApplyDelayMilliseconds = 300;

    readonly Func<TimeSpan, Action, IDisposable>? _scheduleAutoApply;
    IDisposable? _pendingAutoApply;
    bool _autoApplyDirty;
    bool _autoApplySuspended;
    bool _autoApplyWhileSuspended;

    readonly Func<Task> _waitForMaintenance;

    /// <summary>
    /// 本地化服务可注入（design D10）；过滤查询开启可注入假实现（测试 seam），
    /// 缺省在已装载源上开启真实查询。防抖调度器同样可注入，缺省不排程（无窗口环境）。
    /// 生命周期服务可注入（测试用独立实例控制维护完成时点），缺省接生产单例。
    /// </summary>
    public MainViewModel(
        LocalizationService? localization = null,
        Func<string, IQueryPageSource>? openQuery = null,
        Func<TimeSpan, Action, IDisposable>? scheduleAutoApply = null,
        AppLifecycle? lifecycle = null)
    {
        _loc = localization ?? LocalizationService.Instance;
        _filter = new FilterController(_loc, openQuery ?? OpenQueryFromSource);
        _filter.Changed += OnFilterChanged;
        _scheduleAutoApply = scheduleAutoApply;
        var service = lifecycle ?? AppLifecycle.Current;
        _waitForMaintenance = service is null
            ? static () => Task.CompletedTask
            : service.WaitForMaintenanceAsync;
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

    /// <summary>文档记录行数（状态栏「共 N 行」；装载完成文案同源）。</summary>
    public ulong TotalRows
    {
        get => _totalRows;
        private set { _totalRows = value; Raise(); Raise(nameof(HasRows)); Raise(nameof(FilterEnabled)); Raise(nameof(TextFilterEnabled)); Raise(nameof(MarksEnabled)); }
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
            if (_filter.HasError && FilterErrorText is { } error)
            {
                return error;
            }
            if (_filter.IsFiltering)
            {
                return _loc["Status.Filtering"];
            }
            var text = _statusKey is null ? "" : _loc[_statusKey];
            try
            {
                return _statusArgs.Length == 0 ? text : string.Format(text, _statusArgs);
            }
            catch (FormatException)
            {
                return text;
            }
        }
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
                return string.Format(_loc["Filter.Counter"], _filter.HitCount, TotalRows, duration);
            }
            catch (FormatException)
            {
                return "";
            }
        }
    }

    /// <summary>过滤失败文案：已识别原因给具体说明，未识别错误码回退通用文案（design D8）。</summary>
    public string? FilterErrorText =>
        !_filter.HasError
            ? null
            : _filter.ErrorReasonKey is { } reason
                ? string.Format(_loc["Error.FilterFailedReason"], _loc[reason])
                : _loc["Error.FilterFailed"];

    public bool HasRows => TotalRows > 0;

    /// <summary>画布读取标记状态的读面；无文档 / 装载中 / 标记能力不可用为 null。</summary>
    public IMarkView? MarkView => _marks;

    /// <summary>当前源标记总数（「仅看标记」文案与标记计数）。</summary>
    public ulong MarkCount => _marks?.Count ?? 0;

    /// <summary>标记入口、导航与「仅看标记」开关的可用性。</summary>
    public bool MarksEnabled => HasRows && _marks is not null;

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

    /// <summary>级别入口与「仅看标记」的可用性：无文档、查询进行中或采集禁用时不可用。</summary>
    public bool FilterEnabled => HasRows && !_filter.IsFiltering;

    /// <summary>五个文本条件的可用性：查询进行中仍可编辑；无文档（及后续采集禁用）时不可用。</summary>
    public bool TextFilterEnabled => HasRows;

    public bool IsFiltering => _filter.IsFiltering;

    public bool IsFilterActive => _filter.IsActive;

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

    /// <summary>过滤套用 / 清除后的滚动目标（视图行号）；窗口据此移动滚动条。</summary>
    public event Action<long>? ScrollRequested;

    /// <summary>打开文件对话框 → 装载。窗口层提供 StorageProvider。</summary>
    public async Task OpenFileAsync(TopLevel topLevel)
    {
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = _loc["Menu.Open"],
            });
        if (files.Count == 0 || files[0].Path is not { } path)
        {
            return;
        }
        await LoadFileAsync(path.LocalPath);
    }

    /// <summary>装载流程：plan → commit → 轮询事件至 done；错误落在状态栏（spec 数据来源不可用）。</summary>
    public async Task LoadFileAsync(string path)
    {
        // 进入源获取前等待启动维护结束（design D4/D8）：已完成时不产生额外等待，未完成时不冻结界面
        await _waitForMaintenance();
        var cts = new CancellationTokenSource();
        long generation = 0;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _loadCts?.Cancel();
            _loadCts = cts;
            ResetForLoad();
            generation = BeginLoad(path);
        });

        var token = cts.Token;
        var progress = new Progress<LogcoreProgress>(p => ApplyProgress(generation, path, p));
        try
        {
            // 装载成功才回调记录最近文件（含 0 行文件）；失败 / 取消不记录（design D4）
            var outcome = await LogFileLoader.LoadAsync(
                path, AppStorage.Roots, AppStorage.Settings.AddRecentFile, token, progress);
            var old = _source;
            _source = outcome.Source;
            _ = Task.Run(() => old?.Dispose());

            var rows = outcome.Rows;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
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
            });
        }
        catch (OperationCanceledException)
        {
            // 被下一次装载顶替，静默
        }
        catch (LogcoreUnavailableException e)
        {
            await SetErrorAsync("Error.LogcoreMissing", e.Message);
        }
        catch (LogcoreException e)
        {
            // 文件原因的装载失败：移除该最近条目（design D9）；取消与组件不可用不移除
            AppStorage.Settings.RemoveRecentFiles([path]);
            await SetErrorAsync("Error.LoadFailed", e.CodeName, e.Message);
        }
        catch (Exception e)
        {
            AppStorage.Settings.RemoveRecentFiles([path]);
            await SetErrorAsync("Error.OpenFailed", e.Message);
        }
    }

    /// <summary>回车生效：返回套用 / 清除 / 无需变化 / 进行中，窗口据此决定焦点归属。</summary>
    public async Task<FilterAction> ApplyFilterAsync(long anchorDocRow)
    {
        _pendingAutoApply?.Dispose();
        _pendingAutoApply = null;
        var action = await _filter.ApplyAsync(anchorDocRow, TotalRows);
        if (action == FilterAction.Applied)
        {
            SetStatus("");
        }
        else if (action == FilterAction.Cleared)
        {
            RestoreLoadedStatus();
        }
        if (action != FilterAction.Busy)
        {
            _autoApplyDirty = false;
        }
        return action;
    }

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
            TimeSpan.FromMilliseconds(AutoApplyDelayMilliseconds), OnAutoApplyDue);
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
    public FilterAction ClearFilter(long? visibleFirstDocRow)
    {
        CancelAutoApply();
        var action = _filter.Clear(visibleFirstDocRow);
        if (action == FilterAction.Cleared)
        {
            RestoreLoadedStatus();
        }
        return action;
    }

    /// <summary>「仅看标记」开关切换后立即按当前锚点重建视图（查询进行中忽略）。</summary>
    public async Task<FilterAction> SetMarkedOnlyAsync(bool value, long anchorDocRow)
    {
        if (_filter.IsFiltering)
        {
            return FilterAction.Busy;
        }
        CancelAutoApply();
        MarkedOnly = value;
        return await ApplyFilterAsync(anchorDocRow);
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

    /// <summary>命中视图首行未缓存时，套用锚点的回退值。</summary>
    public long LastAppliedAnchorDocRow => _filter.AppliedAnchorDocRow;

    /// <summary>测试 seam：过滤状态机（不经文件装载即可驱动）。</summary>
    internal FilterController Filter => _filter;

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
    }

    /// <summary>
    /// 装载开始（也是测试 seam）：清空视图与标记源，避免旧文件的标记泄漏到新文件。
    /// </summary>
    internal void ResetForLoad()
    {
        CancelAutoApply();
        _fullView = null;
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
    }

    async Task SetErrorAsync(string key, params object?[] args)
    {
        await Dispatcher.UIThread.InvokeAsync(() => SetStatus(key, args));
    }

    /// <summary>装载开始：递增代次、清空进度并回到通用加载文案（design D8/D9）。</summary>
    internal long BeginLoad(string path)
    {
        _generation++;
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
        var view = LoadProgressView.From(snapshot);
        if (_progress == view && _progressPath == path)
        {
            return;
        }
        _progress = view;
        _progressPath = path;
        Raise(nameof(StatusText));
    }

    void SetStatus(string key, params object?[] args)
    {
        _progress = null;
        _progressPath = null;
        _statusKey = key;
        _statusArgs = args;
        Raise(nameof(StatusText));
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

    /// <summary>复制成功：状态栏「已复制 N 行」（选中记录数，当前区域千分位）。</summary>
    public void ShowCopied(long rows) => SetStatus("Status.Copied", rows);

    /// <summary>选区内有页取数失败：整体失败，不写剪贴板。</summary>
    public void ShowCopyFetchFailed() => SetStatus("Status.CopyFetchFailed");

    /// <summary>剪贴板写入失败：应用保持可用。</summary>
    public void ShowCopyClipboardFailed() => SetStatus("Status.CopyClipboardFailed");

    void OnFilterChanged()
    {
        Provider = _filter.View ?? _fullView;
        ViewRowCount = _filter.IsActive ? _filter.View?.TotalRows ?? 0 : TotalRows;
        Raise(nameof(FilterText));
        Raise(nameof(PidText));
        Raise(nameof(TidText));
        Raise(nameof(TagText));
        Raise(nameof(MinuteText));
        Raise(nameof(LevelMask));
        Raise(nameof(AppliedLevelMask));
        Raise(nameof(LevelSummary));
        Raise(nameof(FilterErrorField));
        Raise(nameof(FilterEnabled));
        Raise(nameof(TextFilterEnabled));
        Raise(nameof(MarkedOnly));
        Raise(nameof(MarkedOnlyText));
        Raise(nameof(IsFiltering));
        Raise(nameof(IsFilterActive));
        Raise(nameof(StatusText));
        Raise(nameof(CounterText));
        Raise(nameof(FilterErrorText));
        if (_filter.ConsumeScrollRow() is { } row)
        {
            ScrollRequested?.Invoke(row);
        }
        if (!_filter.IsFiltering && _autoApplyDirty && HasRows)
        {
            _autoApplyDirty = false;
            AutoApplyDue?.Invoke();
        }
    }

    IQueryPageSource OpenQueryFromSource(string filterJson) =>
        (_source ?? throw new InvalidOperationException("未装载日志源")).OpenQuery(filterJson);

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>语言切换后重建状态栏与计数区文案（界面其余部分由绑定自动刷新）。</summary>
    public void RefreshStatusOnLanguageChanged()
    {
        Raise(nameof(StatusText));
        Raise(nameof(CounterText));
        Raise(nameof(FilterErrorText));
        Raise(nameof(FilterErrorField));
        Raise(nameof(LevelSummary));
        Raise(nameof(MarkedOnlyText));
        Raise(nameof(MarkedOnlyCheckText));
    }
}
