using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Next.App.Services;

/// <summary>关键词归一化结果：去重后的取值或超限原因键（design D9）。</summary>
public sealed record FilterNormalization(IReadOnlyList<string> Values, string? ErrorKey)
{
    public static readonly FilterNormalization Empty = new([], null);
}

/// <summary>
/// 正文条件归一化（design D9）：按 Unicode 空白切词（含全角空格与换行）、丢弃空词、
/// 按区域无关的大小写折叠去重；规模上限与 core 一致（16 条 / 2000 Unicode 标量）。
/// </summary>
public static class FilterKeywords
{
    public const int MaxValues = 16;
    public const int MaxScalars = 2000;

    public const string TooManyKeywords = "Filter.Reason.TooManyKeywords";
    public const string KeywordTooLong = "Filter.Reason.KeywordTooLong";

    public static FilterNormalization Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return FilterNormalization.Empty;
        }
        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in Split(text))
        {
            if (!seen.Add(Fold(word)))
            {
                continue;
            }
            if (CountScalars(word) > MaxScalars)
            {
                return new FilterNormalization([], KeywordTooLong);
            }
            values.Add(word);
            if (values.Count > MaxValues)
            {
                return new FilterNormalization([], TooManyKeywords);
            }
        }
        return new FilterNormalization(values, null);
    }

    /// <summary>按 Unicode 空白切词（含全角空格与换行），丢弃空词；不排序、不去重。</summary>
    public static IReadOnlyList<string> Split(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }
        var values = new List<string>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var boundary = i == text.Length || char.IsWhiteSpace(text[i]);
            if (!boundary)
            {
                if (start < 0)
                {
                    start = i;
                }
                continue;
            }
            if (start < 0)
            {
                continue;
            }
            values.Add(text[start..i]);
            start = -1;
        }
        return values;
    }

    /// <summary>
    /// 查询载荷（design D9/D6）：正文子串、任一命中、大小写不敏感；「仅看标记」开启时
    /// 追加顶层 <c>markedOnly</c>，与正文条件按 core 的 AND 语义组合。
    /// </summary>
    public static string BuildPayload(IReadOnlyList<string> values, bool markedOnly = false)
    {
        var root = new JsonObject();
        if (values.Count > 0)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                array.Add(value);
            }
            root["msg"] = new JsonObject
            {
                ["values"] = array,
                ["op"] = "or",
                ["case"] = false,
            };
        }
        if (markedOnly)
        {
            root["markedOnly"] = true;
        }
        return root.ToJsonString();
    }

    /// <summary>区域无关的大小写折叠键：去重与「相同关键词集合」判定共用。</summary>
    public static string Fold(string value) => value.ToUpperInvariant();

    /// <summary>关键词集合等价（忽略顺序与大小写）。</summary>
    public static bool SameValues(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        var set = new HashSet<string>(right.Select(Fold), StringComparer.Ordinal);
        return left.All(value => set.Contains(Fold(value)));
    }

    static int CountScalars(string value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
        }
        return count;
    }
}

/// <summary>过滤耗时展示（design D11）：&lt;1 ms 显示小于一毫秒；&lt;1 s 整数毫秒；其余一位小数秒。</summary>
public static class FilterDuration
{
    public static string Format(TimeSpan elapsed, Func<string, string> localize)
    {
        var milliseconds = elapsed.TotalMilliseconds;
        if (milliseconds < 1)
        {
            return localize("Filter.Duration.SubMillisecond");
        }
        if (milliseconds < 1000)
        {
            return string.Format(CultureInfo.CurrentCulture, localize("Filter.Duration.Milliseconds"), (long)milliseconds);
        }
        return string.Format(CultureInfo.CurrentCulture, localize("Filter.Duration.Seconds"), elapsed.TotalSeconds);
    }
}
