using Next.App.Services;

namespace Next.App.Storage;

/// <summary>语言设置消费者需要的最小接口，便于本地化测试注入假实现。</summary>
public interface ISettingsService
{
    string? Lang { get; }
    void SetLanguage(string langCode);
}

/// <summary>
/// 设置层的单一写入入口（design D6）：内存模型是权威值，任何一项修改都整体落盘，
/// 保证语言与主题互不覆盖；保存失败时当次运行仍按内存值生效。
/// 列宽按源格式各成一套（本 change D2）：旧版全局记录只读迁移为 Logcat 套初值，
/// 不改写旧键位置。
/// </summary>
public sealed class NextSettingsService : ISettingsService
{
    /// <summary>logcat 源在描述符格式轴上的取值（迁移目标套）。</summary>
    public const string LogcatFormat = "Logcat";

    readonly INextSettingsStore _store;
    readonly Dictionary<string, ColumnLayout> _layouts = new(StringComparer.Ordinal);

    public NextSettingsService(INextSettingsStore store)
    {
        _store = store;
        Value = store.Load() ?? new NextSettings { SchemaVersion = JsonNextSettingsStore.CurrentSchemaVersion };
        Value.RecentFiles ??= new List<string>();
        Value.ColumnWidthsByFormat ??= new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        Value.HiddenColumnsByFormat ??= new Dictionary<string, List<string>>(StringComparer.Ordinal);
        Value.DltTypes ??= new DltTypeSettings();
        Value.Favorites ??= new FavoriteSettings();
        Value.FilterByFormat ??= new Dictionary<string, FilterSnapshotSettings>(StringComparer.Ordinal);
        // 旧版全局列宽只读迁移：仅当按格式记录尚无 Logcat 套时作为初值（spec 迁移场景）
        if (Value.ColumnWidths is { Length: > 0 } legacy
            && legacy.All(width => width > 0)
            && !Value.ColumnWidthsByFormat.ContainsKey(LogcatFormat)
            && JsonNextSettingsStore.LegacyWidthOrder(LogcatFormat) is { } order
            && order.Length == legacy.Length)
        {
            var migrated = new Dictionary<string, double>(StringComparer.Ordinal);
            for (var i = 0; i < order.Length; i++)
            {
                migrated[order[i]] = legacy[i];
            }
            Value.ColumnWidthsByFormat[LogcatFormat] = migrated;
        }
    }

    public NextSettings Value { get; }

    public string? Lang => Value.Lang;

    public string? Theme => Value.Theme;

    /// <summary>文件代理配置；缺失按空配置处理（消费者按关闭模式工作）。</summary>
    public FileProxySettings? FileProxy => Value.FileProxy;

    /// <summary>主窗口几何设置，缺失或损坏为 null（消费者按缺省几何启动）。</summary>
    public WindowGeometrySettings? WindowGeometry => Value.WindowGeometry;

    /// <summary>日志字号档位；缺失或非法按缺省 10。</summary>
    public int LogFontSize => Value.LogFontSize ?? LogFontSizes.Default;

    /// <summary>记录主窗口几何并落盘（仅在关闭时调用一次，design D2）。</summary>
    public void SetWindowGeometry(WindowGeometrySettings? geometry)
    {
        Value.WindowGeometry = geometry;
        Persist();
    }

    /// <summary>切换日志字号并落盘；非五档值忽略。</summary>
    public void SetLogFontSize(int size)
    {
        if (!LogFontSizes.IsAllowed(size))
        {
            return;
        }
        Value.LogFontSize = size;
        Persist();
    }

    /// <summary>
    /// 某维度的过滤收藏（最近在前，design D4/D6）：只读视图，缺失按空列表处理。
    /// </summary>
    public IReadOnlyList<string> FavoritesFor(FavoriteDimension dimension)
    {
        var favorites = Value.Favorites!;
        var list = dimension switch
        {
            FavoriteDimension.Tag => favorites.Tag,
            FavoriteDimension.Message => favorites.Message,
            FavoriteDimension.Apid => favorites.Apid,
            _ => favorites.Ctid,
        };
        return list ?? [];
    }

