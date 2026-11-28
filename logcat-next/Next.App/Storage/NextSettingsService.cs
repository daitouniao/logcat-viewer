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
/// </summary>
public sealed class NextSettingsService : ISettingsService
{
    readonly INextSettingsStore _store;

    public NextSettingsService(INextSettingsStore store)
    {
        _store = store;
        Value = store.Load() ?? new NextSettings { SchemaVersion = JsonNextSettingsStore.CurrentSchemaVersion };
        Value.RecentFiles ??= new List<string>();
        // 列宽记录字段级归一化：不可用只影响列宽，语言 / 主题 / 最近文件保留（design D4）
        var normalized = ColumnLayout.NormalizeStored(Value.ColumnWidths);
        Layout = new ColumnLayout(normalized);
        Value.ColumnWidths = normalized;
    }

    public NextSettings Value { get; }

    /// <summary>列宽布局（唯一列宽来源）：表头、分隔线与画布共用。</summary>
    public ColumnLayout Layout { get; }

    public string? Lang => Value.Lang;

    public string? Theme => Value.Theme;

    /// <summary>最近打开的文件路径（最近在前）；列表变化时触发 <see cref="RecentFilesChanged"/>。</summary>
    public IReadOnlyList<string> RecentFiles => Value.RecentFiles!;

    public event EventHandler? RecentFilesChanged;

    public static NextSettingsService Create(StorageRoots roots) =>
        new(roots.SessionOnly
            ? new InMemorySettingsStore()
            : new JsonNextSettingsStore(roots.SettingsPath!));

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

    /// <summary>记录一次列宽调整并落盘（拖拽结束 / 捕获丢失时调用，拖动过程不写盘）。</summary>
    public void SetColumnWidths(IReadOnlyList<double> widths)
    {
        Value.ColumnWidths = widths
            .Select(w => Math.Round(w, MidpointRounding.AwayFromZero))
            .ToArray();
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
        ColumnWidths = Value.ColumnWidths,
    });
}
