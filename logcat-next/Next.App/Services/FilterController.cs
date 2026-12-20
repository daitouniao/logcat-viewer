using System.Diagnostics;
using Next.App.Localization;
using Next.App.Storage;
using Next.Interop;

namespace Next.App.Services;

/// <summary>过滤申请结果：套用 / 清除 / 无需变化 / 进行中。</summary>
public enum FilterAction
{
    Applied,
    Cleared,
    Unchanged,
    Busy,
}

/// <summary>
/// 过滤状态机（design D6/D8/D9/D11）：关键词归一化、后台开启查询、命中视图替换、
/// 计数与耗时、失败保持原视图、代次守卫。视图滚动由调用方按 <see cref="ConsumeScrollRow"/> 执行。
/// 所有公开成员在 UI 线程调用；查询开启与释放不阻塞 UI 线程。
/// </summary>
public sealed class FilterController
{
    /// <summary>BUSY 重试次数上限（首次开启之外的重试轮数；共 3 次尝试，design D3）。</summary>
    const int BusyRetryCount = 2;

    /// <summary>BUSY 重试间隔（ms）：窗口来源为旧查询释放完成（毫秒级）+ 消费者 150ms 批间隔锁。</summary>
    const int BusyRetryDelayMs = 30;

    readonly LocalizationService _loc;
    readonly Func<string, IQueryPageSource> _openQuery;
    long _version;
    long _appliedAnchorDocRow;
    long? _pendingScroll;
    long _pendingScrollOffset;
    long? _pendingSelectionTarget;
    FilterConditionSet? _appliedConditions;

    /// <summary>
    /// 最近一次成功生效时的输入原文与开关（本 change D2）：快照只从此处取，
    /// 未提交的编辑不进入快照；清除 / 重置一并丢弃。
    /// </summary>
    FilterInputs? _appliedInputs;

    /// <summary>
    /// 最近一次登记的查询释放任务（pending-release，设计 D2）：引擎限制采集源同一时刻至多一个活动查询，
    /// 开启新查询前须等待旧查询释放完成。清除 / 切换登记，重置丢弃登记（装载后源已切换，无顺序依赖）。
    /// </summary>
    Task? _pendingRelease;

    public FilterController(LocalizationService localization, Func<string, IQueryPageSource> openQuery)
    {
        _loc = localization;
        _openQuery = openQuery;
    }

    /// <summary>状态变化（输入、进行中、视图、计数、错误）；回调在 UI 线程。</summary>
    public event Action? Changed;

    /// <summary>正文输入框原文：生效后不回写，只有清除 / 重置会清空。</summary>
    public string Input { get; set; } = "";

    /// <summary>PID 条件原文（design D2）：空白分隔多值，空值未启用。</summary>
    public string PidInput { get; set; } = "";

    /// <summary>TID 条件原文。</summary>
    public string TidInput { get; set; } = "";

    /// <summary>Tag 条件原文。</summary>
    public string TagInput { get; set; } = "";

    /// <summary>分钟条件原文（0–59）。</summary>
    public string MinuteInput { get; set; } = "";

    /// <summary>DLT ECU 条件原文。</summary>
    public string EcuInput { get; set; } = "";

    /// <summary>DLT 会话标识条件原文。</summary>
    public string SessionInput { get; set; } = "";

    /// <summary>DLT 消息计数条件原文（0–255）。</summary>
    public string McntInput { get; set; } = "";

    /// <summary>DLT Noar 条件原文（0–255）。</summary>
    public string NoarInput { get; set; } = "";

    /// <summary>DLT Type 条件原文。</summary>
    public string TypeInput { get; set; } = "";

    /// <summary>DLT Subtype 条件原文。</summary>
    public string SubtypeInput { get; set; } = "";

    /// <summary>DLT APID 条件原文。</summary>
    public string ApidInput { get; set; } = "";

    /// <summary>DLT CTID 条件原文。</summary>
    public string CtidInput { get; set; } = "";

    /// <summary>时间区间起始原文（design D2/D8）：面板内输入不即时生效，面板关闭统一校验。</summary>
    public string TimeFromInput { get; set; } = "";

