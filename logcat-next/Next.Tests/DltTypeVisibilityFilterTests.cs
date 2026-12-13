using System.Text.Json;
using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// DLT 消息类型显示筛选（本 change 任务 2.9/D9）：未勾选类型以排除语义并入生效条件，
/// 用户已设类型条件时取交集，logcat 源不受影响。
/// </summary>
public class DltTypeVisibilityFilterTests
{
    static FilterConditionSet Set(params string[] types) => new(
        Message: [], Pids: [], Tids: [], Minutes: [], Tags: [], LevelMask: 0, MarkedOnly: false,
        Ecus: [], Sessions: [], MessageCounters: [], Noars: [], Types: types,
        Subtypes: [], Apids: [], Ctids: []);

    static JsonElement Payload(FilterConditionSet conditions) =>
        JsonDocument.Parse(conditions.BuildPayload()).RootElement;

    [Fact]
    public void UncheckedTypesBecomeExcludeCondition()
    {
        var conditions = FilterConditions.ApplyTypeVisibility(
            Set(), ["app-trace", "control"]);

        Assert.Equal(["app-trace", "control"], conditions.Types);
        Assert.True(conditions.TypesExclude);
        var types = Payload(conditions).GetProperty("types");
        Assert.True(types.GetProperty("exclude").GetBoolean());
        Assert.Equal(
            ["app-trace", "control"],
            types.GetProperty("values").EnumerateArray().Select(v => v.GetString()).ToArray());
    }

    [Fact]
    public void AllCheckedLeavesConditionsUnchanged()
    {
        var conditions = Set() with { Tags = ["Alpha"] };

        var result = FilterConditions.ApplyTypeVisibility(conditions, []);

        Assert.Equal(conditions, result);
        Assert.False(Payload(result).TryGetProperty("types", out _));
    }

    /// <summary>用户已设类型条件时取交集（类型名固定四类，可精确求交）。</summary>
    [Fact]
    public void UserTypeConditionIntersectsWithVisibility()
    {
        var conditions = Set("log", "app-trace");

        var result = FilterConditions.ApplyTypeVisibility(conditions, ["app-trace"]);

        Assert.Equal(["log"], result.Types);
        Assert.False(result.TypesExclude);
        Assert.True(Payload(result).TryGetProperty("types", out _));
    }

    /// <summary>交集为空时以「排除全部已知类型」表达：无类型信息的行由引擎既有语义保留，宿主不额外处理。</summary>
    [Fact]
    public void EmptyIntersectionExcludesAllKnownTypes()
    {
        var conditions = Set("nw-trace");

        var result = FilterConditions.ApplyTypeVisibility(conditions, ["nw-trace"]);

        Assert.Equal(["log", "app-trace", "nw-trace", "control"], result.Types);
        Assert.True(result.TypesExclude);
    }

    [Fact]
    public void ExcludeFlagParticipatesInEquality()
    {
        var plain = Set("log");
        var excluded = plain with { TypesExclude = true };

        Assert.NotEqual(plain, excluded);
    }

    /// <summary>设置项缺失按四类全勾选：不产出任何排除类型。</summary>
    [Fact]
    public void MissingSettingsMeansAllTypesChecked()
    {
        var settings = new DltTypeSettings();

        Assert.Empty(DltMessageTypes.UncheckedNames(settings));
        Assert.Equal("log", DltMessageType.Log.WireName());
        Assert.Equal("app-trace", DltMessageType.AppTrace.WireName());
        Assert.Equal("nw-trace", DltMessageType.NwTrace.WireName());
        Assert.Equal("control", DltMessageType.Control.WireName());
    }

    [Fact]
    public void UncheckedNamesFollowFixedOrder()
    {
        var settings = new DltTypeSettings { AppTrace = false, Control = false };

        Assert.Equal(["app-trace", "control"], DltMessageTypes.UncheckedNames(settings));
    }
}
