using System.Globalization;
using System.Text.Json.Nodes;

namespace Next.App.Services;

/// <summary>出错条件字段：用于状态栏原因与输入框红框。</summary>
public enum FilterField
{
    None,
    Message,
    Tag,
    Pid,
    Tid,
    Minute,
}

/// <summary>过滤行的原始输入（design D2/D3）：保留用户原文，归一化在 <see cref="FilterConditions.Parse"/> 完成。</summary>
public sealed record FilterInputs(
    string Message,
    string Pid,
    string Tid,
    string Tag,
    string Minute,
    int LevelMask,
    bool MarkedOnly);

/// <summary>归一化后的完整过滤条件；空集合表示该维度未启用。</summary>
public sealed record FilterConditionSet(
    IReadOnlyList<string> Message,
    IReadOnlyList<int> Pids,
    IReadOnlyList<int> Tids,
    IReadOnlyList<int> Minutes,
    IReadOnlyList<string> Tags,
    int LevelMask,
    bool MarkedOnly)
{
    public bool IsEmpty =>
        Message.Count == 0
        && Pids.Count == 0
        && Tids.Count == 0
        && Minutes.Count == 0
        && Tags.Count == 0
        && LevelMask == 0
        && !MarkedOnly;

    /// <summary>查询载荷（design D2）：空维度省略键，Tag 固定子串 / 任一 / 忽略大小写。</summary>
    public string BuildPayload()
    {
        var root = new JsonObject();

        if (LevelMask != 0)
        {
            var levels = new JsonArray();
            foreach (var code in FilterConditions.CodesForMask(LevelMask))
            {
                levels.Add(code);
            }
            root["levels"] = levels;
        }
        if (Pids.Count > 0)
        {
            root["pids"] = ValuesObject(Pids);
        }
        if (Tids.Count > 0)
        {
            root["tids"] = ValuesObject(Tids);
        }
        if (Minutes.Count > 0)
        {
            var minutes = new JsonArray();
            foreach (var minute in Minutes)
            {
                minutes.Add(minute);
            }
            root["minutes"] = minutes;
        }
        if (Tags.Count > 0)
        {
            root["tags"] = new JsonObject
            {
                ["values"] = StringArray(Tags),
                ["match"] = "substring",
                ["op"] = "or",
            };
        }
        if (Message.Count > 0)
        {
            root["msg"] = new JsonObject
            {
                ["values"] = StringArray(Message),
                ["op"] = "or",
            };
        }
        if (MarkedOnly)
        {
            root["markedOnly"] = true;
        }
        return root.ToJsonString();
    }

    /// <summary>条件等价（design D4）：数值集合已排序，文本按区域无关大小写折叠比较。</summary>
    public bool SameAs(FilterConditionSet other)
    {
        if (LevelMask != other.LevelMask || MarkedOnly != other.MarkedOnly)
        {
            return false;
        }
        return Pids.SequenceEqual(other.Pids)
            && Tids.SequenceEqual(other.Tids)
            && Minutes.SequenceEqual(other.Minutes)
            && FilterKeywords.SameValues(Message, other.Message)
            && FilterKeywords.SameValues(Tags, other.Tags);
    }

    static JsonObject ValuesObject(IReadOnlyList<int> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }
        return new JsonObject { ["values"] = array };
    }

    static JsonArray StringArray(IReadOnlyList<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }
        return array;
    }
}

/// <summary>归一化结果：成功给条件集，失败给原因键与字段。</summary>
public sealed record FilterParseResult(FilterConditionSet? Conditions, string? ErrorKey, FilterField ErrorField)
{
    public static FilterParseResult Ok(FilterConditionSet conditions) => new(conditions, null, FilterField.None);

    public static FilterParseResult Fail(string errorKey, FilterField field) => new(null, errorKey, field);
}

/// <summary>级别目录（design D2）：码 1–7 对应 V/D/I/W/E/F/A，全称为固定英文术语。</summary>
public sealed record FilterLevel(int Code, string Letter, string Name)
{
    public string Label => $"{Letter} {Name}";
}

/// <summary>
/// 结构化过滤条件（design D2/D3/D4）：空白切词、数值校验、级别位掩码、载荷与等价判定。
/// 纯逻辑，无 UI 依赖，便于单测。
/// </summary>
public static class FilterConditions
{
    public const int AllLevelsMask = 0x7F;

