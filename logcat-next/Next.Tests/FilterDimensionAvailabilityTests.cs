using Xunit;
using Next.App.Services;

namespace Next.Tests;

/// <summary>
/// 过滤维度可用性（本 change 任务 3.1）：DLT 列集下 PID / TID 维度不可达（输入不呈现 →
/// 输入恒空 → 组装条件不含该维度），Tag / 分钟 / 级别 / 正文照常。纯逻辑，无 UI。
/// </summary>
public class FilterDimensionAvailabilityTests
{
    [Fact]
    public void DltLayoutHasNoPidTidDimensions()
    {
        var layout = new ColumnLayout(["time", "level", "tag"]);

        Assert.Equal(-1, layout.IndexOf("pid"));
        Assert.Equal(-1, layout.IndexOf("tid"));
        Assert.True(layout.IndexOf("tag") >= 0);
        Assert.True(layout.IndexOf("time") >= 0);
        Assert.True(layout.IndexOf("level") >= 0);
    }

    /// <summary>不可用维度的输入恒空时，解析结果不含该维度条件（既有 Parse 纯函数语义）。</summary>
    [Fact]
    public void EmptyPidTidInputsProduceNoDimensionConditions()
    {
        var parsed = FilterConditions.Parse(new FilterInputs(
            Message: "crash",
            Pid: "",
            Tid: "",
            Tag: "",
            Minute: "",
            LevelMask: 0,
            MarkedOnly: false));

        Assert.Null(parsed.ErrorKey);
        Assert.NotNull(parsed.Conditions);
        Assert.Equal(["crash"], parsed.Conditions!.Message);
        Assert.Empty(parsed.Conditions!.Pids);
        Assert.Empty(parsed.Conditions!.Tids);
        Assert.Empty(parsed.Conditions!.Tags);
        Assert.Empty(parsed.Conditions!.Minutes);
    }

    /// <summary>同一文档内维度输入不可达：输入无入口，归一化不含 pid / tid；Tag 支持复合标签。</summary>
    [Fact]
    public void DltAppliedConditionsNeverContainPidTid()
    {
        // 模拟 DLT 视图下用户输入正文 + Tag 的生效路径（PidInput/TidInput 恒空）
        var parsed = FilterConditions.Parse(new FilterInputs(
            Message: "",
            Pid: "",
            Tid: "",
            Tag: "ECU1/APP1",
            Minute: "12",
            LevelMask: 0,
            MarkedOnly: false));

        Assert.Null(parsed.ErrorKey);
        Assert.NotNull(parsed.Conditions);
        Assert.Empty(parsed.Conditions!.Pids);
        Assert.Empty(parsed.Conditions!.Tids);
        Assert.Equal(["ECU1/APP1"], parsed.Conditions!.Tags);
        Assert.Equal([12], parsed.Conditions!.Minutes);

        // 查询载荷省略 pid / tid 键（空维度不进 payload）
        var payload = parsed.Conditions!.BuildPayload();
        Assert.DoesNotContain("pids", payload);
        Assert.DoesNotContain("tids", payload);
        Assert.Contains("tags", payload);
        Assert.Contains("minutes", payload);
    }
}
