using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Next.App.Localization;
using Next.App.Services;
using Next.Interop;

namespace Next.App.ViewModels;

/// <summary>分布维度（引擎固定四维）。</summary>
public enum StatsDimension
{
    Level,
    Tag,
    Pid,
    Minute,
}

/// <summary>分布行呈现模型：IsMissing 行以「未知」呈现，不并入有效取值。</summary>
public sealed record StatsRowViewModel(string Label, string Count, bool IsMissing);

/// <summary>崩溃条目呈现模型：字段缺失留空；未知类别呈现原始编码。</summary>
public sealed record StatsCrashViewModel(
    long Row,
    string Kind,
    string ExceptionType,
    string PackageName,
    string Pid,
    string Tid);

/// <summary>
/// 统计与崩溃弹窗状态（design D2/D3/D9）：口径跟随当前视图（过滤生效取已生效条件载荷，
/// 未过滤全量）；单次取数自持短生命周期查询；latest-wins 代数守卫——取数完成前再次触发时
/// 以最新口径取数，过期的旧口径结果丢弃；文档生命周期（关闭 / 换文件）由窗口经
/// MainViewModel 的 StatsEnabled 与口径版本通知驱动。
/// </summary>
public sealed class StatsPanelViewModel : INotifyPropertyChanged
{
    readonly LocalizationService _loc;
    readonly IStatsFetchService _service;
    readonly Func<string?> _scopePayload;
    readonly Action<string, object?[]>? _reportStatus;

    int _generation;
    bool _isFetching;
    bool _fetchFailed;
    bool _scopeFull = true;
    StatsDimension _dimension = StatsDimension.Level;
    readonly SortedSet<int> _selectedKinds = [];

    /// <summary>用户激活崩溃条目（参数为文档行号）。</summary>
    public event Action<long>? CrashActivated;

    public event PropertyChangedEventHandler? PropertyChanged;

    public StatsPanelViewModel(
        LocalizationService localization,
        IStatsFetchService service,
        Func<string?> scopePayload,
        Action<string, object?[]>? reportStatus = null)
    {
        _loc = localization;
        _service = service;
        _scopePayload = scopePayload;
        _reportStatus = reportStatus;
        KindOptions = ResolveKindOptions();
    }

    public StatsDimension Dimension
    {
        get => _dimension;
        set
        {
            if (_dimension == value)
            {
                return;
            }
            _dimension = value;
            Raise();
            Raise(nameof(DimensionLevel));
            Raise(nameof(DimensionTag));
            Raise(nameof(DimensionPid));
            Raise(nameof(DimensionMinute));
            RefreshAsync();
        }
    }

    // 维度切换按钮选中态（XAML 绑定）
    public bool DimensionLevel { get => _dimension == StatsDimension.Level; set { if (value) { Dimension = StatsDimension.Level; } } }
    public bool DimensionTag { get => _dimension == StatsDimension.Tag; set { if (value) { Dimension = StatsDimension.Tag; } } }
    public bool DimensionPid { get => _dimension == StatsDimension.Pid; set { if (value) { Dimension = StatsDimension.Pid; } } }
    public bool DimensionMinute { get => _dimension == StatsDimension.Minute; set { if (value) { Dimension = StatsDimension.Minute; } } }

    /// <summary>类别筛选选项：仅已知四类别（未知编码不可作为筛选参数，引擎按参数错误拒绝）。</summary>
    public IReadOnlyList<StatsKindOption> KindOptions { get; private set; }

    public string ReadingText => _loc["Stats.InFlight"];

    public string FetchFailedText => _loc["Stats.FetchFailedPlaceholder"];

    public bool IsFetching
    {
        get => _isFetching;
        private set { _isFetching = value; Raise(); }
    }

    /// <summary>取数失败：区块呈失败占位；再次触发（切维度 / 筛选 / 口径变化）即重试。</summary>
    public bool FetchFailed
    {
        get => _fetchFailed;
        private set { _fetchFailed = value; Raise(); }
    }

    /// <summary>口径标注：true = 全量文档，false = 当前过滤结果。</summary>
    public bool ScopeFull
    {
        get => _scopeFull;
        private set { _scopeFull = value; Raise(); Raise(nameof(ScopeText)); }
    }

