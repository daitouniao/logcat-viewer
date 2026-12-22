using System.Text.RegularExpressions;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 时间 → 行定位（dir-timeline 5.1）：沿 jump-to-hit 分页定位链路，取首个 ≥ 目标时刻的行；
/// 恰在两行之间取后一行；早于首条取首行、晚于末条取末行（钳制）。不改装载与过滤状态。
/// </summary>
public static partial class DirTimeLocator
{
    [GeneratedRegex(@"(\d{2})-(\d{2})[ T](\d{2}):(\d{2}):(\d{2})")]
    private static partial Regex TimePattern();

    const int PageSize = 1024;

    /// <summary>
    /// 定位首个 ≥ 目标时刻的行（秒粒度比较）。返回 0 基文档行号；
    /// 目标不可解析或无行返回 null（调用方仅打开不跳转）。
    /// </summary>
    public static long? LocateRow(IPageFetcher fetcher, long totalRows, string? targetTime)
    {
        if (fetcher is null || totalRows <= 0 || ParseTime(targetTime) is not { } target)
        {
            return null;
        }
        for (var start = 0L; start < totalRows; start += PageSize)
        {
            foreach (var row in fetcher.GetPage(start, PageSize))
            {
                if (ParseTime(row.Time) is { } value && Compare(value, target) >= 0)
                {
                    return row.Ord;
                }
            }
        }
        return totalRows - 1;   // 全部早于目标：钳制末行
    }

    /// <summary>解析 MM-dd HH:mm:ss（毫秒与多余后缀忽略）；不可解析返回 null。</summary>
    internal static (int Month, int Day, int Hour, int Minute, int Second)? ParseTime(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        var match = TimePattern().Match(text);
        return match.Success
            ? (int.Parse(match.Groups[1].Value),
                int.Parse(match.Groups[2].Value),
                int.Parse(match.Groups[3].Value),
                int.Parse(match.Groups[4].Value),
                int.Parse(match.Groups[5].Value))
            : null;
    }

    static int Compare((int, int, int, int, int) left, (int, int, int, int, int) right) =>
        left.CompareTo(right);
}
