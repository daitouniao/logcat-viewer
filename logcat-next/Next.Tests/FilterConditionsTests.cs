using System.Text.Json;
using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 结构化条件模型（tasks 2.1–2.4）：切词、数值校验、级别掩码、载荷与等价判定。
/// </summary>
public class FilterConditionsTests
{
    static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true };

    static FilterParseResult Parse(
        string message = "", string pid = "", string tid = "", string tag = "", string minute = "",
        int levels = 0, bool marked = false,
        string ecu = "", string session = "", string mcnt = "", string noar = "",
        string type = "", string subtype = "", string apid = "", string ctid = "") =>
        FilterConditions.Parse(new FilterInputs(message, pid, tid, tag, minute, levels, marked,
            ecu, session, mcnt, noar, type, subtype, apid, ctid));

    static JsonDocument Payload(FilterConditionSet conditions) =>
        JsonDocument.Parse(conditions.BuildPayload(), JsonOptions);

    // ── 级别 ──

    /// <summary>级别子集映射为 1–7 的升序码。</summary>
    [Fact]
    public void LevelSubsetMapsCodes()
    {
        var conditions = Parse(levels: FilterConditions.MaskForCode(4) | FilterConditions.MaskForCode(5)).Conditions!;

        using var doc = Payload(conditions);
        Assert.Equal([4, 5],
            doc.RootElement.GetProperty("levels").EnumerateArray().Select(v => v.GetInt32()).ToArray());
    }

    /// <summary>七个级别全选视为未启用，载荷不写 levels。</summary>
    [Fact]
    public void AllLevelsAreDisabled()
    {
        var conditions = Parse(levels: FilterConditions.AllLevelsMask).Conditions!;

        using var doc = Payload(conditions);
        Assert.False(doc.RootElement.TryGetProperty("levels", out _));
        Assert.True(conditions.IsEmpty);
    }

    /// <summary>已选级别摘要使用固定英文全称。</summary>
    [Fact]
    public void LevelSummaryUsesEnglishNames()
    {
        var mask = FilterConditions.MaskForCode(1) | FilterConditions.MaskForCode(5);
        Assert.Equal("V Verbose, E Error", FilterConditions.LevelSummary(mask));
        Assert.Equal("", FilterConditions.LevelSummary(FilterConditions.AllLevelsMask));
    }

    // ── 数值 ──

    /// <summary>PID 多值去重并排序；前导零按数值处理。</summary>
    [Fact]
    public void PidValuesDedupAndSortWithLeadingZeros()
    {
        var conditions = Parse(pid: "0200 100 200 0100").Conditions!;

        using var doc = Payload(conditions);
        Assert.Equal([100, 200],
            doc.RootElement.GetProperty("pids").GetProperty("values")
                .EnumerateArray().Select(v => v.GetInt32()).ToArray());
    }

    /// <summary>非数字 PID 按字段校验失败，不产生条件。</summary>
    [Fact]
    public void PidNonNumericRejected()
    {
        var result = Parse(pid: "abc");

        Assert.Null(result.Conditions);
        Assert.Equal(FilterConditions.PidInvalid, result.ErrorKey);
        Assert.Equal(FilterField.Pid, result.ErrorField);
    }

    /// <summary>负数 TID 校验失败。</summary>
    [Fact]
    public void TidNegativeRejected()
    {
        var result = Parse(tid: "-1");

        Assert.Null(result.Conditions);
        Assert.Equal(FilterConditions.TidInvalid, result.ErrorKey);
        Assert.Equal(FilterField.Tid, result.ErrorField);
    }

    /// <summary>分钟超过 0–59 与完全非数字使用不同原因键。</summary>
    [Fact]
    public void MinuteRangeSeparatedFromFormat()
    {
        var range = Parse(minute: "60");
        Assert.Equal(FilterConditions.MinuteOutOfRange, range.ErrorKey);
        Assert.Equal(FilterField.Minute, range.ErrorField);

        var format = Parse(minute: "abc");
        Assert.Equal(FilterConditions.MinuteInvalid, format.ErrorKey);
    }

    /// <summary>全角数字按非法处理。</summary>
    [Fact]
    public void FullWidthDigitsRejected() =>
        Assert.Equal(FilterConditions.MinuteInvalid, Parse(minute: "３０").ErrorKey);

    /// <summary>超出 int32 的 TID 按非法处理。</summary>
    [Fact]
    public void OverflowTidRejected() =>
        Assert.Equal(FilterConditions.TidInvalid, Parse(tid: "2147483648").ErrorKey);

    /// <summary>多个合法分钟保留升序去重。</summary>
    [Fact]
    public void MinuteValuesSorted()
    {
        var conditions = Parse(minute: "15 5 15").Conditions!;

        using var doc = Payload(conditions);
        Assert.Equal([5, 15],
            doc.RootElement.GetProperty("minutes").EnumerateArray().Select(v => v.GetInt32()).ToArray());
    }

    // ── 载荷与组合 ──

    /// <summary>空条件不写任何可选键。</summary>
    [Fact]
    public void EmptyPayloadHasNoKeys()
    {
        var conditions = Parse().Conditions!;

        using var doc = Payload(conditions);
        Assert.Empty(doc.RootElement.EnumerateObject());
    }

    /// <summary>Tag 固定子串、任一、忽略大小写（省略默认字段）。</summary>
    [Fact]
    public void TagPayloadUsesSubstringOr()
    {
        var conditions = Parse(tag: "Activity manager").Conditions!;

        using var doc = Payload(conditions);
        var tags = doc.RootElement.GetProperty("tags");
        Assert.Equal("substring", tags.GetProperty("match").GetString());
        Assert.Equal("or", tags.GetProperty("op").GetString());
        Assert.False(tags.TryGetProperty("case", out _));
        Assert.Equal(["Activity", "manager"],
            tags.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToArray());
    }

    /// <summary>正文与标记保持既有载荷语义。</summary>
    [Fact]
    public void MessageAndMarkedPayload()
    {
        var conditions = Parse(message: "Error error", marked: true).Conditions!;

        using var doc = Payload(conditions);
        var msg = doc.RootElement.GetProperty("msg");
        Assert.Equal("or", msg.GetProperty("op").GetString());
        Assert.Equal(["Error"],
            msg.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToArray());
        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
    }

    /// <summary>仅结构化条件非空：正文为空也不视为空条件。</summary>
    [Fact]
    public void StructuredOnlyIsNotEmpty()
    {
        var conditions = Parse(levels: FilterConditions.MaskForCode(5)).Conditions!;

        Assert.False(conditions.IsEmpty);
        Assert.Empty(conditions.Message);
    }

    // ── 等价判定 ──

    /// <summary>顺序、大小写、重复值不同但归一化相同视为同一条件。</summary>
    [Fact]
    public void SameAsIgnoresOrderAndCase()
    {
        var first = Parse(pid: "100 200", tag: "Activity Manager", minute: "5 15").Conditions!;
        var second = Parse(pid: "0200 0100 100", tag: "manager ACTIVITY", minute: "15 5 15").Conditions!;

        Assert.True(first.SameAs(second));
    }

    /// <summary>标记开关不同视为不同条件。</summary>
    [Fact]
    public void SameAsDetectsMarkedDifference()
    {
        var plain = Parse(message: "hit").Conditions!;
        var marked = Parse(message: "hit", marked: true).Conditions!;

        Assert.False(plain.SameAs(marked));
    }

    /// <summary>级别不同视为不同条件。</summary>
    [Fact]
    public void SameAsDetectsLevelDifference()
    {
        var warn = Parse(levels: FilterConditions.MaskForCode(4)).Conditions!;
        var error = Parse(levels: FilterConditions.MaskForCode(5)).Conditions!;

        Assert.False(warn.SameAs(error));
    }

    // ── DLT 维度 ──

    /// <summary>五个字符串维度与三个数值维度归一化并进入载荷（字符串复用 Tag 形状）。</summary>
    [Fact]
    public void FilterConditions_builds_dlt_dimensions()
    {
        var result = Parse(
            ecu: "MGUL MON", session: "100 200", mcnt: "1 14", noar: "1",
            type: "log", subtype: "info error", apid: "MON", ctid: "CPUS");

        Assert.Null(result.ErrorKey);
        var conditions = result.Conditions!;
        Assert.Equal(["MGUL", "MON"], conditions.Ecus);
        Assert.Equal([100, 200], conditions.Sessions);
        Assert.Equal([1, 14], conditions.MessageCounters);
        Assert.Equal([1], conditions.Noars);
        Assert.Equal(["log"], conditions.Types);
        Assert.Equal(["info", "error"], conditions.Subtypes);
        Assert.Equal(["MON"], conditions.Apids);
        Assert.Equal(["CPUS"], conditions.Ctids);
        Assert.False(conditions.IsEmpty);

        using var doc = Payload(conditions);
        Assert.Equal("substring", doc.RootElement.GetProperty("ecus").GetProperty("match").GetString());
        Assert.Equal(["MGUL", "MON"], doc.RootElement.GetProperty("ecus").GetProperty("values")
            .EnumerateArray().Select(v => v.GetString()!).ToArray());
        Assert.Equal([100, 200], doc.RootElement.GetProperty("sessions").GetProperty("values")
            .EnumerateArray().Select(v => v.GetInt64()).ToArray());
        Assert.Equal([1, 14], doc.RootElement.GetProperty("messageCounters").GetProperty("values")
            .EnumerateArray().Select(v => v.GetInt64()).ToArray());
        Assert.Equal([1], doc.RootElement.GetProperty("noars").GetProperty("values")
            .EnumerateArray().Select(v => v.GetInt64()).ToArray());
    }

    /// <summary>数值维度负数在解析阶段拒绝，并指向对应字段。</summary>
    [Fact]
    public void FilterConditions_rejects_negative_numeric()
    {
        var session = Parse(session: "-1");
        Assert.Equal(FilterConditions.SessionInvalid, session.ErrorKey);
        Assert.Equal(FilterField.Session, session.ErrorField);

        var mcnt = Parse(mcnt: "-1");
        Assert.Equal(FilterConditions.McntInvalid, mcnt.ErrorKey);
        Assert.Equal(FilterField.Mcnt, mcnt.ErrorField);

        var noar = Parse(noar: "-1");
        Assert.Equal(FilterConditions.NoarInvalid, noar.ErrorKey);
        Assert.Equal(FilterField.Noar, noar.ErrorField);
    }

    /// <summary>消息计数与 Noar 超出 0–255 拒绝。</summary>
    [Fact]
    public void DltNumericRangeRejected()
    {
        Assert.Equal(FilterConditions.McntOutOfRange, Parse(mcnt: "256").ErrorKey);
        Assert.Equal(FilterConditions.NoarOutOfRange, Parse(noar: "256").ErrorKey);
    }
}