    /// <summary>时间区间结束原文。</summary>
    public string TimeToInput { get; set; } = "";

    /// <summary>崩溃类别勾选（0–3，design D4）：空集合视为未启用；采集态保持可用。</summary>
    public IReadOnlyList<int> CrashKinds { get; set; } = [];

    /// <summary>级别位掩码（码 1–7 对应位 0–6）；空集或全集视为未启用。</summary>
    public int LevelMask { get; set; }

    /// <summary>已生效的级别位掩码；级别面板 Esc 取消时恢复到此值。</summary>
    public int AppliedLevelMask => _appliedConditions?.LevelMask ?? 0;

    /// <summary>已生效的时间区间起始；高级面板 Esc 取消时恢复到此值。</summary>
    public string AppliedTimeFrom => _appliedConditions?.TimeFrom ?? "";

    /// <summary>已生效的时间区间结束。</summary>
    public string AppliedTimeTo => _appliedConditions?.TimeTo ?? "";

    /// <summary>已生效的崩溃类别勾选。</summary>
    public IReadOnlyList<int> AppliedCrashKinds => _appliedConditions?.CrashKinds ?? [];

    public bool IsActive { get; private set; }

    /// <summary>
    /// 采集期实时过滤模式：同一采集源至多一个活动查询，开启新查询前先等待旧结果集释放完成，
    /// 遇占用自动重试；失败后回落全量采集视图——无本地化原因的引擎错误静默回落，有原因的提示
    /// （文件视图保持"失败保持原视图"且一律提示）。由宿主在采集态设置。
    /// </summary>
    public bool LiveMode { get; set; }

    /// <summary>「仅看标记」开关状态：与正文关键词按 AND 组合（design D6）。</summary>
    public bool MarkedOnly { get; set; }

    /// <summary>正文语义选项（design D12）：组合方式 / 区分大小写 / 排除；会话内保持。</summary>
    public FilterTextOptions MessageOptions { get; set; } = FilterTextOptions.Default;

    /// <summary>Tag 语义选项（design D12）：会话内保持。</summary>
    public FilterTextOptions TagOptions { get; set; } = FilterTextOptions.Default;

    /// <summary>PID 排除开关（design D12）：开启后命中值被剔除。</summary>
    public bool PidExclude { get; set; }

    /// <summary>TID 排除开关（design D12）。</summary>
    public bool TidExclude { get; set; }

    /// <summary>当前被列显隐设置隐藏的数据列 id（本 change D7）：这些维度的条件不参与生效。</summary>
    public IReadOnlyList<string> HiddenColumns { get; set; } = [];

    /// <summary>DLT 消息类型显示筛选中未勾选的类型名（本 change D9）：以排除语义并入生效条件。</summary>
    public IReadOnlyList<string> ExcludedTypes { get; set; } = [];

    /// <summary>已生效的正文选项（视觉态用；未生效时为缺省）。</summary>
    public FilterTextOptions AppliedMessageOptions => _appliedConditions?.MessageOpts ?? FilterTextOptions.Default;

    /// <summary>已生效的 Tag 选项。</summary>
    public FilterTextOptions AppliedTagOptions => _appliedConditions?.TagOpts ?? FilterTextOptions.Default;

    public bool IsFiltering { get; private set; }

    public ulong HitCount { get; private set; }

    public TimeSpan? Elapsed { get; private set; }

    public IReadOnlyList<string> ActiveKeywords { get; private set; } = [];

    public IViewRowSource? View { get; private set; }

    /// <summary>失败原因键（未识别错误码为 null，表示走通用文案；采集态引擎码无条目时静默不呈现）。</summary>
    public string? ErrorReasonKey { get; private set; }

    /// <summary>出错字段：窗口据此给对应输入框加红框。</summary>
    public FilterField ErrorField { get; private set; }

    public bool HasError { get; private set; }

    /// <summary>套用本次过滤时的锚点文档行号（空命中时清除回到这里）。</summary>
    public long AppliedAnchorDocRow => _appliedAnchorDocRow;

