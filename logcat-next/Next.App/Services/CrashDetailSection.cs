using System.ComponentModel;
using Next.App.Localization;

namespace Next.App.Services;

/// <summary>详情窗口的崩溃原始数据；非崩溃为 null。</summary>
public sealed record CrashDetailInfo(byte CrashKind, string? ExceptionType, string? Package);

/// <summary>
/// 「完整记录」窗口顶部崩溃信息区（design D5/D6）：只做取文案与语言变更通知，
/// 不依赖 Avalonia，便于在无窗体条件下测试语言切换与退订。
/// </summary>
public sealed class CrashDetailSection : IDisposable
{
    readonly LocalizationService _localization;
    readonly CrashDetailInfo? _info;
    bool _subscribed;

    public CrashDetailSection(CrashDetailInfo? info, LocalizationService localization)
    {
        _info = info;
        _localization = localization;
    }

    /// <summary>语言变更（或首次订阅后的变化）时触发，窗口据此重设文本。</summary>
    public event Action? Changed;

    public bool IsVisible => _info is not null;

    public string KindCaption => _localization["Detail.Crash.Kind"];

    public string ExceptionCaption => _localization["Detail.Crash.Exception"];

    public string PackageCaption => _localization["Detail.Crash.Package"];

    /// <summary>本地化类别名：Java 崩溃 / 原生崩溃 / ANR / Tombstone / 未知崩溃。</summary>
    public string KindLabel => _info is null
        ? ""
        : _localization[CrashBadge.CategoryKey(CrashBadge.FromKind(_info.CrashKind))];

    public string ExceptionText => Resolve(_info?.ExceptionType);

    public string PackageText => Resolve(_info?.Package);

    public void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }
        _subscribed = true;
        _localization.PropertyChanged += OnLocalizationChanged;
    }

    public void Dispose()
    {
        if (!_subscribed)
        {
            return;
        }
        _subscribed = false;
        _localization.PropertyChanged -= OnLocalizationChanged;
    }

    void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke();

    string Resolve(string? value) =>
        string.IsNullOrWhiteSpace(value) ? _localization["Crash.Value.Unavailable"] : value;
}
