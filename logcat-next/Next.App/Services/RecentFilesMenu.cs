using System.Text;

namespace Next.App.Services;

/// <summary>最近文件菜单的一行：显示文本（可能中部省略）与完整路径（tooltip / 打开用）。</summary>
public sealed record RecentFileMenuEntry(string DisplayText, string FullPath);

/// <summary>
/// 最近文件子菜单的构建结果：可显示条目、需要移除的本地失效路径与子菜单是否可用。
/// </summary>
public sealed record RecentFilesMenuModel(
    IReadOnlyList<RecentFileMenuEntry> Entries,
    IReadOnlyList<string> MissingLocalPaths,
    bool IsEnabled);

/// <summary>菜单宽度与省略预算的同源推导结果（design D4）。</summary>
public sealed record RecentMenuWidthLayout(
    int MenuMaxWidth,
    int HeaderMaxWidth,
    int DisplayWidthBudget);

/// <summary>
/// 最近文件菜单的展示规则（design D5/D6/D7，经 next-recent-menu-fit 修订）：
/// 本地缺失条目上报移除、网络路径不探测、按显示宽度预算尾部优先中部省略、
/// 可见集合为空则禁用。无 UI 依赖，便于单测。
/// </summary>
public static class RecentFilesMenu
{
    /// <summary>菜单最小逻辑宽度；屏幕更窄时让位于屏幕边界。</summary>
    public const int MinMenuWidth = 260;

    /// <summary>省略预算的保守下限（显示宽度单位）。</summary>
    public const int MinDisplayWidthBudget = 12;

    const double NarrowCharPixelWidth = 7.0;
    const double HeaderHorizontalPadding = 24.0;

    /// <summary>默认预算由默认布局推导，避免散落魔法数。</summary>
    public static int DefaultDisplayWidthBudget =>
        DeriveLayout(720.0, 900.0).DisplayWidthBudget;