    /// <summary>
    /// 当前生效口径的查询载荷（统计弹窗用）：过滤生效时为已生效条件的载荷，
    /// 未过滤为 null（等价于全量文档）。与输入框原文解耦——统计跟随已生效口径。
    /// </summary>
    public string? ScopePayload =>
        IsActive && _appliedConditions is { } conditions ? conditions.BuildPayload() : null;

    /// <summary>取走待执行的滚动目标（视图行号），取后清空。</summary>
    public long? ConsumeScrollRow()
    {
        var row = _pendingScroll;
        _pendingScroll = null;
        return row;
    }

    /// <summary>取走滚动目标的屏幕行偏移（design D2）：与 ConsumeScrollRow 同批产出、按行数换算像素。</summary>
    public long ConsumeScrollOffset()
    {
        var offset = _pendingScrollOffset;
        _pendingScrollOffset = 0;
        return offset;
    }

    /// <summary>
    /// 取走选择收敛目标视图行号（design D4）：套用前有选中行且命中非空时为锚点解析出的命中行
    /// （锚点行命中即该行；未命中即最近存活行，平距取前），命中为空或套用前无选中时为 null。
    /// 取后清空；清除过滤路径为选中行的全量视图行号（必存活，无转移）。
    /// </summary>
    public long? ConsumeSelectionTarget()
    {
        var target = _pendingSelectionTarget;
        _pendingSelectionTarget = null;
        return target;
    }

