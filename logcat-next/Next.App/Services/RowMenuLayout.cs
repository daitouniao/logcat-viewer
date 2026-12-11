namespace Next.App.Services;

/// <summary>日志区上下文菜单项种类（design D1）。</summary>
public enum RowMenuItemKind
{
    Separator,
    CopyOriginal,
    CopyAsTable,
    FilterByTag,
    FilterByPid,
    FilterByTid,
    ToggleMark,
    ViewDetail,
}

/// <summary>
/// 菜单项描述（design D1/D9）：文案键 + 模板参数 + 可用性。
/// 取值与行数只作为占位参数，不翻译；分隔符不带文案。
/// </summary>
public sealed record RowMenuItem(RowMenuItemKind Kind, string LabelKey, IReadOnlyList<object> Args, bool Enabled)
{
    /// <summary>分隔线。</summary>
    public static readonly RowMenuItem Separator = new(RowMenuItemKind.Separator, "", [], true);

    public bool IsSeparator => Kind == RowMenuItemKind.Separator;

    /// <summary>该维度对应的过滤项（非过滤项返回 false）。</summary>
    public bool TryFilterDimension(out RowMenuFilterDimension dimension)
    {
        switch (Kind)
        {
            case RowMenuItemKind.FilterByTag:
                dimension = RowMenuFilterDimension.Tag;
                return true;
            case RowMenuItemKind.FilterByPid:
                dimension = RowMenuFilterDimension.Pid;
                return true;
            case RowMenuItemKind.FilterByTid:
                dimension = RowMenuFilterDimension.Tid;
                return true;
            default:
                dimension = RowMenuFilterDimension.Tag;
                return false;
        }
    }
}

/// <summary>
/// 日志区上下文菜单组成（design D1/D6）：按目标行取值、门控与选中行数输出有序菜单项。
/// 取值缺失的项不出现（不是置灰），门控禁用项置灰，分隔符只在两侧都有项时出现。
/// </summary>
public static class RowMenuLayout
{
    public const string CopyOriginalKey = "Menu.CopyOriginal";
    public const string CopyAsTableKey = "Menu.CopyAsTable";
    public const string FilterByTagKey = "Menu.FilterByTag";
    public const string FilterByPidKey = "Menu.FilterByPid";
    public const string FilterByTidKey = "Menu.FilterByTid";
    public const string MarkKey = "Menu.Mark";
    public const string UnmarkKey = "Menu.Unmark";
    public const string ViewDetailKey = "Menu.ViewDetail";

    /// <summary>
    /// 组成菜单项：命中数据行（target 非空）时给出完整有序序列，未命中（留白）时只有两项复制。
    /// </summary>
    /// <param name="target">目标行取值；null = 未命中数据行（留白右键）。</param>
    /// <param name="textFilterEnabled">文本条件门控（过滤动作的可用性）。</param>
    /// <param name="marksEnabled">标记入口可用性（标记动作的可用性）。</param>
    /// <param name="targetMarked">目标行当前是否已标记（决定「标记」/「取消标记」）。</param>
    /// <param name="selectionCount">当前选中行数（两项复制的文案占位与可用性依据）。</param>
    public static IReadOnlyList<RowMenuItem> Build(
        RowMenuTarget? target,
        bool textFilterEnabled,
        bool marksEnabled,
        bool targetMarked,
        long selectionCount)
    {
        var canCopy = selectionCount > 0;
        var copyItems = new List<RowMenuItem>
        {
            new(RowMenuItemKind.CopyOriginal, CopyOriginalKey, [selectionCount], canCopy),
            new(RowMenuItemKind.CopyAsTable, CopyAsTableKey, [selectionCount], canCopy),
        };

        var groups = new List<IReadOnlyList<RowMenuItem>> { copyItems };
        if (target is { } row)
        {
            var filterItems = new List<RowMenuItem>(3);
            foreach (var dimension in row.FilterDimensions)
            {
                var (kind, key) = dimension switch
                {
                    RowMenuFilterDimension.Tag => (RowMenuItemKind.FilterByTag, FilterByTagKey),
                    RowMenuFilterDimension.Pid => (RowMenuItemKind.FilterByPid, FilterByPidKey),
                    _ => (RowMenuItemKind.FilterByTid, FilterByTidKey),
                };
                filterItems.Add(new RowMenuItem(kind, key, [row.ValueOf(dimension)], textFilterEnabled));
            }
            if (filterItems.Count > 0)
            {
                groups.Add(filterItems);
            }
            groups.Add(new List<RowMenuItem>
            {
                new(
                    RowMenuItemKind.ToggleMark,
                    targetMarked ? UnmarkKey : MarkKey,
                    [],
                    marksEnabled),
                new(RowMenuItemKind.ViewDetail, ViewDetailKey, [], true),
            });
        }

        var items = new List<RowMenuItem>();
        for (var i = 0; i < groups.Count; i++)
        {
            if (i > 0)
            {
                items.Add(RowMenuItem.Separator);
            }
            items.AddRange(groups[i]);
        }
        return items;
    }
}
