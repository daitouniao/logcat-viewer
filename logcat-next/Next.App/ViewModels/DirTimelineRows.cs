using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Next.Interop;

namespace Next.App.ViewModels;

/// <summary>
/// 目录时间轴文件行（dir-timeline spec「目录列表面板」）：清单项先出现，时间范围随后补齐；
/// 容器行可展开至 entry 级，行范围取 core 上报的聚合范围。
/// </summary>
public sealed class DirTimelineRow : INotifyPropertyChanged
{
    string? _first;
    string? _last;
    bool _expanded;

    public DirTimelineRow(
        string path,
        ulong size,
        string category,
        string? listing,
        IReadOnlyList<LogcoreEntryInfo> entries)
    {
        Path = path;
        Size = size;
        Category = category;
        Listing = listing;
        Entries = entries;
        foreach (var entry in entries)
        {
            EntryRows.Add(new DirTimelineEntryRow(entry.Name, entry.Size, entry.Encrypted, entry.Supported));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>相对扫描根的路径（`/` 分隔；平铺呈现时即为子目录归属标识）。</summary>
    public string Path { get; }

    public ulong Size { get; }

    /// <summary>分类：text / dlt / gzip / tarGz / zip / sevenZ / unsupported。</summary>
    public string Category { get; }

    /// <summary>容器列举形态 directory / stream；非容器为 null。</summary>
    public string? Listing { get; }

    /// <summary>容器清单项（zip / 7z 随文件项上报；tar.gz 为流式列举，清单随 entry 范围到达）。</summary>
    public IReadOnlyList<LogcoreEntryInfo> Entries { get; }

    /// <summary>已到达范围的 entry 行（容器展开内容）。</summary>
    public ObservableCollection<DirTimelineEntryRow> EntryRows { get; } = [];

    public string? First => _first;

    public string? Last => _last;

    /// <summary>时间范围可用（首末均在）；不可用行排在可用行之后。</summary>
    public bool HasRange => _first is not null && _last is not null;

    public string RangeText => HasRange ? $"{_first} – {_last}" : "";

    public string SizeText => FormatSize(Size);

    /// <summary>容器行（可展开至 entry 级）。</summary>
    public bool IsContainer => Listing is not null;

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value)
            {
                return;
            }
            _expanded = value;
            Raise();
        }
    }

    /// <summary>应用文件级范围（散装文件的范围或容器的聚合范围）：不可用以 null 覆盖。</summary>
    public void ApplyRange(string? first, string? last)
    {
        _first = first;
        _last = last;
        Raise(nameof(First));
        Raise(nameof(Last));
        Raise(nameof(HasRange));
        Raise(nameof(RangeText));
    }

    /// <summary>按名取 entry 行：流式列举容器（tar.gz）的 entry 在范围到达时才出现。</summary>
    public DirTimelineEntryRow UpsertEntry(string name)
    {
        foreach (var row in EntryRows)
        {
            if (string.Equals(row.Name, name, StringComparison.Ordinal))
            {
                return row;
            }
        }
        var created = new DirTimelineEntryRow(name, 0, false, true);
        EntryRows.Add(created);
        return created;
    }

    /// <summary>字节数展示：按量级取 GB / MB / KB / B（与状态栏口吻一致）。</summary>
    internal static string FormatSize(ulong bytes)
    {
        if (bytes >= 1024ul * 1024 * 1024) return (bytes / (1024.0 * 1024 * 1024)).ToString("0.#") + " GB";
        if (bytes >= 1024ul * 1024) return (bytes / (1024.0 * 1024)).ToString("0.#") + " MB";
        if (bytes >= 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        return bytes + " B";
    }

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>容器 entry 行：时间范围随上报补齐；加密 / 不支持压缩方法的 entry 恒为不可用。</summary>
public sealed class DirTimelineEntryRow : INotifyPropertyChanged
{
    string? _first;
    string? _last;

    public DirTimelineEntryRow(string name, ulong size, bool encrypted, bool supported)
    {
        Name = name;
        Size = size;
        Encrypted = encrypted;
        Supported = supported;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }

    public ulong Size { get; }

    public bool Encrypted { get; }

    public bool Supported { get; }

    public bool HasRange => _first is not null && _last is not null;

    public string? First => _first;

    public string? Last => _last;

    public string RangeText => HasRange ? $"{_first} – {_last}" : "";

    /// <summary>字节数展示；流式列举容器的 entry 大小未知时为 0 B。</summary>
    public string SizeText => DirTimelineRow.FormatSize(Size);

    public void ApplyRange(string? first, string? last)
    {
        _first = first;
        _last = last;
        Raise(nameof(HasRange));
        Raise(nameof(RangeText));
    }

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 项级错误行（不可读子目录 / 分卷拒收 / 容器损坏）：面板可辨识标注，不静默消失；
/// 原因文案由宿主按 <see cref="Code"/> 本地化后传入。
/// </summary>
public sealed record DirTimelineErrorRow(string Path, string? Entry, int Code, string ReasonText)
{
    /// <summary>呈现目标：容器 entry 错误带 entry 名。</summary>
    public string Target => Entry is null ? Path : $"{Path} / {Entry}";
}