    public string ScopeText => _loc[ScopeFull ? "Stats.ScopeFull" : "Stats.ScopeFiltered"];

    public string ScopeCaption => _loc["Stats.Scope.Caption"];

    public string DistributionTitle => _loc["Stats.DistributionTitle"];

    public string CrashTitle => _loc["Stats.CrashTitle"];

    public string WindowTitle => _loc["Stats.WindowTitle"];

    public ObservableCollection<StatsRowViewModel> DistributionItems { get; } = [];

    public ObservableCollection<StatsCrashViewModel> CrashItems { get; } = [];

    public bool HasDistribution => DistributionItems.Count > 0;

    public bool HasCrashes => CrashItems.Count > 0;

    public string DistTotalText { get; private set; } = "";

    public string CrashTotalText { get; private set; } = "";

    /// <summary>语言切换后重建选项标签与既有文案（窗口在索引器通知里调用）。</summary>
    public void OnLanguageChanged()
    {
        KindOptions = ResolveKindOptions();
        Raise(nameof(KindOptions));
        Raise(nameof(ScopeText));
        Raise(nameof(ScopeCaption));
        Raise(nameof(DistributionTitle));
        Raise(nameof(CrashTitle));
        Raise(nameof(WindowTitle));
        Raise(nameof(DistTotalText));
        Raise(nameof(CrashTotalText));
        Raise(nameof(FetchFailedText));
        Raise(nameof(ReadingText));
    }

    IReadOnlyList<StatsKindOption> ResolveKindOptions() =>
        BuildKindOptions()
            .Select(o => o with { Label = _loc[o.LabelKey], IsSelected = _selectedKinds.Contains(o.Kind) })
            .ToList();

    static IReadOnlyList<StatsKindOption> BuildKindOptions() =>
    [
        new(0, "Crash.Kind.Java"),
        new(1, "Crash.Kind.Native"),
        new(2, "Crash.Kind.Anr"),
        new(3, "Crash.Kind.Tombstone"),
    ];

    /// <summary>最近一次刷新任务（测试等待用；触发型刷新由内部发起，无外部句柄）。</summary>
    public Task LastRefresh => _lastRefresh ?? Task.CompletedTask;

    Task? _lastRefresh;

    /// <summary>弹窗打开 / 首次可用：初始取数。</summary>
    public void Opened() => RefreshAsync();

    /// <summary>口径变化（过滤生效 / 清除 / 换文件装载完成）：按新城径刷新。</summary>
    public void OnScopeChanged() => RefreshAsync();

    /// <summary>切换类别筛选勾选后刷新；未知编码不在选项内，无法作为筛选参数。</summary>
    public void SetKindSelected(int kind, bool selected)
    {
        if (kind is < 0 or > 3)
        {
            return;   // 未知编码不可筛选
        }
        var changed = selected ? _selectedKinds.Add(kind) : _selectedKinds.Remove(kind);
        if (changed)
        {
            KindOptions = ResolveKindOptions();
            Raise(nameof(KindOptions));
            RefreshAsync();
        }
    }

    /// <summary>用户激活崩溃条目（窗口把条目行号转发进来）。</summary>
    public void ActivateCrash(long docRow) => CrashActivated?.Invoke(docRow);

    /// <summary>
    /// 取数（latest-wins）：代数递增，后台执行，完成时仅最新代数应用结果；
    /// 过期结果丢弃；失败时最新代数呈失败占位并落状态栏，不抛出。
    /// </summary>
    public Task RefreshAsync()
    {
        _lastRefresh = RefreshCoreAsync();
        return _lastRefresh;
    }

    async Task RefreshCoreAsync()
    {
        var generation = ++_generation;
        var scope = new StatsScope(_scopePayload());
        ScopeFull = scope.Payload is null;
        var dimension = _dimension;
        var kinds = _selectedKinds.ToArray();
        IsFetching = true;
        FetchFailed = false;
        try
        {
            var snapshot = await Task.Run(() => _service.Fetch(
                    scope,
                    EngineDimension(dimension),
                    kinds,
                    LogcoreStats.DefaultTopN,
                    LogcoreStats.DefaultCrashLimit))
                .ConfigureAwait(true);
            if (generation != _generation)
            {
                return;   // 过期结果：已有更新的取数在途或完成
            }
            Apply(snapshot, dimension);
        }
        catch (QueryHandleUnsupportedException)
        {
            // 专属文案（design D4）：句柄缺聚合能力，不透传内部异常消息
            if (generation != _generation)
            {
                return;
            }
            FetchFailed = true;
            ClearResults();
            _reportStatus?.Invoke("Stats.QueryHandleUnsupported", []);
        }
        catch (Exception e)
        {
            if (generation != _generation)
            {
                return;
            }
            FetchFailed = true;
            ClearResults();
            _reportStatus?.Invoke("Stats.FetchFailed", [e.Message]);
        }
        finally
        {
            if (generation == _generation)
            {
                IsFetching = false;
            }
        }
    }