    /// <summary>
    /// 切换某维度的收藏：以输入文本 trim 后的值为准，已存在（大小写不敏感）则移除、
    /// 否则新增到最前；每次变更整体落盘。返回本次是否新增（空文本不改动列表）。
    /// </summary>
    public bool ToggleFavorite(FavoriteDimension dimension, string? text)
    {
        var value = FilterFavorites.NormalizeValue(text);
        if (value is null)
        {
            return false;
        }

        var (items, added) = FilterFavorites.Toggle(FavoritesFor(dimension), value);
        SetFavorites(dimension, items);
        return added;
    }

    /// <summary>清空某维度的收藏并落盘（其余维度不受影响）。</summary>
    public void ClearFavorites(FavoriteDimension dimension)
    {
        SetFavorites(dimension, []);
    }

    void SetFavorites(FavoriteDimension dimension, IReadOnlyList<string> items)
    {
        var favorites = Value.Favorites!;
        var list = items.ToList();
        switch (dimension)
        {
            case FavoriteDimension.Tag:
                favorites.Tag = list;
                break;
            case FavoriteDimension.Message:
                favorites.Message = list;
                break;
            case FavoriteDimension.Apid:
                favorites.Apid = list;
                break;
            default:
                favorites.Ctid = list;
                break;
        }
        Persist();
    }

    /// <summary>最近打开的文件路径（最近在前）；列表变化时触发 <see cref="RecentFilesChanged"/>。</summary>
    public IReadOnlyList<string> RecentFiles => Value.RecentFiles!;

    public event EventHandler? RecentFilesChanged;

    public static NextSettingsService Create(StorageRoots roots) =>
        new(roots.SessionOnly
            ? new InMemorySettingsStore()
            : new JsonNextSettingsStore(roots.SettingsPath!));

    /// <summary>
    /// 取某源格式的列宽布局：按该格式持久化记录建（不可用回退该格式默认宽）；
    /// 数据列 id 序列由调用方按描述符列集给出（正文列除外）。
    /// </summary>
    public ColumnLayout LayoutFor(string format, IReadOnlyList<string> dataColumnIds, bool includeMessage = true)
    {
        ArgumentNullException.ThrowIfNull(dataColumnIds);
        var key = string.IsNullOrWhiteSpace(format) ? LogcatFormat : format;
        Dictionary<string, double>? stored = null;
        Value.ColumnWidthsByFormat?.TryGetValue(key, out stored);
        // 布局实例按列集缓存：同格式的拖拽宽度在会话内延续，落盘交给 SetColumnWidths
        if (_layouts.TryGetValue(key, out var existing)
            && existing.HasMessage == includeMessage
            && SameColumns(existing, dataColumnIds))
        {
            return existing;
        }
        var layout = new ColumnLayout(dataColumnIds, stored, includeMessage);
        _layouts[key] = layout;
        return layout;
    }

    /// <summary>某源格式的被隐藏列标识（无记录时为空：调用方按描述符缺省可见列决定）。</summary>
    public IReadOnlyList<string> HiddenColumnsFor(string format) =>
        Value.HiddenColumnsByFormat is { } map
        && map.TryGetValue(Key(format), out var hidden)
            ? hidden
            : [];

    /// <summary>该源格式是否已有显隐记录（有记录时以记录为准，不再取缺省可见列）。</summary>
    public bool HasHiddenColumns(string format) =>
        Value.HiddenColumnsByFormat?.ContainsKey(Key(format)) == true;

    /// <summary>记录某源格式的隐藏列集合并落盘（显隐变化即时持久化）。</summary>
    public void SetHiddenColumns(string format, IEnumerable<string> hidden)
    {
        Value.HiddenColumnsByFormat![Key(format)] = hidden
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Persist();
    }

    /// <summary>DLT 消息类型勾选（缺失按全勾选）。</summary>
    public DltTypeSettings DltTypes => Value.DltTypes ??= new DltTypeSettings();

    /// <summary>切换某一类消息类型的显示勾选并落盘。</summary>
    public void SetDltType(DltMessageType type, bool enabled)
    {
        var settings = DltTypes;
        switch (type)
        {
            case DltMessageType.Log:
                settings.Log = enabled;
                break;
            case DltMessageType.AppTrace:
                settings.AppTrace = enabled;
                break;
            case DltMessageType.NwTrace:
                settings.NwTrace = enabled;
                break;
            default:
                settings.Control = enabled;
                break;
        }
        Persist();
    }

