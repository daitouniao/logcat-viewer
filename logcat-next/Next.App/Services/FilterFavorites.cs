using System.Text;

namespace Next.App.Services;

/// <summary>过滤收藏的维度（spec next/filter-favorites）：Tag、正文、APID、CTID。</summary>
public enum FavoriteDimension
{
    /// <summary>Tag 条件。</summary>
    Tag,

    /// <summary>正文条件。</summary>
    Message,

    /// <summary>DLT APID 条件。</summary>
    Apid,

    /// <summary>DLT CTID 条件。</summary>
    Ctid,
}

/// <summary>
/// 过滤收藏纯逻辑（design D4/D6）：归一化、切换与长度上限。
/// 不依赖 Avalonia 与设置层，可直接单测；四个维度共用同一套规则。
/// </summary>
public static class FilterFavorites
{
    /// <summary>每类收藏的条数上限（spec 收藏列表的上限、顺序与去重）。</summary>
    public const int MaxPerDimension = 60;

    /// <summary>单条收藏值的 Unicode 标量上限（spec 收藏值的保存形态与长度上限）。</summary>
    public const int MaxValueScalars = 200;

    /// <summary>
    /// 读取归一化：去首尾空白、丢弃空值、大小写不敏感去重（保留最靠前的一条）、
    /// 单条按标量上限截断、整体截断到条数上限。
    /// </summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string?>? raw)
    {
        var result = new List<string>();
        if (raw is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in raw)
        {
            var value = NormalizeValue(item);
            if (value is null || !seen.Add(value))
            {
                continue;
            }
            result.Add(value);
            if (result.Count >= MaxPerDimension)
            {
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// 收藏值归一化：去首尾空白，超长按 Unicode 标量截断（保留原始大小写）；
    /// 空白值返回 null（不可收藏）。
    /// </summary>
    public static string? NormalizeValue(string? text)
    {
        if (text is null)
        {
            return null;
        }
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : Truncate(trimmed, MaxValueScalars);
    }

    /// <summary>
    /// 切换收藏：已存在（大小写不敏感）则移除该条，否则插到最前；
    /// 超过条数上限从尾部淘汰。返回新列表与本次是否新增。
    /// </summary>
    public static (IReadOnlyList<string> Items, bool Added) Toggle(IReadOnlyList<string>? current, string? text)
    {
        var items = new List<string>(current ?? []);
        var value = NormalizeValue(text);
        if (value is null)
        {
            return (items, false);
        }

        var index = items.FindIndex(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            items.RemoveAt(index);
            return (items, false);
        }

        items.Insert(0, value);
        while (items.Count > MaxPerDimension)
        {
            items.RemoveAt(items.Count - 1);
        }
        return (items, true);
    }

    /// <summary>按 Unicode 标量截断（不切开代理对）。</summary>
    public static string Truncate(string value, int maxScalars)
    {
        if (maxScalars <= 0)
        {
            return "";
        }

        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (count == maxScalars)
            {
                break;
            }
            builder.Append(rune);
            count++;
        }
        return count < maxScalars ? value : builder.ToString();
    }
}
