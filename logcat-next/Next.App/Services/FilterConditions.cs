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
    Ecu,
    Session,
    Mcnt,
    Noar,
    Type,
    Subtype,
    Apid,
    Ctid,
    TimeFrom,
    TimeTo,

    /// <summary>起止倒置：起止两个输入同时标红。</summary>
    TimeRange,
}

/// <summary>
/// 文本维度（Tag / 正文）的语义选项（design D12）：组合方式、区分大小写、排除。
/// 缺省与旧壳对齐：任一命中（or）、忽略大小写、不排除；应用重启后回缺省。
/// </summary>
public sealed record FilterTextOptions(bool AllValues = false, bool CaseSensitive = false, bool Exclude = false)
{
    /// <summary>缺省口径：与旧壳一致的 or / 忽略大小写 / 不排除。</summary>
    public static readonly FilterTextOptions Default = new();

    /// <summary>是否为缺省口径（视觉态与「未变化不重建」判定用）。</summary>
    public bool IsDefault => !AllValues && !CaseSensitive && !Exclude;

    /// <summary>core 载荷的 op 取值：任一命中 or / 全部命中 and。</summary>
    public string Op => AllValues ? "and" : "or";
}

/// <summary>过滤行的原始输入（design D2/D3）：保留用户原文，归一化在 <see cref="FilterConditions.Parse"/> 完成。</summary>
public sealed record FilterInputs(
    string Message,
    string Pid,
    string Tid,
    string Tag,
    string Minute,
    int LevelMask,
    bool MarkedOnly,
    string Ecu = "",
    string Session = "",
    string Mcnt = "",
    string Noar = "",
    string Type = "",
    string Subtype = "",
    string Apid = "",
    string Ctid = "",
    FilterTextOptions? MessageOptions = null,
    FilterTextOptions? TagOptions = null,
    bool PidExclude = false,
    bool TidExclude = false,
    string TimeFrom = "",
    string TimeTo = "",
    IReadOnlyList<int>? CrashKinds = null);