    /// <summary>回车生效：归一化 → 校验 → 后台开启查询 → 替换命中视图。</summary>
    /// <param name="anchorDocRow">锚点文档行号（spec 正文过滤锚定）。</param>
    /// <param name="docRows">文档总行数。</param>
    /// <param name="rowOffset">锚点行相对视口顶部的行偏移（design D2；无选中时为 0）。</param>
    /// <param name="hasSelection">套用前选择集合是否非空（design D4：决定收敛目标与滚动口径）。</param>
    public async Task<FilterAction> ApplyAsync(long anchorDocRow, ulong docRows, long rowOffset = 0, bool hasSelection = false)
    {
        if (IsFiltering)
        {
            return FilterAction.Busy;
        }
        var inputs = FilterConditions.DropHiddenDimensions(new FilterInputs(
            Input, PidInput, TidInput, TagInput, MinuteInput, LevelMask, MarkedOnly,
            EcuInput, SessionInput, McntInput, NoarInput, TypeInput, SubtypeInput, ApidInput, CtidInput,
            MessageOptions, TagOptions, PidExclude, TidExclude,
            TimeFromInput, TimeToInput, CrashKinds), HiddenColumns);
        var parsed = FilterConditions.Parse(inputs);
        if (parsed.ErrorKey is not null)
        {
            SetError(parsed.ErrorKey, parsed.ErrorField);
            return FilterAction.Unchanged;
        }
        var conditions = FilterConditions.ApplyTypeVisibility(parsed.Conditions!, ExcludedTypes);
        // 采集态「仅看标记」由宿主叠加（本 change D5）：条件全空但开关开启时仍需实时结果集作求交底表
        if (conditions.IsEmpty && !(LiveMode && conditions.MarkedOnly))
        {
            // 全集与空集等价于未启用；保留面板上的全选勾选状态（design D1），只清视图。
            // 有选中时按选中行口径恢复（design D7）：删除最后一个条件与 Esc 清除同样保持选中与原屏幕偏移。
            var keepAllLevels = LevelMask == FilterConditions.AllLevelsMask;
            var cleared = Clear(hasSelection ? anchorDocRow : null, rowOffset, hasSelection);
            if (keepAllLevels)
            {
                LevelMask = FilterConditions.AllLevelsMask;
                RaiseChanged();   // Clear 已复位为 0，这里再通知一次让级别面板保持全选
            }
            return cleared;
        }
        if (IsActive && _appliedConditions is not null && conditions.SameAs(_appliedConditions))
        {
            ClearError();
            return FilterAction.Unchanged;
        }

        // 采集态下推载荷剔除「仅看标记」（引擎仍拒绝 markedOnly，本 change D5 由宿主求交）
        var payload = (LiveMode && conditions.MarkedOnly
            ? conditions with { MarkedOnly = false }
            : conditions).BuildPayload();
        var version = _version;
        IsFiltering = true;
        ClearError(raise: false);
        RaiseChanged();

        // 采集态：引擎限制同一源至多一个活动查询，先释放旧实时结果集再开新查询；
        // 释放登记为待释放任务，开启前等待其完成（design D1/D2）。
        var retired = LiveMode ? View : null;
        if (retired is not null)
        {
            View = null;
            IsActive = false;
            _pendingRelease = Task.Run(() => (retired as IDisposable)?.Dispose());
        }

        try
        {
            var opened = await Task.Run(() => OpenAfterPendingRelease(payload, anchorDocRow, version)).ConfigureAwait(true);
            if (version != _version)
            {
                // 装载新文件等已顶替本次请求：丢弃晚到结果（design D6）
                (opened.Query as IDisposable)?.Dispose();
                return FilterAction.Busy;
            }

            var previous = View;
            View = new FilterPageProvider(opened.Query, opened.Hits, (long)docRows);
            if (previous is IDisposable disposable)
            {
                _ = Task.Run(disposable.Dispose);
            }
            IsActive = true;
            HitCount = opened.Hits;
            Elapsed = opened.Elapsed;
            ActiveKeywords = conditions.Message;
            _appliedConditions = conditions;
            _appliedInputs = inputs;
            _appliedAnchorDocRow = anchorDocRow;
            if (hasSelection && opened.AnchorPage is { } anchorPage)
            {
                // 有选中行（design D4）：滚动按锚点解析出的命中视图行钉回原屏幕行偏移（design D2）。
                // 锚点行仍命中 → 保持选中；锚点行被滤掉 → 清空选择（不收敛到临近行），视口位置保持。
                // 视图行号取页头首行结果集序号（Resolve 返回的是文档行号，命中视图两轴不同）。
                var anchorAlive = anchorPage.Rows.Length > 0 && anchorPage.Rows[0].Ord == (uint)anchorDocRow;
                _pendingScroll = anchorPage.FirstOrd;
                _pendingScrollOffset = rowOffset;
                _pendingSelectionTarget = anchorAlive ? anchorPage.FirstOrd : null;
            }
            else
            {
                // 无选中或命中为空：维持页首定位现状（design D3）
                _pendingScroll = opened.AnchorPage?.FirstOrd ?? 0;
                _pendingScrollOffset = 0;
                _pendingSelectionTarget = null;
            }
            IsFiltering = false;
            RaiseChanged();
            return FilterAction.Applied;
        }
        catch (Exception error)
        {
            if (version == _version)
            {
                IsFiltering = false;
                if (LiveMode)
                {
                    // 旧查询已释放、新查询未建成：只能回落全量采集视图，不能声称保留旧命中
                    View = null;
                    IsActive = false;
                    HitCount = 0;
                    Elapsed = null;
                    ActiveKeywords = [];
                    var reasonKey = MapErrorKey(error);
                    if (reasonKey is not null || error is not LogcoreException)
                    {
                        // 白名单口径（design D4）：已知引擎码提示原因；宿主侧意外异常走通用文案
                        SetError(reasonKey);
                    }
                    else
                    {
                        // 瞬态耗尽 / 生命周期 / 未识别引擎码：静默回落，不呈现任何错误
                        RaiseChanged();
                    }
                }
                else
                {
                    SetError(MapErrorKey(error));
                }
            }
            return version == _version ? FilterAction.Unchanged : FilterAction.Busy;
        }
    }

    /// <summary>采集期事件驱动更新命中数与文档行数；增量追加不重置判定耗时。</summary>
    public void UpdateLiveCounts(ulong matchedTotalRows, ulong docTotalRows)
    {
        if (!IsActive)
        {
            return;
        }
        HitCount = matchedTotalRows;
        if (View is FilterPageProvider provider)
        {
            provider.UpdateCounts(matchedTotalRows, docTotalRows);
        }
        RaiseChanged();
    }