    /// <summary>某类消息类型当前是否勾选显示。</summary>
    public bool IsDltTypeEnabled(DltMessageType type) => DltTypes.IsEnabled(type);

    static string Key(string format) => string.IsNullOrWhiteSpace(format) ? LogcatFormat : format;

    static bool SameColumns(ColumnLayout layout, IReadOnlyList<string> dataColumnIds)
    {
        if (layout.ColumnIds.Count != dataColumnIds.Count + 1)
        {
            return false;
        }
        for (var i = 1; i < layout.ColumnIds.Count; i++)
        {
            if (layout.ColumnIds[i] != dataColumnIds[i - 1])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>某源格式的过滤快照；无记录（含已清除）时返回 null，调用方按未设置过滤处理。</summary>
    public FilterSnapshotSettings? FilterStateFor(string format) =>
        Value.FilterByFormat is { } map && map.TryGetValue(Key(format), out var snapshot)
            ? snapshot
            : null;

    /// <summary>
    /// 记录某源格式的过滤快照并整体落盘（本 change D1/D2）：空快照等价于清除该格式记录，
    /// 无实际变化时不写盘；其他设置项不受影响。
    /// </summary>
    public void SetFilterState(string format, FilterSnapshotSettings? snapshot)
    {
        Value.FilterByFormat ??= new Dictionary<string, FilterSnapshotSettings>(StringComparer.Ordinal);
        var key = Key(format);
        if (snapshot is null || snapshot.IsEmpty)
        {
            if (!Value.FilterByFormat.Remove(key))
            {
                return;
            }
        }
        else
        {
            Value.FilterByFormat[key] = snapshot;
        }
        Persist();
    }

    /// <summary>
    /// 记录某源格式一次列宽调整并落盘（拖拽结束 / 捕获丢失时调用，拖动过程不写盘）。
    /// 按列标识写入（本 change D8）。
    /// </summary>
    public void SetColumnWidths(string format, IReadOnlyDictionary<string, double> widths)
    {
        Value.ColumnWidthsByFormat![Key(format)] = widths.ToDictionary(
            pair => pair.Key,
            pair => Math.Round(pair.Value, MidpointRounding.AwayFromZero),
            StringComparer.Ordinal);
        Persist();
    }

    public void SetLanguage(string langCode)
    {
        Value.Lang = langCode;
        Persist();
    }

    public void SetTheme(string theme)
    {
        Value.Theme = theme;
        Persist();
    }

    /// <summary>整体替换文件代理配置并落盘；其他设置项保持不变。</summary>
    public void SetFileProxy(FileProxySettings? settings)
    {
        Value.FileProxy = settings;
        Persist();
    }

    /// <summary>
    /// 记录一次成功打开：大小写不敏感去重、移到最前并保留本次文本、超过上限从尾部淘汰，
    /// 随后整体落盘并通知界面（design D2/D3/D10）。
    /// </summary>
    public void AddRecentFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var list = Value.RecentFiles!;
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        while (list.Count > RecentFilesList.MaxCount)
        {
            list.RemoveAt(list.Count - 1);
        }

        Persist();
        RecentFilesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 移除指定条目（大小写不敏感，未命中的忽略），用于清理已删除或装载失败的文件；
    /// 有实际变化时整体落盘并通知界面。
    /// </summary>
    public void RemoveRecentFiles(IEnumerable<string> paths)
    {
        var targets = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0)
        {
            return;
        }

        if (Value.RecentFiles!.RemoveAll(targets.Contains) == 0)
        {
            return;
        }

        Persist();
        RecentFilesChanged?.Invoke(this, EventArgs.Empty);
    }

    void Persist() => _store.Save(new NextSettings
    {
        SchemaVersion = JsonNextSettingsStore.CurrentSchemaVersion,
        Lang = Value.Lang,
        Theme = Value.Theme,
        RecentFiles = Value.RecentFiles,
        ColumnWidthsByFormat = Value.ColumnWidthsByFormat,
        HiddenColumnsByFormat = Value.HiddenColumnsByFormat,
        DltTypes = Value.DltTypes,
        FileProxy = Value.FileProxy,
        Favorites = Value.Favorites,
        WindowGeometry = Value.WindowGeometry,
        LogFontSize = Value.LogFontSize,
        FilterByFormat = Value.FilterByFormat,
    });
}
