using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Next.App.Localization;
using Next.Interop;

namespace Next.App.ViewModels;

/// <summary>
/// 目录时间轴弹窗状态（dir-timeline D1）：非模态弹窗自持一个目录扫描作业——
/// 打开即发起、宿主轮询取事件、关闭即取消并释放，不留后台任务。
/// 面板按 spec「目录列表面板」呈现：清单先出现、范围渐进补齐、全局按起始时间排序
/// （时间不可用置尾按相对路径）、容器展开至 entry、不可读项错误标注。
/// </summary>
public sealed class DirTimelineViewModel : INotifyPropertyChanged
{
    readonly LocalizationService _loc;
    readonly Func<string, IDirScanSession> _begin;
    readonly Dictionary<string, DirTimelineRow> _index = new(StringComparer.Ordinal);
    IDirScanSession? _scan;
    bool _scanning;

    public DirTimelineViewModel(
        LocalizationService localization,
        string directory,
        Func<string, IDirScanSession>? begin = null)
    {
        _loc = localization;
        DirectoryPath = directory;
        _begin = begin ?? LogcoreDirScan.Begin;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>扫描根目录（弹窗顶部展示）。</summary>
    public string DirectoryPath { get; }

    /// <summary>文件行：时间可用者按起始时间升序在前，不可用者置尾并按相对路径升序。</summary>
    public ObservableCollection<DirTimelineRow> Items { get; } = [];

    /// <summary>项级错误行（不可读子目录 / 分卷拒收 / 容器损坏）：可辨识标注，不静默消失。</summary>
    public ObservableCollection<DirTimelineErrorRow> Errors { get; } = [];

    public bool HasItems => Items.Count > 0;

    public bool HasErrors => Errors.Count > 0;

    public string RangeUnavailableText => _loc["DirTimeline.RangeUnavailable"];

    public string OpenText => _loc["DirTimeline.Open"];

    public string OpenAtStartText => _loc["DirTimeline.OpenAtStart"];

    public string OpenAtEndText => _loc["DirTimeline.OpenAtEnd"];

    /// <summary>
    /// 打开请求（dir-timeline 5.1）：宿主订阅后执行「先落盘 → 关旧 → 开新」。
    /// 参数 = 全路径、容器 entry（散装文件 null）、跳转时刻（直接打开 null）；
    /// 时间不可用时时刻恒为 null（仅打开，不跳转）。
    /// </summary>
    public event Action<string, string?, string?>? OpenRequested;

    /// <summary>直接打开（不跳转，spec「直接打开不跳转」）。</summary>
    public void OpenRow(DirTimelineRow row) => Emit(row.Path, null, null);

    /// <summary>按面板展示的时刻打开并跳转（起始 / 末尾）；时间不可用时退化为直接打开。</summary>
    public void OpenRowAt(DirTimelineRow row, bool atStart) =>
        Emit(row.Path, null, atStart ? row.First : row.Last);

    /// <summary>直接打开容器 entry。</summary>
    public void OpenEntry(DirTimelineRow row, DirTimelineEntryRow entry) =>
        Emit(row.Path, entry.Name, null);

    /// <summary>按 entry 时刻打开并跳转；时间不可用时退化为直接打开。</summary>
    public void OpenEntryAt(DirTimelineRow row, DirTimelineEntryRow entry, bool atStart) =>
        Emit(row.Path, entry.Name, atStart ? entry.First : entry.Last);

    void Emit(string rel, string? entry, string? jumpTime) =>
        OpenRequested?.Invoke(
            System.IO.Path.Combine(DirectoryPath, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)),
            entry,
            jumpTime);

    public string WindowTitle => _loc["DirTimeline.WindowTitle"];

    public string DirectoryCaption => _loc["DirTimeline.Directory"];

    public string ScanningText => _loc["DirTimeline.Scanning"];

    public string EmptyHintText => _loc["DirTimeline.EmptyHint"];

    /// <summary>引擎缺少目录扫描能力（旧引擎或原生库缺失）时置位，面板只呈现不可用提示。</summary>
    public bool Unavailable { get; private set; }

    /// <summary>面板提示：能力不可用时为不可用说明，否则为扫描中提示。</summary>
    public string StatusText => Unavailable ? _loc["DirTimeline.Unsupported"] : EmptyHintText;

    /// <summary>扫描进行中：终态上报后置 false（由 <see cref="Tick"/> 判定）。</summary>
    public bool IsScanning
    {
        get => _scanning;
        private set
        {
            if (_scanning == value)
            {
                return;
            }
            _scanning = value;
            Raise();
        }
    }

    /// <summary>
    /// 打开弹窗：发起扫描即返——枚举与时间探针都在 core 线程，调用线程不做文件 IO，
    /// 因此主界面不被阻塞；重复打开不重扫。
    /// </summary>
    public void Opened()
    {
        if (_scan is not null || Unavailable)
        {
            return;
        }
        try
        {
            _scan = _begin(DirectoryPath);
        }
        catch (NotSupportedException)
        {
            MarkUnavailable();   // 旧引擎缺导出：能力不可用，不抛给窗口
            return;
        }
        catch (LogcoreUnavailableException)
        {
            MarkUnavailable();   // 原生库缺失：同上，由主界面装载路径负责细节呈现
            return;
        }
        IsScanning = true;
    }