    /// <summary>清除过滤并恢复全量视图；进行中不生效。</summary>
    /// <param name="visibleFirstDocRow">无选中恢复口径：可见首行文档行号（null 回退套用前锚点）。</param>
    /// <param name="rowOffset">选中行恢复口径：清除前的屏幕行偏移（design D2）。</param>
    /// <param name="hasSelection">清除前选择集合是否非空（design D4）：true 时按选中行收敛恢复。</param>
    public FilterAction Clear(long? visibleFirstDocRow, long rowOffset = 0, bool hasSelection = false)
    {
        if (IsFiltering)
        {
            return FilterAction.Busy;
        }
        if (!IsActive && AllInputsEmpty())
        {
            return FilterAction.Unchanged;
        }

        Input = "";
        PidInput = "";
        TidInput = "";
        TagInput = "";
        MinuteInput = "";
        EcuInput = "";
        SessionInput = "";
        McntInput = "";
        NoarInput = "";
        TypeInput = "";
        SubtypeInput = "";
        ApidInput = "";
        CtidInput = "";
        TimeFromInput = "";
        TimeToInput = "";
        CrashKinds = [];
        LevelMask = 0;
        MarkedOnly = false;
        MessageOptions = FilterTextOptions.Default;
        TagOptions = FilterTextOptions.Default;
        PidExclude = false;
        TidExclude = false;
        _appliedConditions = null;
        _appliedInputs = null;
        var retired = View;
        View = null;
        if (retired is IDisposable disposable)
        {
            _pendingRelease = Task.Run(disposable.Dispose);
        }
        IsActive = false;
        HitCount = 0;
        Elapsed = null;
        ActiveKeywords = [];
        ClearError(raise: false);
        var restoreRow = visibleFirstDocRow ?? _appliedAnchorDocRow;
        _pendingScroll = restoreRow;
        if (hasSelection)
        {
            // 选中行恢复全量（design D7）：该行在全量视图必存活，无转移分支，恢复原屏幕偏移。
            _pendingScrollOffset = rowOffset;
            _pendingSelectionTarget = restoreRow;
        }
        else
        {
            _pendingScrollOffset = 0;
            _pendingSelectionTarget = null;
        }
        _version++;
        RaiseChanged();
        return FilterAction.Cleared;
    }

    /// <summary>装载新文件：丢弃查询与视图、清空输入与计数，晚到的旧结果按代次丢弃。</summary>
    public void Reset()
    {
        _version++;
        IsFiltering = false;
        IsActive = false;
        MarkedOnly = false;
        _appliedConditions = null;
        _appliedInputs = null;
        MessageOptions = FilterTextOptions.Default;
        TagOptions = FilterTextOptions.Default;
        PidExclude = false;
        TidExclude = false;
        Input = "";
        PidInput = "";
        TidInput = "";
        TagInput = "";
        MinuteInput = "";
        EcuInput = "";
        SessionInput = "";
        McntInput = "";
        NoarInput = "";
        TypeInput = "";
        SubtypeInput = "";
        ApidInput = "";
        CtidInput = "";
        TimeFromInput = "";
        TimeToInput = "";
        CrashKinds = [];
        LevelMask = 0;
        HitCount = 0;
        Elapsed = null;
        ActiveKeywords = [];
        _appliedAnchorDocRow = 0;
        _pendingScroll = null;
        _pendingScrollOffset = 0;
        _pendingSelectionTarget = null;
        ClearError(raise: false);
        var retired = View;
        View = null;
        _pendingRelease = null;   // 装载后源已切换，旧查询释放与后续开启无顺序依赖（design D2）
        if (retired is IDisposable disposable)
        {
            _ = Task.Run(disposable.Dispose);
        }
        RaiseChanged();
    }

