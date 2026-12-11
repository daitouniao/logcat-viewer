namespace Next.App.Services;

/// <summary>
/// 行右键菜单目标行的取值判定（design D4）：纯逻辑，无 UI 依赖。
/// 标签空白视为无标签；进程 / 线程号为负表示该源不提供（DLT 合成行为 -1）。
/// </summary>
public sealed record RowMenuTarget(string? Tag, int Pid, int Tid)
{
    /// <summary>标签非空才出现「按此 tag 过滤」。</summary>
    public bool HasTag => !string.IsNullOrWhiteSpace(Tag);

    /// <summary>进程号非负才出现「按此 PID 过滤」。</summary>
    public bool HasPid => Pid >= 0;

    /// <summary>线程号非负才出现「按此 TID 过滤」。</summary>
    public bool HasTid => Tid >= 0;

    /// <summary>可用的过滤维度，顺序固定为 tag → PID → TID。</summary>
    public IReadOnlyList<RowMenuFilterDimension> FilterDimensions
    {
        get
        {
            var dimensions = new List<RowMenuFilterDimension>(3);
            if (HasTag)
            {
                dimensions.Add(RowMenuFilterDimension.Tag);
            }
            if (HasPid)
            {
                dimensions.Add(RowMenuFilterDimension.Pid);
            }
            if (HasTid)
            {
                dimensions.Add(RowMenuFilterDimension.Tid);
            }
            return dimensions;
        }
    }

    /// <summary>该维度写入条件的取值文本：标签原样，PID / TID 用十进制（不补零、不加进制前缀）。</summary>
    public string ValueOf(RowMenuFilterDimension dimension) => dimension switch
    {
        RowMenuFilterDimension.Tag => Tag ?? "",
        RowMenuFilterDimension.Pid => Pid.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => Tid.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// 键盘唤出菜单的目标视图行：锚点 → 选择集首行 → 视口首行；无行可作用时返回 null。
    /// </summary>
    public static long? ResolveViewRow(
        long? anchor,
        bool anchorInSelection,
        long? firstSelectedRow,
        long firstVisibleRow,
        long totalRows)
    {
        if (totalRows <= 0)
        {
            return null;
        }
        var resolved = MarkTarget.Resolve(anchor, anchorInSelection, firstSelectedRow, firstVisibleRow);
        return resolved >= 0 && resolved < totalRows ? resolved : null;
    }
}