    public const string PidInvalid = "Filter.Reason.PidInvalid";
    public const string TidInvalid = "Filter.Reason.TidInvalid";
    public const string MinuteInvalid = "Filter.Reason.MinuteInvalid";
    public const string MinuteOutOfRange = "Filter.Reason.MinuteOutOfRange";

    public static readonly IReadOnlyList<FilterLevel> Levels =
    [
        new(1, "V", "Verbose"),
        new(2, "D", "Debug"),
        new(3, "I", "Info"),
        new(4, "W", "Warn"),
        new(5, "E", "Error"),
        new(6, "F", "Fatal"),
        new(7, "A", "Assert"),
    ];

    /// <summary>解析全部条件；任一维度非法即整体失败，不产生部分条件。</summary>
    public static FilterParseResult Parse(FilterInputs inputs)
    {
        var message = FilterKeywords.Normalize(inputs.Message);
        if (message.ErrorKey is not null)
        {
            return FilterParseResult.Fail(message.ErrorKey, FilterField.Message);
        }

        var tags = FilterKeywords.Normalize(inputs.Tag);
        if (tags.ErrorKey is not null)
        {
            return FilterParseResult.Fail(tags.ErrorKey, FilterField.Tag);
        }

        if (!TryParseIntegers(inputs.Pid, 0, int.MaxValue, PidInvalid, null, FilterField.Pid,
                out var pids, out var error))
        {
            return error!;
        }
        if (!TryParseIntegers(inputs.Tid, 0, int.MaxValue, TidInvalid, null, FilterField.Tid,
                out var tids, out error))
        {
            return error!;
        }
        if (!TryParseIntegers(inputs.Minute, 0, 59, MinuteInvalid, MinuteOutOfRange, FilterField.Minute,
                out var minutes, out error))
        {
            return error!;
        }

        var levels = inputs.LevelMask & AllLevelsMask;
        if (levels == AllLevelsMask)
        {
            levels = 0;
        }
        return FilterParseResult.Ok(new FilterConditionSet(
            message.Values, pids, tids, minutes, tags.Values, levels, inputs.MarkedOnly));
    }

    /// <summary>码 1–7 对应的位；越界返回 0。</summary>
    public static int MaskForCode(int code) => code is >= 1 and <= 7 ? 1 << (code - 1) : 0;

    /// <summary>位掩码展开为升序级别码。</summary>
    public static IReadOnlyList<int> CodesForMask(int mask)
    {
        var codes = new List<int>();
        foreach (var level in Levels)
        {
            if ((mask & MaskForCode(level.Code)) != 0)
            {
                codes.Add(level.Code);
            }
        }
        return codes;
    }

    /// <summary>级别条件是否启用：空集或全集视为未启用。</summary>
    public static bool IsLevelEnabled(int mask) => mask != 0 && mask != AllLevelsMask;

    /// <summary>已选级别摘要（英文全称，固定术语）；未启用返回空串。</summary>
    public static string LevelSummary(int mask)
    {
        if (!IsLevelEnabled(mask))
        {
            return "";
        }
        return string.Join(", ", Levels
            .Where(level => (mask & MaskForCode(level.Code)) != 0)
            .Select(level => level.Label));
    }

    static bool TryParseIntegers(
        string? text,
        int min,
        int max,
        string invalidKey,
        string? rangeKey,
        FilterField field,
        out IReadOnlyList<int> values,
        out FilterParseResult? error)
    {
        var parsed = new HashSet<int>();
        foreach (var token in FilterKeywords.Split(text))
        {
            if (!IsAsciiDigits(token))
            {
                values = [];
                error = FilterParseResult.Fail(invalidKey, field);
                return false;
            }
            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                values = [];
                error = FilterParseResult.Fail(invalidKey, field);
                return false;
            }
            if (value < min || value > max)
            {
                values = [];
                error = FilterParseResult.Fail(rangeKey ?? invalidKey, field);
                return false;
            }
            parsed.Add(value);
        }

        values = parsed.Order().ToArray();
        error = null;
        return true;
    }

    static bool IsAsciiDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }
        foreach (var c in value)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }
        return true;
    }
}
