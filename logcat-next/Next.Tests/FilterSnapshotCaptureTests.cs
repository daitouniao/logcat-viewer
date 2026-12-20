using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 过滤快照出口（本 change 任务 3.1/D2）：只记录最近一次成功生效的条件原文与开关，
/// 未提交的编辑不入快照，被列集裁剪的维度不入快照，清除 / 重置后为空快照。
/// </summary>
public class FilterSnapshotCaptureTests
{
    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;
        public void SetLanguage(string langCode) { }
    }

    sealed class HitQuery(int hits) : IQueryPageSource
    {
        public ulong RowCount => (ulong)hits;

        public long? Resolve(long docRow) => null;

        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
    }

    sealed class Opener
    {
        public int Hits { get; set; } = 3;
        public List<string> Payloads { get; } = [];

        public IQueryPageSource Open(string json)
        {
            lock (Payloads)
            {
                Payloads.Add(json);
            }
            return new HitQuery(Hits);
        }
    }

    static FilterController MakeController(Opener opener) =>
        new(
            new LocalizationService(new Dictionary<string, string>(), new Dictionary<string, string>(),
                new NullSettings(), () => "zh-CN"),
            opener.Open);

    [Fact]
    public async Task SnapshotCarriesAppliedInputsAndSwitches()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start timeout";
        controller.PidInput = "100";
        controller.TagInput = "Activity";
        controller.LevelMask = FilterConditions.MaskForCode(5) | FilterConditions.MaskForCode(3);
        controller.CrashKinds = [3, 1];
        controller.TimeFromInput = "12-06 10:00:00";
        controller.TimeToInput = "12-06 10:05:00";
        controller.MessageOptions = new FilterTextOptions(AllValues: true, CaseSensitive: true);
        controller.TagOptions = new FilterTextOptions(Exclude: true);
        controller.PidExclude = true;
        controller.MarkedOnly = true;

        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        var snapshot = controller.CaptureSnapshot();
        Assert.Equal("start timeout", snapshot.Message);
        Assert.Equal("100", snapshot.Pid);
        Assert.Equal("Activity", snapshot.Tag);
        Assert.Equal(FilterConditions.MaskForCode(5) | FilterConditions.MaskForCode(3), snapshot.LevelMask);
        Assert.Equal<int[]>([1, 3], snapshot.CrashKinds!.ToArray());
        Assert.Equal("12-06 10:00:00", snapshot.TimeFrom);
        Assert.Equal("12-06 10:05:00", snapshot.TimeTo);
        Assert.True(snapshot.MessageOptions!.AllValues);
        Assert.True(snapshot.MessageOptions.CaseSensitive);
        Assert.False(snapshot.MessageOptions.Exclude);
        Assert.True(snapshot.TagOptions!.Exclude);
        Assert.True(snapshot.PidExclude);
        Assert.True(snapshot.MarkedOnly);
        Assert.False(snapshot.IsEmpty);
    }

    /// <summary>条件未变化（等价判定吸收）时快照维持上次生效的原文。</summary>
    [Fact]
    public async Task UncommittedEditDoesNotEnterSnapshot()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start";
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        controller.Input = "timeout";

        Assert.Equal("start", controller.CaptureSnapshot().Message);
    }

    /// <summary>被列集裁剪的维度不参与判定，也不进入快照。</summary>
    [Fact]
    public async Task HiddenDimensionDoesNotEnterSnapshot()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.HiddenColumns = ["tag"];
        controller.Input = "start";
        controller.TagInput = "Activity";

        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        var snapshot = controller.CaptureSnapshot();
        Assert.Equal("start", snapshot.Message);
        Assert.Null(snapshot.Tag);
        Assert.DoesNotContain("tags", opener.Payloads[0]);
    }

    [Fact]
    public async Task ClearYieldsEmptySnapshot()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start";
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        controller.Clear(null);

        Assert.True(controller.CaptureSnapshot().IsEmpty);
    }

    [Fact]
    public async Task ResetYieldsEmptySnapshot()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start";
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        controller.Reset();

        Assert.True(controller.CaptureSnapshot().IsEmpty);
    }

    /// <summary>从未生效过过滤时为空快照（该格式无快照，按未设置过滤处理）。</summary>
    [Fact]
    public void NeverAppliedYieldsEmptySnapshot()
    {
        var controller = MakeController(new Opener());

        Assert.True(controller.CaptureSnapshot().IsEmpty);
    }
}