    /// <summary>取走一批事件并应用到面板（窗口定时器驱动，测试可直接调用）。</summary>
    public void Tick()
    {
        if (_scan is null || !IsScanning)
        {
            return;
        }
        var events = _scan.PollEvents();
        var reorder = false;
        foreach (var e in events)
        {
            switch (e.Type)
            {
                case "file":
                    ApplyFile(e);
                    break;
                case "range":
                    reorder |= ApplyRange(e);
                    break;
                case "itemError":
                    ApplyError(e);
                    break;
            }
        }
        if (reorder)
        {
            Resort();
        }
        if (events.Count > 0 && events[^1].IsTerminal)
        {
            IsScanning = false;
        }
    }

    /// <summary>清单项：文件一分类完即入列（时间范围随后补齐），按当前排序键插入。</summary>
    void ApplyFile(LogcoreDirEvent e)
    {
        if (_index.ContainsKey(e.Path))
        {
            return;   // 同一文件重复上报：保留首项
        }
        var row = new DirTimelineRow(e.Path, e.Size ?? 0, e.Category ?? "", e.Listing, e.Entries);
        _index[e.Path] = row;
        var at = Items.Count;
        for (var i = 0; i < Items.Count; i++)
        {
            if (Compare(row, Items[i]) < 0)
            {
                at = i;
                break;
            }
        }
        Items.Insert(at, row);
        Raise(nameof(HasItems));
    }

    /// <summary>范围上报：文件级（散装 / 容器聚合）或 entry 级；文件级首次可用即触发重排。</summary>
    bool ApplyRange(LogcoreDirEvent e)
    {
        if (!_index.TryGetValue(e.Path, out var row))
        {
            return false;
        }
        if (e.Entry is null)
        {
            var wasAvailable = row.HasRange;
            row.ApplyRange(e.First, e.Last);
            return row.HasRange != wasAvailable;
        }
        row.UpsertEntry(e.Entry).ApplyRange(e.First, e.Last);
        return false;
    }

    /// <summary>项级错误：登记到错误区（原因按错误码本地化），扫描不中断。</summary>
    void ApplyError(LogcoreDirEvent e)
    {
        Errors.Add(new DirTimelineErrorRow(e.Path, e.Entry, e.Code ?? 0, ErrorReasonText(e.Code ?? 0)));
        Raise(nameof(HasErrors));
    }

    string ErrorReasonText(int code) => _loc[code == LogcoreErrorCodes.SplitArchive
        ? "DirTimeline.ErrorSplitArchive"
        : "DirTimeline.ErrorUnreadable"];

    /// <summary>
    /// 就地重排（Move 保持界面平滑，不清空重建）：时间可用者按起始时间升序在前，
    /// 不可用者置尾并按相对路径升序。
    /// </summary>
    void Resort()
    {
        var ordered = Items.OrderBy(row => row.HasRange ? 0 : 1)
            .ThenBy(row => row.First ?? "", StringComparer.Ordinal)
            .ThenBy(row => row.Path, StringComparer.Ordinal)
            .ToArray();
        for (var target = 0; target < ordered.Length; target++)
        {
            var current = Items.IndexOf(ordered[target]);
            if (current != target)
            {
                Items.Move(current, target);
            }
        }
    }

    static int Compare(DirTimelineRow left, DirTimelineRow right)
    {
        var byAvailability = (left.HasRange ? 0 : 1).CompareTo(right.HasRange ? 0 : 1);
        if (byAvailability != 0)
        {
            return byAvailability;
        }
        var byStart = string.CompareOrdinal(left.First ?? "", right.First ?? "");
        return byStart != 0 ? byStart : string.CompareOrdinal(left.Path, right.Path);
    }

    /// <summary>关闭即关：取消并释放作业句柄（释放阻塞至扫描线程结束），之后不再有任何上报。</summary>
    public void Close()
    {
        var scan = _scan;
        _scan = null;
        IsScanning = false;
        if (scan is null)
        {
            return;
        }
        try
        {
            scan.Cancel();
        }
        finally
        {
            scan.Dispose();
        }
    }

    /// <summary>语言切换后刷新文案（窗口在索引器通知里调用）。</summary>
    public void OnLanguageChanged()
    {
        Raise(nameof(WindowTitle));
        Raise(nameof(DirectoryCaption));
        Raise(nameof(ScanningText));
        Raise(nameof(EmptyHintText));
        Raise(nameof(StatusText));
        Raise(nameof(RangeUnavailableText));
        Raise(nameof(OpenText));
        Raise(nameof(OpenAtStartText));
        Raise(nameof(OpenAtEndText));
    }

    void MarkUnavailable()
    {
        Unavailable = true;
        Raise(nameof(Unavailable));
        Raise(nameof(StatusText));
    }

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