    void Apply(StatsSnapshot snapshot, StatsDimension dimension)
    {
        DistributionItems.Clear();
        foreach (var item in snapshot.Distribution.Items)
        {
            DistributionItems.Add(new StatsRowViewModel(
                item.Missing ? _loc["Stats.Missing"] : FormatValue(dimension, item.Value),
                item.Count.ToString("N0"),
                item.Missing));
        }
        DistTotalText = snapshot.Distribution.Truncated
            ? string.Format(_loc["Stats.DistTruncated"], snapshot.Distribution.TotalDistinct.ToString("N0"), DistributionItems.Count.ToString("N0"))
            : string.Format(_loc["Stats.DistTotal"], snapshot.Distribution.TotalDistinct.ToString("N0"));

        CrashItems.Clear();
        foreach (var item in snapshot.Crashes.Items)
        {
            var badge = CrashBadge.FromKind(ToByte(item.Kind));
            var kindText = badge == CrashBadgeKind.Unknown
                ? string.Format(_loc["Stats.KindUnknownCode"], _loc[CrashBadge.CategoryKey(badge)], item.Kind)
                : _loc[CrashBadge.CategoryKey(badge)];
            CrashItems.Add(new StatsCrashViewModel(
                item.Row,
                kindText,
                item.ExceptionType ?? "",
                item.PackageName ?? "",
                item.Pid?.ToString("N0") ?? "",
                item.Tid?.ToString("N0") ?? ""));
        }
        CrashTotalText = snapshot.Crashes.Truncated
            ? string.Format(_loc["Stats.CrashTruncated"], snapshot.Crashes.Total.ToString("N0"), CrashItems.Count.ToString("N0"))
            : string.Format(_loc["Stats.CrashTotal"], snapshot.Crashes.Total.ToString("N0"));

        Raise(nameof(HasDistribution));
        Raise(nameof(HasCrashes));
        Raise(nameof(DistTotalText));
        Raise(nameof(CrashTotalText));
    }

    void ClearResults()
    {
        DistributionItems.Clear();
        CrashItems.Clear();
        DistTotalText = "";
        CrashTotalText = "";
        Raise(nameof(HasDistribution));
        Raise(nameof(HasCrashes));
        Raise(nameof(DistTotalText));
        Raise(nameof(CrashTotalText));
    }

    /// <summary>分布取值呈现：级别按行内级别字母呈现，缺失项已在 missing 分支处理。</summary>
    static string FormatValue(StatsDimension dimension, string? value) => dimension switch
    {
        StatsDimension.Level => LevelLetter(value),
        _ => value ?? "",
    };

    /// <summary>级别代码 → 行内级别字母（与 LogCanvas 同表：? V D I W E F A）。</summary>
    static string LevelLetter(string? value) => value switch
    {
        "1" => "V",
        "2" => "D",
        "3" => "I",
        "4" => "W",
        "5" => "E",
        "6" => "F",
        "7" => "A",
        _ => "?",
    };

    static byte? ToByte(int kind) => kind is >= 0 and <= byte.MaxValue ? (byte)kind : null;

    static string EngineDimension(StatsDimension dimension) => dimension switch
    {
        StatsDimension.Level => "level",
        StatsDimension.Tag => "tag",
        StatsDimension.Pid => "pid",
        _ => "minute",
    };

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>崩溃类别筛选选项：仅已知类别；未知编码不可作为筛选参数（引擎拒绝）。</summary>
public sealed record StatsKindOption(int Kind, string LabelKey)
{
    public string Label { get; init; } = "";

    public bool IsSelected { get; init; }
}