    /// <summary>
    /// 过滤快照出口（本 change D2）：取最近一次成功生效时的条件原文与开关；
    /// 未生效（含已清除 / 已重置）时返回空快照，调用方按「未设置过滤」处理。
    /// 未提交的编辑不进入快照。
    /// </summary>
    public FilterSnapshotSettings CaptureSnapshot()
    {
        if (_appliedConditions is not { } conditions || _appliedInputs is not { } inputs)
        {
            return new FilterSnapshotSettings();
        }
        return new FilterSnapshotSettings
        {
            Message = Normalize(inputs.Message),
            Pid = Normalize(inputs.Pid),
            Tid = Normalize(inputs.Tid),
            Tag = Normalize(inputs.Tag),
            Minute = Normalize(inputs.Minute),
            Ecu = Normalize(inputs.Ecu),
            Session = Normalize(inputs.Session),
            Mcnt = Normalize(inputs.Mcnt),
            Noar = Normalize(inputs.Noar),
            Type = Normalize(inputs.Type),
            Subtype = Normalize(inputs.Subtype),
            Apid = Normalize(inputs.Apid),
            Ctid = Normalize(inputs.Ctid),
            TimeFrom = Normalize(inputs.TimeFrom),
            TimeTo = Normalize(inputs.TimeTo),
            LevelMask = conditions.LevelMask,
            CrashKinds = conditions.CrashKinds?.ToList(),
            MessageOptions = ToSnapshotOptions(inputs.MessageOptions),
            TagOptions = ToSnapshotOptions(inputs.TagOptions),
            PidExclude = inputs.PidExclude,
            TidExclude = inputs.TidExclude,
            MarkedOnly = conditions.MarkedOnly,
        };
    }

    /// <summary>
    /// 回填入口（本 change D3）：按快照写回全部条件输入与开关，不发起查询；
    /// 生效由调用方走既有 <see cref="ApplyAsync"/>（复用维度裁剪与空条件回落）。
    /// 快照缺失按未设置过滤处理。
    /// </summary>
    public void LoadSnapshot(FilterSnapshotSettings? snapshot)
    {
        Input = snapshot?.Message ?? "";
        PidInput = snapshot?.Pid ?? "";
        TidInput = snapshot?.Tid ?? "";
        TagInput = snapshot?.Tag ?? "";
        MinuteInput = snapshot?.Minute ?? "";
        EcuInput = snapshot?.Ecu ?? "";
        SessionInput = snapshot?.Session ?? "";
        McntInput = snapshot?.Mcnt ?? "";
        NoarInput = snapshot?.Noar ?? "";
        TypeInput = snapshot?.Type ?? "";
        SubtypeInput = snapshot?.Subtype ?? "";
        ApidInput = snapshot?.Apid ?? "";
        CtidInput = snapshot?.Ctid ?? "";
        TimeFromInput = snapshot?.TimeFrom ?? "";
        TimeToInput = snapshot?.TimeTo ?? "";
        LevelMask = snapshot?.LevelMask ?? 0;
        CrashKinds = snapshot?.CrashKinds?.ToArray() ?? [];
        MessageOptions = FromSnapshotOptions(snapshot?.MessageOptions);
        TagOptions = FromSnapshotOptions(snapshot?.TagOptions);
        PidExclude = snapshot?.PidExclude ?? false;
        TidExclude = snapshot?.TidExclude ?? false;
        MarkedOnly = snapshot?.MarkedOnly ?? false;
    }

    /// <summary>快照文本字段归一：空白按未设置（null），保留其余原文。</summary>
    static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>文本维度开关转快照形态：缺省口径不落键（null）。</summary>
    static FilterTextOptionsSettings? ToSnapshotOptions(FilterTextOptions? options) =>
        options is null || options.IsDefault
            ? null
            : new FilterTextOptionsSettings
            {
                AllValues = options.AllValues,
                CaseSensitive = options.CaseSensitive,
                Exclude = options.Exclude,
            };

    /// <summary>快照开关转会话形态：缺失按缺省口径。</summary>
    static FilterTextOptions FromSnapshotOptions(FilterTextOptionsSettings? options) =>
        options is null
            ? FilterTextOptions.Default
            : new FilterTextOptions(options.AllValues, options.CaseSensitive, options.Exclude);

