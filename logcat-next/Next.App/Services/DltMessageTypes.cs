using Next.App.Storage;

namespace Next.App.Services;

/// <summary>DLT 四类消息类型（引擎类型名固定：log / app-trace / nw-trace / control）。</summary>
public enum DltMessageType
{
    Log,
    AppTrace,
    NwTrace,
    Control,
}

/// <summary>
/// 消息类型名与设置项的对应（本 change D9）：设置菜单四项、类型显示筛选载荷与文案键。
/// </summary>
public static class DltMessageTypes
{
    public static readonly IReadOnlyList<DltMessageType> All =
        [DltMessageType.Log, DltMessageType.AppTrace, DltMessageType.NwTrace, DltMessageType.Control];

    /// <summary>引擎类型名（过滤载荷取值）。</summary>
    public static string WireName(this DltMessageType type) => type switch
    {
        DltMessageType.Log => "log",
        DltMessageType.AppTrace => "app-trace",
        DltMessageType.NwTrace => "nw-trace",
        _ => "control",
    };

    /// <summary>设置菜单文案键。</summary>
    public static string LabelKey(this DltMessageType type) => type switch
    {
        DltMessageType.Log => "Dlt.Type.Log",
        DltMessageType.AppTrace => "Dlt.Type.AppTrace",
        DltMessageType.NwTrace => "Dlt.Type.NwTrace",
        _ => "Dlt.Type.Control",
    };

    public static bool IsEnabled(this DltTypeSettings settings, DltMessageType type) => type switch
    {
        DltMessageType.Log => settings.Log,
        DltMessageType.AppTrace => settings.AppTrace,
        DltMessageType.NwTrace => settings.NwTrace,
        _ => settings.Control,
    };

    /// <summary>全部已知类型名（类型显示筛选取全集用）。</summary>
    public static readonly string[] Names = ["log", "app-trace", "nw-trace", "control"];

    /// <summary>未勾选的类型名（宿主追加 `types` 排除条件用，顺序固定）。</summary>
    public static IReadOnlyList<string> UncheckedNames(DltTypeSettings settings) =>
        All.Where(type => !settings.IsEnabled(type)).Select(type => type.WireName()).ToArray();
}
