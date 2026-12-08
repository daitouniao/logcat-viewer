using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using Avalonia.Threading;
using Next.App.Localization;
using Next.Interop;

namespace Next.App.ViewModels;

/// <summary>
/// 容器 entry 选择行（压缩 change D3）：名称与大小即时显示，时间范围随扫描事件
/// 渐进填充；加密与不支持压缩方法的行标记为不可选（spec「entry 选择对话框」）。
/// </summary>
public sealed class EntryRowViewModel : INotifyPropertyChanged
{
    /// <summary>时间范围不可用的本地化占位（构造行与语言切换时由 VM 注入）。</summary>
    public static string UnavailableText = string.Empty;

    string _rangeText;
    bool _isScanning;

    public EntryRowViewModel(
        string name,
        ulong size,
        bool encrypted,
        bool supported,
        string rangeText,
        bool isScanning)
    {
        Name = name;
        Size = size;
        Encrypted = encrypted;
        Supported = supported;
        _rangeText = rangeText;
        _isScanning = isScanning;
    }

    public string Name { get; }
    public ulong Size { get; }
    public bool Encrypted { get; }
    public bool Supported { get; }

    /// <summary>时间范围文本：扫描中 / 不可用 / 区间。</summary>
    public string RangeText
    {
        get => _rangeText;
        private set => Set(ref _rangeText, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set => Set(ref _isScanning, value);
    }

    /// <summary>压缩方法受支持（界面据此隐藏「不支持」标注）。</summary>
    public bool IsSupportedVisible => Supported;

    /// <summary>大小展示：千分位字节数。</summary>
    public string SizeText => Size.ToString("N0");

    /// <summary>不可选原因：加密 / 不支持的压缩方法；可选为 null。</summary>
    public string? DisabledReason => Encrypted
        ? "EntrySelect.Encrypted"
        : Supported ? null : "EntrySelect.Unsupported";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>扫描上报到达：填入时间范围（首末均缺 = 如实标注不可用）。</summary>
    public void ApplyRange(string? first, string? last)
    {
        IsScanning = false;
        RangeText = (first, last) switch
        {
            (not null, not null) => $"{first} ~ {last}",
            (not null, null) => first!,
            (null, not null) => last!,
            _ => UnavailableText,
        };
    }

    void Set<T>(ref T field, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsScanning)));
        }
    }
}

/// <summary>
/// entry 选择对话框（压缩 change D3/D4）：目录列举型清单即时显示、流式列举型清单随
/// 扫描渐进出现；扫描在后台轮询上报，对话框关闭联动取消（句柄随取消释放）。
/// </summary>
public sealed class EntrySelectViewModel : INotifyPropertyChanged
{
    readonly LocalizationService _loc;
    readonly LogcoreSource _source;
    readonly CancellationToken _token;
    readonly ObservableCollection<EntryRowViewModel> _rows = [];

    EntryRowViewModel? _selected;
    bool _terminal;
    string _errorText = string.Empty;

    /// <summary>用户确认（参数为所选 entry 名）或取消（null）。</summary>
    public event Action<string?>? Finished;

    public event PropertyChangedEventHandler? PropertyChanged;

    public EntrySelectViewModel(
        LocalizationService localization,
        LogcoreSource source,
        LogcoreCompressedPlan compressed,
        CancellationToken token)
    {
        _loc = localization;
        _source = source;
        _token = token;
        EntryRowViewModel.UnavailableText = _loc["EntrySelect.Unavailable"];
        if (compressed.Listing == "Directory")
        {
            // 目录列举型：清单即时显示，时间范围随扫描上报渐进填充（压缩 D4）
            foreach (var entry in compressed.Entries)
            {
                _rows.Add(new EntryRowViewModel(
                    entry.Name, entry.Size, entry.Encrypted, entry.Supported,
                    EntryRowViewModel.UnavailableText, isScanning: true));
            }
        }
        StartScan();
    }

    public IReadOnlyList<EntryRowViewModel> Rows => _rows;