    /// <summary>
    /// 估算显示宽度：窄字符记 1，中文/全角/假名/emoji 等宽字符记 2。
    /// </summary>
    public static int EstimateDisplayWidth(string text)
    {
        var total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            total += IsWideRune(rune) ? 2 : 1;
        }
        return total;
    }

    /// <summary>
    /// 由主窗可用宽度与屏幕边界上限同源推导菜单限宽与省略预算（design D4）。
    /// 预算随可用宽度单调（到上限后持平），带保守下限，菜单宽度绝不越出屏幕边界上限。
    /// </summary>
    public static RecentMenuWidthLayout DeriveLayout(
        double availableWidth,
        double screenBoundMaxWidth,
        double narrowCharPixelWidth = NarrowCharPixelWidth,
        double headerHorizontalPadding = HeaderHorizontalPadding)
    {
        var cap = Math.Max(1.0, screenBoundMaxWidth);
        var floor = Math.Min(MinMenuWidth, cap);
        var width = Math.Clamp(double.IsFinite(availableWidth) ? availableWidth : floor, floor, Math.Max(floor, cap));
        var header = Math.Max(1.0, width - Math.Max(0.0, headerHorizontalPadding));
        var unit = Math.Max(1.0, narrowCharPixelWidth);
        var budget = Math.Max(MinDisplayWidthBudget, (int)Math.Floor(header / unit));
        return new RecentMenuWidthLayout((int)Math.Round(width), (int)Math.Round(header), budget);
    }

    /// <summary>
    /// 构建菜单模型；budget &lt;= 0 时取默认宽度预算，measure 为空时取加权宽度估算。
    /// </summary>
    public static RecentFilesMenuModel Build(
        IEnumerable<string> paths,
        Func<string, bool> exists,
        int displayWidthBudget = 0,
        Func<string, int>? measure = null)
    {
        var budget = displayWidthBudget <= 0 ? DefaultDisplayWidthBudget : displayWidthBudget;
        var entries = new List<RecentFileMenuEntry>();
        var missing = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }
            if (!IsNetworkPath(path))
            {
                if (!SafeExists(path, exists))
                {
                    missing.Add(path);
                    continue;
                }
            }
            entries.Add(new RecentFileMenuEntry(ElideMiddle(path, budget, measure), path));
        }
        return new RecentFilesMenuModel(entries, missing, entries.Count > 0);
    }

    /// <summary>UNC 网络路径（`\\` 开头）不做存在性探测。</summary>
    public static bool IsNetworkPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// 以显示宽度预算做尾部优先的中部省略：完整文件名（含扩展名）&gt; 末级目录 &gt; 头部盘符/共享根；
    /// 预算不足容纳完整文件名时保留文件名末段与扩展名。不超限原样返回。
    /// </summary>
    public static string ElideMiddle(string text, int displayWidthBudget, Func<string, int>? measure = null)
    {
        measure ??= EstimateDisplayWidth;
        if (displayWidthBudget <= 0)
        {
            return string.Empty;
        }
        if (measure(text) <= displayWidthBudget)
        {
            return text;
        }

        var ellipsisWidth = Math.Max(1, measure("…"));
        var tailBudget = displayWidthBudget - ellipsisWidth;
        if (tailBudget <= 0)
        {
            return "…";
        }

        var sepIndex = text.LastIndexOfAny(['\\', '/']);
        var prefix = sepIndex >= 0 ? text[..(sepIndex + 1)] : string.Empty;
        var name = sepIndex >= 0 ? text[(sepIndex + 1)..] : text;

        var withParent = string.Empty;
        if (sepIndex > 0)
        {
            var parentPrefix = prefix[..^1];
            var parentSep = parentPrefix.LastIndexOfAny(['\\', '/']);
            var parent = parentSep >= 0 ? parentPrefix[(parentSep + 1)..] : parentPrefix;
            if (parent.Length > 0)
            {
                withParent = parent + text[sepIndex] + name;
            }
        }

        string tail;
        if (withParent.Length > 0 && measure(withParent) <= tailBudget)
        {
            tail = withParent;
        }
        else if (measure(name) <= tailBudget)
        {
            tail = name;
        }
        else
        {
            tail = ElideFileNameTail(name, tailBudget, measure);
        }

        var headBudget = displayWidthBudget - ellipsisWidth - measure(tail);
        var head = headBudget > 0 ? TakeByDisplayWidth(prefix, headBudget, measure) : string.Empty;
        return head + "…" + tail;
    }

    static string ElideFileNameTail(string name, int budget, Func<string, int> measure)
    {
        var dot = name.LastIndexOf('.');
        var ext = dot > 0 ? name[dot..] : string.Empty;
        if (ext.Length == 0 || measure(ext) > budget)
        {
            return TakeByDisplayWidthFromEnd(name, budget, measure);
        }

        var body = name[..dot];
        var bodyBudget = budget - measure(ext);
        var tailBody = bodyBudget > 0 ? TakeByDisplayWidthFromEnd(body, bodyBudget, measure) : string.Empty;
        return tailBody + ext;
    }

    static string TakeByDisplayWidth(string text, int budget, Func<string, int> measure)
    {
        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var piece = rune.ToString();
            var width = Math.Max(0, measure(piece));
            if (used + width > budget)
            {
                break;
            }
            sb.Append(piece);
            used += width;
        }
        return sb.ToString();
    }

    static string TakeByDisplayWidthFromEnd(string text, int budget, Func<string, int> measure)
    {
        var pieces = new List<string>();
        var used = 0;
        foreach (var rune in text.EnumerateRunes().Reverse())
        {
            var piece = rune.ToString();
            var width = Math.Max(0, measure(piece));
            if (used + width > budget)
            {
                break;
            }
            pieces.Add(piece);
            used += width;
        }
        pieces.Reverse();
        return string.Concat(pieces);
    }

    static bool SafeExists(string path, Func<string, bool> exists)
    {
        try
        {
            return exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    static bool IsWideRune(Rune rune)
    {
        var cp = rune.Value;
        return cp is >= 0x1100 and <= 0x115F
            or 0x2329 or 0x232A
            or (>= 0x2E80 and <= 0xA4CF and not 0x303F)
            or (>= 0xAC00 and <= 0xD7A3)
            or (>= 0xF900 and <= 0xFAFF)
            or (>= 0xFE10 and <= 0xFE19)
            or (>= 0xFE30 and <= 0xFE6F)
            or (>= 0xFF00 and <= 0xFF60)
            or (>= 0xFFE0 and <= 0xFFE6)
            or (>= 0x1F300 and <= 0x1FAFF);
    }
}
