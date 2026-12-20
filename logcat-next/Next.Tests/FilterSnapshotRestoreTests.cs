using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 过滤快照回填（本 change 任务 3.2/D3）：回填后走既有 ApplyAsync，结果与快照来源一致；
/// 被裁剪维度不参与判定；空快照回到全量且计数清零。
/// </summary>
public class FilterSnapshotRestoreTests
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

    static FilterSnapshotSettings SampleSnapshot() => new()
    {
        Message = "start timeout",
        Pid = "100 200",
        LevelMask = FilterConditions.MaskForCode(5),
        CrashKinds = [1],
        TimeFrom = "12-06 10:00:00",
        MessageOptions = new FilterTextOptionsSettings { AllValues = true },
        PidExclude = true,
        MarkedOnly = true,
    };

    /// <summary>回填后用同一快照再次生效，载荷与命中数与快照来源一致。</summary>
    [Fact]
    public async Task RestoredSnapshotProducesSameResult()
    {
        var sourceOpener = new Opener { Hits = 7 };
        var source = MakeController(sourceOpener);
        source.LoadSnapshot(SampleSnapshot());
        Assert.Equal(FilterAction.Applied, await source.ApplyAsync(0, 100));

        var targetOpener = new Opener { Hits = 7 };
        var target = MakeController(targetOpener);
        target.LoadSnapshot(source.CaptureSnapshot());

        Assert.Equal(FilterAction.Applied, await target.ApplyAsync(0, 100));
        Assert.Equal(sourceOpener.Payloads[0], targetOpener.Payloads[0]);
        Assert.Equal(source.HitCount, target.HitCount);
        Assert.Equal("start timeout", target.Input);
        Assert.Equal("100 200", target.PidInput);
        Assert.True(target.MessageOptions.AllValues);
        Assert.True(target.PidExclude);
        Assert.True(target.MarkedOnly);
        Assert.Equal<int[]>([1], target.CrashKinds.ToArray());
    }

    /// <summary>回填不发起查询：ApplyAsync 之前不开查询，视图保持原状。</summary>
    [Fact]
    public void LoadSnapshotDoesNotQuery()
    {
        var opener = new Opener();
        var controller = MakeController(opener);

        controller.LoadSnapshot(SampleSnapshot());

        Assert.Empty(opener.Payloads);
        Assert.False(controller.IsActive);
    }

    /// <summary>被裁剪维度照常回填输入但不参与判定（spec 目标列集裁剪不可用维度）。</summary>
    [Fact]
    public async Task PrunedDimensionIsNotJudged()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.HiddenColumns = ["tag"];

        controller.LoadSnapshot(new FilterSnapshotSettings { Message = "start", Tag = "Activity" });
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        Assert.Equal("Activity", controller.TagInput);
        Assert.DoesNotContain("tags", opener.Payloads[0]);
        Assert.Contains("msg", opener.Payloads[0]);
    }

    /// <summary>空快照回到全量：清除生效、计数清零、输入为空。</summary>
    [Fact]
    public async Task EmptySnapshotRestoresFullView()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start";
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));
        Assert.True(controller.IsActive);

        controller.LoadSnapshot(new FilterSnapshotSettings());
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(controller.IsActive);
        Assert.Equal(0UL, controller.HitCount);
        Assert.Equal("", controller.Input);
        Assert.Null(controller.View);
    }

    /// <summary>缺失快照（null）与空快照同口径：回到全量。</summary>
    [Fact]
    public async Task NullSnapshotRestoresFullView()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start";
        await controller.ApplyAsync(0, 100);

        controller.LoadSnapshot(null);
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(controller.IsActive);
    }
}