    public EntryRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!ReferenceEquals(_selected, value))
            {
                _selected = value;
                Changed();
                Changed(nameof(CanConfirm));
            }
        }
    }

    /// <summary>确认可用：已选中且可选（未加密、压缩方法受支持）。</summary>
    public bool CanConfirm => Selected is { Encrypted: false, Supported: true };

    public bool HasError => _errorText.Length > 0;

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            _errorText = value;
            Changed();
            Changed(nameof(HasError));
        }
    }

    public bool IsScanning => !_terminal;

    public string TitleText => _loc["EntrySelect.Title"];
    public string NameText => _loc["EntrySelect.Name"];
    public string SizeText => _loc["EntrySelect.Size"];
    public string RangeText => _loc["EntrySelect.TimeRange"];
    public string ConfirmText => _loc["EntrySelect.Confirm"];
    public string CancelText => _loc["EntrySelect.Cancel"];
    public string ScanningText => _loc["EntrySelect.Scanning"];

    /// <summary>语言切换：静态占位随语言刷新，已填入的扫描结果不动。</summary>
    public void OnLanguageChanged()
    {
        EntryRowViewModel.UnavailableText = _loc["EntrySelect.Unavailable"];
        Changed(nameof(TitleText));
        Changed(nameof(NameText));
        Changed(nameof(SizeText));
        Changed(nameof(RangeText));
        Changed(nameof(ConfirmText));
        Changed(nameof(CancelText));
        Changed(nameof(ScanningText));
    }

    public void Confirm()
    {
        if (CanConfirm && Selected is { } row)
        {
            Finished?.Invoke(row.Name);
        }
    }

    public void Cancel() => Finished?.Invoke(null);

    void StartScan()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                _source.BeginEntryScan();
            }
            catch (LogcoreException e)
            {
                PostError(e.Message);
                return;
            }
            catch (NotSupportedException)
            {
                PostError("logcore_begin_entry_scan missing");
                return;
            }
            while (!_token.IsCancellationRequested)
            {
                JsonElement[] events;
                try
                {
                    events = _source.PollScanEvents();
                }
                catch (Exception)
                {
                    // 句柄已释放（对话框关闭联动取消）：静默收尾
                    return;
                }
                if (events.Length > 0)
                {
                    Post(events);
                }
                if (_terminal)
                {
                    return;
                }
                await Task.Delay(100, CancellationToken.None);
            }
        }, CancellationToken.None);
    }

    void Post(JsonElement[] events)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var e in events)
            {
                var type = e.TryGetProperty("type", out var t) ? t.GetString() : null;
                switch (type)
                {
                    case "entry":
                    {
                        var name = e.GetProperty("name").GetString() ?? "";
                        var row = new EntryRowViewModel(
                            name,
                            e.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number
                                ? sz.GetUInt64() : 0,
                            encrypted: false,
                            supported: true,
                            EntryRowViewModel.UnavailableText,
                            isScanning: true);
                        _rows.Add(row);
                        ApplyRangeTo(row, e);
                        break;
                    }
                    case "range":
                    {
                        var name = e.GetProperty("name").GetString() ?? "";
                        var row = _rows.FirstOrDefault(r => r.Name == name);
                        if (row is not null)
                        {
                            ApplyRangeTo(row, e);
                        }
                        break;
                    }
                    case "error":
                    {
                        var message = e.TryGetProperty("message", out var m) ? m.GetString() : null;
                        ErrorText = message ?? _loc["EntrySelect.Scanning"];
                        break;
                    }
                    case "done":
                    case "cancelled":
                        _terminal = true;
                        foreach (var row in _rows.Where(r => r.IsScanning))
                        {
                            row.ApplyRange(null, null);
                        }
                        Changed(nameof(IsScanning));
                        return;
                }
            }
        });
    }

    static void ApplyRangeTo(EntryRowViewModel row, JsonElement e)
    {
        var first = ReadText(e, "first");
        var last = ReadText(e, "last");
        row.ApplyRange(first, last);
    }

    static string? ReadText(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    void PostError(string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ErrorText = message;
            _terminal = true;
            Changed(nameof(IsScanning));
        });
    }

    void Changed([System.Runtime.CompilerServices.CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