/// <summary>归一化后的完整过滤条件；空集合表示该维度未启用。</summary>
public sealed record FilterConditionSet(
    IReadOnlyList<string> Message,
    IReadOnlyList<int> Pids,
    IReadOnlyList<int> Tids,
    IReadOnlyList<int> Minutes,
    IReadOnlyList<string> Tags,
    int LevelMask,
    bool MarkedOnly,
    IReadOnlyList<string> Ecus,
    IReadOnlyList<int> Sessions,
    IReadOnlyList<int> MessageCounters,
    IReadOnlyList<int> Noars,
    IReadOnlyList<string> Types,
    IReadOnlyList<string> Subtypes,
    IReadOnlyList<string> Apids,
    IReadOnlyList<string> Ctids,
    FilterTextOptions? MessageOptions = null,
    FilterTextOptions? TagOptions = null,
    bool PidExclude = false,
    bool TidExclude = false,
    string? TimeFrom = null,
    string? TimeTo = null,
    IReadOnlyList<int>? CrashKinds = null,
    bool TypesExclude = false)
{
    /// <summary>正文选项（null 视为缺省）。</summary>
    public FilterTextOptions MessageOpts => MessageOptions ?? FilterTextOptions.Default;

    /// <summary>Tag 选项（null 视为缺省）。</summary>
    public FilterTextOptions TagOpts => TagOptions ?? FilterTextOptions.Default;

    public bool IsEmpty =>
        Message.Count == 0
        && Pids.Count == 0
        && Tids.Count == 0
        && Minutes.Count == 0
        && Tags.Count == 0
        && LevelMask == 0
        && !MarkedOnly
        && Ecus.Count == 0
        && Sessions.Count == 0
        && MessageCounters.Count == 0
        && Noars.Count == 0
        && Types.Count == 0
        && Subtypes.Count == 0
        && Apids.Count == 0
        && Ctids.Count == 0
        && TimeFrom is null
        && TimeTo is null
        && (CrashKinds is null || CrashKinds.Count == 0);

    /// <summary>查询载荷（design D2/D5）：空维度省略键，DLT 字符串维度固定子串 / 任一 / 忽略大小写。</summary>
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
            root["pids"] = ValuesObject(Pids, PidExclude);
        }
        if (Tids.Count > 0)
        {
            root["tids"] = ValuesObject(Tids, TidExclude);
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
            root["tags"] = TagObject(Tags, TagOpts);
        }
        if (Ecus.Count > 0)
        {
            root["ecus"] = TagObject(Ecus);
        }
        if (Types.Count > 0)
        {
            root["types"] = TagObject(Types, TypesExclude ? new FilterTextOptions(Exclude: true) : null);
        }
        if (Subtypes.Count > 0)
        {
            root["subtypes"] = TagObject(Subtypes);
        }
        if (Apids.Count > 0)
        {
            root["apids"] = TagObject(Apids);
        }
        if (Ctids.Count > 0)
        {
            root["ctids"] = TagObject(Ctids);
        }
        if (Sessions.Count > 0)
        {
            root["sessions"] = ValuesObject(Sessions);
        }
        if (MessageCounters.Count > 0)
        {
            root["messageCounters"] = ValuesObject(MessageCounters);
        }
        if (Noars.Count > 0)
        {
            root["noars"] = ValuesObject(Noars);
        }
        if (TimeFrom is not null || TimeTo is not null)
        {
            // timeRange（design D4）：仅至少一端有效才写入；core 端点为可选 from/to
            var range = new JsonObject();
            if (TimeFrom is not null)
            {
                range["from"] = TimeFrom;
            }
            if (TimeTo is not null)
            {
                range["to"] = TimeTo;
            }
            root["timeRange"] = range;
        }
        if (CrashKinds is { Count: > 0 })
        {
            // crashKinds（design D4）：非空才写入 0–3 数组，空集合视为未启用
            var kinds = new JsonArray();
            foreach (var kind in CrashKinds)
            {
                kinds.Add(kind);
            }
            root["crashKinds"] = kinds;
        }
        if (Message.Count > 0)
        {
            var opts = MessageOpts;
            var msg = new JsonObject
            {
                ["values"] = StringArray(Message),
                ["op"] = opts.Op,
            };
            if (opts.CaseSensitive)
            {
                msg["case"] = true;
            }
            if (opts.Exclude)
            {
                msg["exclude"] = true;
            }
            root["msg"] = msg;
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
        if (MessageOpts != other.MessageOpts || TagOpts != other.TagOpts
            || PidExclude != other.PidExclude || TidExclude != other.TidExclude
            || TypesExclude != other.TypesExclude)
        {
            return false;
        }
        return Pids.SequenceEqual(other.Pids)
            && Tids.SequenceEqual(other.Tids)
            && Minutes.SequenceEqual(other.Minutes)
            && Sessions.SequenceEqual(other.Sessions)
            && MessageCounters.SequenceEqual(other.MessageCounters)
            && Noars.SequenceEqual(other.Noars)
            && TimeFrom == other.TimeFrom
            && TimeTo == other.TimeTo
            && SameKinds(CrashKinds, other.CrashKinds)
            && FilterKeywords.SameValues(Message, other.Message)
            && FilterKeywords.SameValues(Tags, other.Tags)
            && FilterKeywords.SameValues(Ecus, other.Ecus)
            && FilterKeywords.SameValues(Types, other.Types)
            && FilterKeywords.SameValues(Subtypes, other.Subtypes)
            && FilterKeywords.SameValues(Apids, other.Apids)
            && FilterKeywords.SameValues(Ctids, other.Ctids);
    }

    static bool SameKinds(IReadOnlyList<int>? left, IReadOnlyList<int>? right)
    {
        var a = left ?? [];
        var b = right ?? [];
        return a.Count == b.Count && a.SequenceEqual(b);
    }

    static JsonObject TagObject(IReadOnlyList<string> values, FilterTextOptions? options = null)
    {
        var obj = new JsonObject
        {
            ["values"] = StringArray(values),
            ["match"] = "substring",
            ["op"] = options?.Op ?? "or",
        };
        if (options is { CaseSensitive: true })
        {
            obj["case"] = true;
        }
        if (options is { Exclude: true })
        {
            obj["exclude"] = true;
        }
        return obj;
    }

    static JsonObject ValuesObject(IReadOnlyList<int> values, bool exclude = false)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }
        var obj = new JsonObject { ["values"] = array };
        if (exclude)
        {
            obj["exclude"] = true;
        }
        return obj;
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
    public const string SessionInvalid = "Filter.Reason.SessionInvalid";
    public const string McntInvalid = "Filter.Reason.McntInvalid";
    public const string McntOutOfRange = "Filter.Reason.McntOutOfRange";
    public const string NoarInvalid = "Filter.Reason.NoarInvalid";
    public const string NoarOutOfRange = "Filter.Reason.NoarOutOfRange";
    public const string TimeInvalid = "Filter.Reason.TimeInvalid";
    public const string TimeRangeInverted = "Filter.Reason.TimeRangeInverted";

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

        if (!TryNormalize(inputs.Ecu, FilterField.Ecu, out var ecus, out var stringError)
            || !TryNormalize(inputs.Type, FilterField.Type, out var types, out stringError)
            || !TryNormalize(inputs.Subtype, FilterField.Subtype, out var subtypes, out stringError)
            || !TryNormalize(inputs.Apid, FilterField.Apid, out var apids, out stringError)
            || !TryNormalize(inputs.Ctid, FilterField.Ctid, out var ctids, out stringError))
        {
            return stringError!;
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
        if (!TryParseIntegers(inputs.Session, 0, int.MaxValue, SessionInvalid, null, FilterField.Session,
                out var sessions, out error))
        {
            return error!;
        }
        if (!TryParseIntegers(inputs.Mcnt, 0, byte.MaxValue, McntInvalid, McntOutOfRange, FilterField.Mcnt,
                out var messageCounters, out error))
        {
            return error!;
        }
        if (!TryParseIntegers(inputs.Noar, 0, byte.MaxValue, NoarInvalid, NoarOutOfRange, FilterField.Noar,
                out var noars, out error))
        {
            return error!;
        }

        // 时间区间（design D2/D8）：首尾空白修剪后为空视为未启用；非空须为 core 冻结格式。
        // 校验在面板关闭统一生效时执行（本方法只在生效路径被调用）。
        var timeFrom = NormalizeTimeEndpoint(inputs.TimeFrom);
        if (timeFrom is { Invalid: true })
        {
            return FilterParseResult.Fail(TimeInvalid, FilterField.TimeFrom);
        }
        var timeTo = NormalizeTimeEndpoint(inputs.TimeTo);
        if (timeTo is { Invalid: true })
        {
            return FilterParseResult.Fail(TimeInvalid, FilterField.TimeTo);
        }
        if (timeFrom.Value is { } from && timeTo.Value is { } to
            && string.CompareOrdinal(from, to) > 0)
        {
            // 固定 14 字符格式下字典序等价于时间序（design D2）
            return FilterParseResult.Fail(TimeRangeInverted, FilterField.TimeRange);
        }

        var levels = inputs.LevelMask & AllLevelsMask;
        if (levels == AllLevelsMask)
        {
            levels = 0;
        }
        return FilterParseResult.Ok(new FilterConditionSet(
            message.Values, pids, tids, minutes, tags.Values, levels, inputs.MarkedOnly,
            ecus, sessions, messageCounters, noars, types, subtypes, apids, ctids,
            inputs.MessageOptions, inputs.TagOptions, inputs.PidExclude, inputs.TidExclude,
            timeFrom.Value, timeTo.Value, NormalizeCrashKinds(inputs.CrashKinds)));
    }

    /// <summary>
    /// 时间端点归一化：返回 (归一化值, 是否非法)。空白与 null 归一为 null（未启用）；
    /// 非空须恰 14 字符 <c>MM-DD HH:MM:SS</c>，各字段两位数字，取值域与引擎一致
    /// （月 1–12、日 1–31、时 0–23、分 0–59、秒 0–60 闰秒口径），不接受年份与小数秒。
    /// </summary>
    public static (string? Value, bool Invalid) NormalizeTimeEndpoint(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return (null, false);
        }
        if (trimmed.Length != 14)
        {
            return (null, true);
        }
        for (var i = 0; i < trimmed.Length; i++)
        {
            var expected = i switch
            {
                2 => '-',
                5 => ' ',
                8 or 11 => ':',
                _ => '\0',
            };
            if (expected != '\0')
            {
                if (trimmed[i] != expected)
                {
                    return (null, true);
                }
                continue;
            }
            if (trimmed[i] is < '0' or > '9')
            {
                return (null, true);
            }
        }
        static int Field(string s, int index) => (s[index] - '0') * 10 + (s[index + 1] - '0');
        var month = Field(trimmed, 0);
        var day = Field(trimmed, 3);
        var hour = Field(trimmed, 6);
        var minute = Field(trimmed, 9);
        var second = Field(trimmed, 12);
        var valid = month is >= 1 and <= 12
            && day is >= 1 and <= 31
            && hour is <= 23
            && minute is <= 59
            && second is <= 60;
        return valid ? (trimmed, false) : (null, true);
    }

    /// <summary>崩溃类别归一化：仅保留 0–3，去重升序；空集合视为未启用。</summary>
    public static IReadOnlyList<int> NormalizeCrashKinds(IEnumerable<int>? kinds)
    {
        if (kinds is null)
        {
            return [];
        }
        return kinds.Where(kind => kind is >= 0 and <= 3).Distinct().Order().ToArray();
    }

    /// <summary>
    /// 列显隐对条件输入的作用（本 change D7）：被隐藏维度清空，已生效条件即不含该维度；
    /// 级别筛选恒在，不在本表内。
    /// </summary>
    /// <summary>
    /// 隐藏维度剔除（spec 按列集推导的条件输入可用性）：隐藏列对应的条件清零；
    /// 级别维度同口径——级别列隐藏时级别掩码一并清空，不保留「无入口却仍生效」的条件（本 change D3）。
    /// </summary>
    public static FilterInputs DropHiddenDimensions(FilterInputs inputs, IReadOnlyCollection<string> hidden)
    {
        if (hidden.Count == 0)
        {
            return inputs;
        }
        var set = hidden as ISet<string> ?? hidden.ToHashSet(StringComparer.Ordinal);
        string Keep(string columnId, string value) => set.Contains(columnId) ? "" : value;
        return inputs with
        {
            Message = Keep(ColumnLayout.MessageColumnId, inputs.Message),
            Pid = Keep("pid", inputs.Pid),
            Tid = Keep("tid", inputs.Tid),
            Tag = Keep("tag", inputs.Tag),
            Minute = Keep("time", inputs.Minute),
            LevelMask = set.Contains("level") ? 0 : inputs.LevelMask,
            Ecu = Keep("ecu", inputs.Ecu),
            Session = Keep("session", inputs.Session),
            Mcnt = Keep("mcnt", inputs.Mcnt),
            Noar = Keep("noar", inputs.Noar),
            Type = Keep("type", inputs.Type),
            Subtype = Keep("subtype", inputs.Subtype),
            Apid = Keep("apid", inputs.Apid),
            Ctid = Keep("ctid", inputs.Ctid),
        };
    }

    /// <summary>
    /// DLT 消息类型显示筛选与用户条件取交集（本 change D9/D10）：未勾选类型以排除语义下发；
    /// 用户已设类型条件时按类型名固定集合求交，交集为空则以「排除全部已知类型」表达
    /// （无类型信息的行由引擎既有语义保留）。
    /// </summary>
    public static FilterConditionSet ApplyTypeVisibility(
        FilterConditionSet conditions, IReadOnlyList<string> uncheckedTypes)
    {
        if (uncheckedTypes.Count == 0)
        {
            return conditions;
        }
        if (conditions.Types.Count == 0)
        {
            return conditions with { Types = uncheckedTypes, TypesExclude = true };
        }
        var excluded = uncheckedTypes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowed = DltMessageTypes.Names
            .Where(name => !excluded.Contains(name)
                && conditions.Types.Any(value => name.Contains(value, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        return allowed.Length == 0
            ? conditions with { Types = DltMessageTypes.Names, TypesExclude = true }
            : conditions with { Types = allowed, TypesExclude = false };
    }

    /// <summary>字符串维度归一化：空白分隔多值、任一命中；失败给该字段的解析错误。</summary>
    static bool TryNormalize(
        string? text,
        FilterField field,
        out IReadOnlyList<string> values,
        out FilterParseResult? error)
    {
        var normalized = FilterKeywords.Normalize(text);
        if (normalized.ErrorKey is not null)
        {
            values = [];
            error = FilterParseResult.Fail(normalized.ErrorKey, field);
            return false;
        }
        values = normalized.Values;
        error = null;
        return true;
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