    /// <summary>
    /// 采集态开启入口：先等待最近登记的释放任务完成（pending-release，design D2），
    /// 保证引擎单活动查询登记位已腾出；遇 BUSY（登记位仍被占）按 design D3 有限重试。
    /// 重试前核查代次守卫，被重置顶替时立即放弃（晚到丢弃口径）。
    /// </summary>
    (IQueryPageSource Query, TimeSpan Elapsed, ulong Hits, LogcorePage? AnchorPage) OpenAfterPendingRelease(
        string payload,
        long anchorDocRow,
        long expectedVersion)
    {
        var pending = Volatile.Read(ref _pendingRelease);
        if (pending is not null)
        {
            try
            {
                pending.Wait(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 释放自身失败不阻塞开启；引擎侧登记由引擎契约保证腾出。
            }
        }
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return OpenQuery(payload, anchorDocRow);
            }
            catch (LogcoreException e) when (e.CodeName == "BUSY" && attempt < BusyRetryCount)
            {
                if (expectedVersion != Volatile.Read(ref _version))
                {
                    throw;   // 已被装载重置顶替：放弃重试，晚到丢弃
                }
                Thread.Sleep(BusyRetryDelayMs);
            }
        }
    }

    /// <summary>开启查询：仅计时 open_query，随后取结果数与锚点命中行及所在页（design D11）。</summary>
    (IQueryPageSource Query, TimeSpan Elapsed, ulong Hits, LogcorePage? AnchorPage) OpenQuery(
        string payload,
        long anchorDocRow)
    {        IQueryPageSource? query = null;
        try
        {
            var stopwatch = Stopwatch.StartNew();
            query = _openQuery(payload);
            stopwatch.Stop();
            var elapsed = stopwatch.Elapsed;
            var hits = query.RowCount;
            LogcorePage? anchorPage = null;
            if (hits > 0 && query.Resolve(anchorDocRow) is { } resolved)
            {
                // 页起点即解析命中的视图行（页头首行结果集序号），供钉屏与收敛目标取用
                anchorPage = query.GetPage(resolved, 1);
            }
            return (query, elapsed, hits, anchorPage);
        }
        catch
        {
            (query as IDisposable)?.Dispose();
            throw;
        }
    }

    void SetError(string? reasonKey, FilterField field = FilterField.None)
    {
        HasError = true;
        ErrorReasonKey = reasonKey;
        ErrorField = field;
        RaiseChanged();
    }

    /// <summary>用户修改任一条件输入后清除错误与红框（spec 数值条件校验）。</summary>
    public void ClearErrorOnInputChange() => ClearError();

    void ClearError(bool raise = true)
    {
        if (!HasError && ErrorReasonKey is null)
        {
            return;
        }
        HasError = false;
        ErrorReasonKey = null;
        ErrorField = FilterField.None;
        if (raise)
        {
            RaiseChanged();
        }
    }

    bool AllInputsEmpty() =>
        Input.Length == 0
        && PidInput.Length == 0
        && TidInput.Length == 0
        && TagInput.Length == 0
        && MinuteInput.Length == 0
        && EcuInput.Length == 0
        && SessionInput.Length == 0
        && McntInput.Length == 0
        && NoarInput.Length == 0
        && TypeInput.Length == 0
        && SubtypeInput.Length == 0
        && ApidInput.Length == 0
        && CtidInput.Length == 0
        && TimeFromInput.Length == 0
        && TimeToInput.Length == 0
        && CrashKinds.Count == 0
        && LevelMask == 0
        && !MarkedOnly;

    /// <summary>错误码映射为本地化原因键；未识别回退通用文案（design D8）。</summary>
    string? MapErrorKey(Exception error)
    {
        if (error is LogcoreException core)
        {
            var key = "Error.Filter." + core.CodeName;
            return _loc.Find(key) is null ? null : key;
        }
        return null;
    }

    void RaiseChanged() => Changed?.Invoke();
}
