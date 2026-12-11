using System.Text.Json;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 过滤状态与界面文案（tasks 3.1/3.2）：关键词归一化、规模上限、视图替换、
/// 进行中与失败保持、代次丢弃、计数与耗时、清除后清空。
/// </summary>
public class FilterStateTests
{
    static readonly Dictionary<string, string> Zh = new()
    {
        ["Status.Loaded"] = "已加载 {0:N0} 行",
        ["Status.Filtering"] = "正在过滤…",
        ["Filter.Counter"] = "命中 {0:N0} / 共 {1:N0} 行 · 耗时 {2}",
        ["Filter.Duration.SubMillisecond"] = "< 1 ms",
        ["Filter.Duration.Milliseconds"] = "{0} ms",
        ["Filter.Duration.Seconds"] = "{0:0.0} s",
        ["Filter.Reason.TooManyKeywords"] = "关键词过多（最多 16 个）",
        ["Filter.Reason.KeywordTooLong"] = "关键词过长（最多 2000 个字符）",
        ["Error.FilterFailed"] = "过滤失败",
        ["Error.FilterFailedReason"] = "过滤失败：{0}",
        ["Error.Filter.INTERNAL"] = "数据处理出错",
    };

    static readonly Dictionary<string, string> En = new()
    {
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.Filtering"] = "Filtering…",
        ["Filter.Counter"] = "Hits {0:N0} / {1:N0} rows · Time {2}",
        ["Filter.Duration.SubMillisecond"] = "< 1 ms",
        ["Filter.Duration.Milliseconds"] = "{0} ms",
        ["Filter.Duration.Seconds"] = "{0:0.0} s",
        ["Filter.Reason.TooManyKeywords"] = "too many keywords (max 16)",
        ["Filter.Reason.KeywordTooLong"] = "keyword too long (max 2000 characters)",
        ["Error.FilterFailed"] = "Filter failed",
        ["Error.FilterFailedReason"] = "Filter failed: {0}",
        ["Error.Filter.INTERNAL"] = "data processing error",
    };

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;
        public void SetLanguage(string langCode) { }
    }

    static LocalizationService MakeLoc()
    {
        var loc = new LocalizationService(Zh, En, new NullSettings(), () => "zh-CN");
        loc.Initialize(new NextSettings());
        return loc;
    }

    // ── 假查询源 ──

    sealed class FakeQuery(long[] hits) : IQueryPageSource, IDisposable
    {
        public bool Disposed { get; private set; }

        public ulong RowCount => (ulong)hits.Length;

        public long? Resolve(long docRow)
        {
            if (hits.Length == 0)
            {
                return null;
            }
            long found = hits[0];
            foreach (var hit in hits)
            {
                if (hit <= docRow)
                {
                    found = hit;
                }
            }
            return found;
        }

        public LogcorePage GetPage(long start, int count)
        {
            var ord = 0;
            while (ord < hits.Length && hits[ord] < start)
            {
                ord++;
            }
            if (ord >= hits.Length || count <= 0)
            {
                return LogcorePage.Empty;
            }
            var n = Math.Min(count, hits.Length - ord);
            var rows = new LogcorePageRow[n];
            for (var i = 0; i < n; i++)
            {
                rows[i] = new LogcorePageRow { Ord = (uint)hits[ord + i] };
            }
            return new LogcorePage(rows, (uint)ord);
        }

        public LogcorePage GetPageBackward(long end, int count)
        {
            var before = 0;
            while (before < hits.Length && hits[before] < end)
            {
                before++;
            }
            if (before == 0 || count <= 0)
            {
                return LogcorePage.Empty;
            }
            var start = (int)Math.Max(0, before - count);
            var rows = new LogcorePageRow[before - start];
            for (var i = 0; i < rows.Length; i++)
            {
                rows[i] = new LogcorePageRow { Ord = (uint)hits[start + i] };
            }
            return new LogcorePage(rows, (uint)start);
        }

        public void Dispose() => Disposed = true;
    }

    sealed class Opener
    {
        public long[] Hits { get; set; } = [2, 5, 9];
        public Exception? Error { get; set; }
        public ManualResetEventSlim? Gate { get; set; }
        public int Opens { get; private set; }
        public List<string> Payloads { get; } = [];
        public FakeQuery? Last { get; private set; }

        public IQueryPageSource Open(string json)
        {
            Opens++;
            lock (Payloads) { Payloads.Add(json); }
            Gate?.Wait(TimeSpan.FromSeconds(5));
            if (Error is not null)
            {
                throw Error;
            }
            Last = new FakeQuery(Hits);
            return Last;
        }
    }

    static FilterController MakeController(Opener opener, LocalizationService? loc = null) =>
        new(loc ?? MakeLoc(), opener.Open);

    // ── 归一化 ──

    /// <summary>连续空白与全角空格切词一致。</summary>
    [Fact]
    public void WhitespaceAndFullWidthSpaceSplitSame()
    {
        var narrow = FilterKeywords.Normalize("start timeout");
        var wide = FilterKeywords.Normalize("start　 timeout");
        Assert.Equal(narrow.Values, wide.Values);
        Assert.Equal(["start", "timeout"], narrow.Values);
    }

    /// <summary>粘贴含换行的文本按空白切词。</summary>
    [Fact]
    public void PastedNewlineSplitsKeywords() =>
        Assert.Equal(["start", "timeout"], FilterKeywords.Normalize("start\ntimeout").Values);

    /// <summary>大小写不同的重复关键词只算一个。</summary>
    [Fact]
    public void DuplicateKeywordsFoldCase() =>
        Assert.Equal(["Error"], FilterKeywords.Normalize("Error error").Values);

    /// <summary>查询载荷为正文、任一命中、大小写不敏感。</summary>
    [Fact]
    public void PayloadUsesMessageOrIgnoreCase()
    {
        var json = FilterKeywords.BuildPayload(["start", "timeout"]);
        using var doc = JsonDocument.Parse(json);
        var msg = doc.RootElement.GetProperty("msg");
        Assert.Equal("or", msg.GetProperty("op").GetString());
        Assert.False(msg.GetProperty("case").GetBoolean());
        Assert.Equal(["start", "timeout"],
            msg.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToArray());
    }

    /// <summary>生效后输入原文不被回写。</summary>
    [Fact]
    public async Task RawInputIsNotRewritten()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "  Error   error  ";

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal("  Error   error  ", controller.Input);
        Assert.Single(opener.Payloads);
    }

    /// <summary>相同关键词集合不重建视图。</summary>
    [Fact]
    public async Task SameKeywordSetDoesNotRebuild()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "start timeout";
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));
        var view = controller.View;

        controller.Input = "timeout  start";
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Same(view, controller.View);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>仅空白输入等同清除。</summary>
    [Fact]
    public async Task WhitespaceOnlyClears()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);

        controller.Input = "   ";
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(controller.IsActive);
        Assert.Equal("", controller.Input);
    }

    /// <summary>关键词条数超限：按过滤失败提示且不发起查询。</summary>
    [Fact]
    public async Task TooManyKeywordsRejectedWithoutQuery()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = string.Join(' ', Enumerable.Range(0, 17).Select(i => $"w{i}"));

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.True(controller.HasError);
        Assert.Equal(FilterKeywords.TooManyKeywords, controller.ErrorReasonKey);
        Assert.Equal(0, opener.Opens);
    }

    /// <summary>单条长度按 Unicode 标量计数：2000 个 emoji 合法，2001 个字符超限。</summary>
    [Fact]
    public async Task KeywordLengthUsesUnicodeScalars()
    {
        var opener = new Opener();
        var emoji = string.Concat(Enumerable.Repeat("😀", 2000));
        var first = MakeController(opener);
        first.Input = emoji;
        Assert.Equal(FilterAction.Applied, await first.ApplyAsync(0, 100));
        Assert.Equal(1, opener.Opens);

        var second = MakeController(opener);
        second.Input = new string('a', 2001);
        Assert.Equal(FilterAction.Unchanged, await second.ApplyAsync(0, 100));
        Assert.True(second.HasError);
        Assert.Equal(FilterKeywords.KeywordTooLong, second.ErrorReasonKey);
        Assert.Equal(1, opener.Opens);
    }

    // ── 失败与进行中 ──

    /// <summary>查询失败保持原视图与输入，且不更新耗时。</summary>
    [Fact]
    public async Task QueryFailureKeepsViewAndElapsed()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);
        var view = controller.View;
        var elapsed = controller.Elapsed;
        var hits = controller.HitCount;

        opener.Error = new LogcoreException(
            LogcoreErrorCodes.Internal, new Dictionary<string, JsonElement>(StringComparer.Ordinal));
        controller.Input = "other";
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.True(controller.HasError);
        Assert.Same(view, controller.View);
        Assert.Equal(elapsed, controller.Elapsed);
        Assert.Equal(hits, controller.HitCount);
        Assert.Equal("other", controller.Input);
    }

    /// <summary>未识别错误码回退通用文案（原因键为 null）。</summary>
    [Fact]
    public async Task UnknownErrorCodeFallsBackToGeneric()
    {
        var opener = new Opener
        {
            Error = new LogcoreException(9999, new Dictionary<string, JsonElement>(StringComparer.Ordinal)),
        };
        var controller = MakeController(opener);
        controller.Input = "hit";

        await controller.ApplyAsync(0, 100);

        Assert.True(controller.HasError);
        Assert.Null(controller.ErrorReasonKey);
    }

    /// <summary>进行中 Esc / 清除不生效，计数区保持上一视图的值。</summary>
    [Fact]
    public async Task ClearDuringQueryIsBusyAndCountersHold()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);
        var elapsed = controller.Elapsed;
        var hits = controller.HitCount;

        using var gate = new ManualResetEventSlim(false);
        opener.Gate = gate;
        controller.Input = "other";
        var pending = controller.ApplyAsync(0, 100);

        Assert.True(controller.IsFiltering);
        Assert.Equal(FilterAction.Busy, controller.Clear(null));
        Assert.Equal(elapsed, controller.Elapsed);
        Assert.Equal(hits, controller.HitCount);

        gate.Set();
        Assert.Equal(FilterAction.Applied, await pending);
    }

    /// <summary>进行中装载新文件：晚到结果被丢弃并释放。</summary>
    [Fact]
    public async Task ResetDuringQueryDiscardsLateResult()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";

        using var gate = new ManualResetEventSlim(false);
        opener.Gate = gate;
        var pending = controller.ApplyAsync(0, 100);
        controller.Reset();
        gate.Set();

        Assert.Equal(FilterAction.Busy, await pending);
        Assert.False(controller.IsActive);
        Assert.Null(controller.View);
        Assert.True(opener.Last!.Disposed);
    }

    /// <summary>装载开始清除过滤：输入、计数与视图全部复位。</summary>
    [Fact]
    public async Task ResetClearsFilterState()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);

        controller.Reset();

        Assert.Equal("", controller.Input);
        Assert.False(controller.IsActive);
        Assert.Equal(0ul, controller.HitCount);
        Assert.Null(controller.Elapsed);
        Assert.Null(controller.View);
    }

    /// <summary>清除后耗时清空，滚动目标取当前可见文档行。</summary>
    [Fact]
    public async Task ClearResetsCountersAndTargetsVisibleRow()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, controller.Clear(500));

        Assert.Equal(0ul, controller.HitCount);
        Assert.Null(controller.Elapsed);
        Assert.Equal(500, controller.ConsumeScrollRow());
    }

    /// <summary>套用滚动目标为最近命中的 ord；空命中清除回到套用前锚点。</summary>
    [Fact]
    public async Task ApplyScrollTargetAndEmptyHitClearAnchor()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(6, 100);
        // 命中行 2 / 5 / 9：anchor 6 落到 5（ord 1）
        Assert.Equal(1, controller.ConsumeScrollRow());

        var empty = new Opener { Hits = [] };
        var emptyController = MakeController(empty);
        emptyController.Input = "none";
        Assert.Equal(FilterAction.Applied, await emptyController.ApplyAsync(800, 1000));
        Assert.Equal(0ul, emptyController.HitCount);
        emptyController.ConsumeScrollRow();
        Assert.Equal(FilterAction.Cleared, emptyController.Clear(null));
        Assert.Equal(800, emptyController.ConsumeScrollRow());
    }

    // ── 结构化条件（tasks 3.1/3.2） ──

    /// <summary>结构化条件与正文、标记一起写入同一查询载荷。</summary>
    [Fact]
    public async Task StructuredConditionsBuildSinglePayload()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        controller.PidInput = "100 200";
        controller.TidInput = "7";
        controller.TagInput = "Activity";
        controller.MinuteInput = "30";
        controller.LevelMask = FilterConditions.MaskForCode(4) | FilterConditions.MaskForCode(5);
        controller.MarkedOnly = true;

        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        using var doc = JsonDocument.Parse(Assert.Single(opener.Payloads));
        Assert.Equal([4, 5],
            doc.RootElement.GetProperty("levels").EnumerateArray().Select(v => v.GetInt32()).ToArray());
        Assert.Equal([100, 200],
            doc.RootElement.GetProperty("pids").GetProperty("values")
                .EnumerateArray().Select(v => v.GetInt32()).ToArray());
        Assert.Equal([7],
            doc.RootElement.GetProperty("tids").GetProperty("values")
                .EnumerateArray().Select(v => v.GetInt32()).ToArray());
        Assert.Equal([30],
            doc.RootElement.GetProperty("minutes").EnumerateArray().Select(v => v.GetInt32()).ToArray());
        Assert.Equal("substring", doc.RootElement.GetProperty("tags").GetProperty("match").GetString());
        Assert.Equal("or", doc.RootElement.GetProperty("msg").GetProperty("op").GetString());
        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
        Assert.Equal(["hit"], controller.ActiveKeywords);
    }

    /// <summary>正文为空但级别条件存在时只应用其余条件，不算清除。</summary>
    [Fact]
    public async Task EmptyMessageWithLevelApplies()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.LevelMask = FilterConditions.MaskForCode(5);

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.True(controller.IsActive);
        Assert.Empty(controller.ActiveKeywords);
        Assert.Single(opener.Payloads);
    }

    /// <summary>七个级别全选等同未启用：空正文时按清除处理且不查询。</summary>
    [Fact]
    public async Task AllLevelsSelectedClearsWithoutQuery()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.LevelMask = FilterConditions.AllLevelsMask;

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.Equal(0, opener.Opens);
        Assert.Equal(FilterConditions.AllLevelsMask, controller.LevelMask);
    }

    /// <summary>删除最后一个条件（空条件套用）与 Esc 清除同口径：有选中时按选中行恢复并保持选中。</summary>
    [Fact]
    public async Task EmptyApplyWithSelectionRestoresAnchorRow()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);

        controller.Input = "";
        var action = await controller.ApplyAsync(500, 100, rowOffset: 3, hasSelection: true);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.Equal(500, controller.ConsumeScrollRow());
        Assert.Equal(3, controller.ConsumeScrollOffset());
        Assert.Equal(500, controller.ConsumeSelectionTarget());
    }

    /// <summary>非法 PID 保留原视图与输入，标出字段且不发起查询。</summary>
    [Fact]
    public async Task InvalidPidKeepsViewAndMarksField()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);
        var view = controller.View;

        controller.PidInput = "abc";
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.True(controller.HasError);
        Assert.Equal(FilterConditions.PidInvalid, controller.ErrorReasonKey);
        Assert.Equal(FilterField.Pid, controller.ErrorField);
        Assert.Same(view, controller.View);
        Assert.Equal("abc", controller.PidInput);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>数值非法时切换级别：级别选择保留并报错，不查询。</summary>
    [Fact]
    public async Task InvalidPidWithLevelKeepsSelection()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.PidInput = "abc";
        controller.LevelMask = FilterConditions.MaskForCode(5);

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Equal(FilterConditions.MaskForCode(5), controller.LevelMask);
        Assert.True(controller.HasError);
        Assert.Equal(0, opener.Opens);
    }

    /// <summary>结构化条件顺序 / 大小写 / 重复值不同但归一化相同不重建视图。</summary>
    [Fact]
    public async Task SameStructuredConditionsDoNotRebuild()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.PidInput = "100 200";
        controller.TagInput = "Activity";
        controller.LevelMask = FilterConditions.MaskForCode(4);
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));
        var view = controller.View;

        controller.PidInput = "0200 0100";
        controller.TagInput = "activity";
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Same(view, controller.View);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>修改任一输入立即清除错误与字段标记。</summary>
    [Fact]
    public async Task ErrorClearsOnInputChange()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.MinuteInput = "60";
        await controller.ApplyAsync(0, 100);
        Assert.Equal(FilterField.Minute, controller.ErrorField);

        controller.ClearErrorOnInputChange();

        Assert.False(controller.HasError);
        Assert.Null(controller.ErrorReasonKey);
        Assert.Equal(FilterField.None, controller.ErrorField);
    }

    /// <summary>清除过滤同时清空正文、PID/TID/Tag/分钟与级别选择。</summary>
    [Fact]
    public async Task ClearResetsAllStructuredInputs()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        controller.PidInput = "100";
        controller.TidInput = "7";
        controller.TagInput = "Activity";
        controller.MinuteInput = "30";
        controller.LevelMask = FilterConditions.MaskForCode(5);
        await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, controller.Clear(500));

        Assert.Equal("", controller.Input);
        Assert.Equal("", controller.PidInput);
        Assert.Equal("", controller.TidInput);
        Assert.Equal("", controller.TagInput);
        Assert.Equal("", controller.MinuteInput);
        Assert.Equal(0, controller.LevelMask);
        Assert.Equal(0, controller.AppliedLevelMask);
    }

    /// <summary>装载新文件重置全部结构化条件。</summary>
    [Fact]
    public void ResetClearsAllStructuredInputs()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.PidInput = "100";
        controller.TagInput = "Activity";
        controller.LevelMask = FilterConditions.MaskForCode(5);

        controller.Reset();

        Assert.Equal("", controller.PidInput);
        Assert.Equal("", controller.TagInput);
        Assert.Equal(0, controller.LevelMask);
    }

    // ── 视图模型接线 ──

    sealed class StubView : IViewRowSource
    {
        public event Action? Changed { add { } remove { } }

        public ulong TotalRows { get; init; }

        public bool HasFailedPages => false;

        public LogcorePageRow? TryGetRow(long index) => null;

        public LogcorePageRow? TryGetCachedRow(long index) => null;

        public void Prefetch(long start, int count) { }

        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) =>
            Task.FromResult<LogcorePageRow[]?>([]);
    }

    static MainViewModel MakeViewModel(Opener opener, ulong docRows = 1000)
    {
        var vm = new MainViewModel(MakeLoc(), opener.Open);
        vm.AttachDocumentForTest(new StubView { TotalRows = docRows }, docRows);
        return vm;
    }

    /// <summary>过滤成功后消息区清空，计数区给出命中数、总数与耗时。</summary>
    [Fact]
    public async Task VmClearsMessageAndShowsCounter()
    {
        var opener = new Opener { Hits = Enumerable.Range(0, 12).Select(i => (long)i * 3).ToArray() };
        var vm = MakeViewModel(opener);
        vm.FilterText = "hit";

        var action = await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal("", vm.StatusText);
        Assert.Contains("12", vm.CounterText);
        Assert.Contains("1,000", vm.CounterText);
        Assert.Contains("耗时", vm.CounterText);
        Assert.Equal(12ul, vm.ViewRowCount);
        Assert.Equal(1000ul, vm.TotalRows);
    }

    /// <summary>清除过滤后计数区留空，消息区回到装载完成信息。</summary>
    [Fact]
    public async Task VmClearRestoresLoadedStatus()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Cleared, vm.ClearFilter(null));

        Assert.Equal("", vm.CounterText);
        Assert.Contains("已加载", vm.StatusText);
        Assert.Equal(1000ul, vm.ViewRowCount);
    }

    /// <summary>未识别错误码显示通用「过滤失败」，不显示原始错误码。</summary>
    [Fact]
    public async Task VmUnknownErrorShowsGenericText()
    {
        var opener = new Opener
        {
            Error = new LogcoreException(9999, new Dictionary<string, JsonElement>(StringComparer.Ordinal)),
        };
        var vm = MakeViewModel(opener);
        vm.FilterText = "hit";

        await vm.ApplyFilterAsync(0);

        Assert.Equal("过滤失败", vm.StatusText);
        Assert.Equal("", vm.CounterText);
        Assert.Equal("hit", vm.FilterText);
    }

    /// <summary>VM 暴露出错字段；修改输入立即清除错误与红框定位。</summary>
    [Fact]
    public async Task VmStructuredErrorFieldClearsOnEdit()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.PidText = "abc";

        await vm.ApplyFilterAsync(0);

        Assert.False(string.IsNullOrEmpty(vm.FilterErrorText));
        Assert.Equal(FilterField.Pid, vm.FilterErrorField);

        vm.PidText = "100";

        Assert.Equal(FilterField.None, vm.FilterErrorField);
        Assert.Null(vm.FilterErrorText);
    }

    /// <summary>级别面板 Esc 取消：恢复到已生效选择，不发起新查询。</summary>
    [Fact]
    public async Task VmRestoreAppliedLevels()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.LevelMask = FilterConditions.MaskForCode(4);
        await vm.ApplyFilterAsync(0);
        Assert.Equal(FilterConditions.MaskForCode(4), vm.AppliedLevelMask);

        vm.LevelMask = FilterConditions.MaskForCode(5);
        Assert.Equal("E Error", vm.LevelSummary);

        vm.RestoreAppliedLevels();

        Assert.Equal(FilterConditions.MaskForCode(4), vm.LevelMask);
        Assert.Equal("W Warn", vm.LevelSummary);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>清除过滤同时清空结构化输入与级别选择。</summary>
    [Fact]
    public async Task VmClearResetsStructuredInputs()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.PidText = "100";
        vm.TagText = "Activity";
        vm.MinuteText = "30";
        vm.LevelMask = FilterConditions.MaskForCode(5);
        await vm.ApplyFilterAsync(0);

        vm.ClearFilter(null);

        Assert.Equal("", vm.PidText);
        Assert.Equal("", vm.TagText);
        Assert.Equal("", vm.MinuteText);
        Assert.Equal(0, vm.LevelMask);
        Assert.Equal(0, vm.AppliedLevelMask);
    }

    // ── 定时自动生效（design D1/D2/D5） ──

    sealed class FakeScheduler
    {
        readonly List<Entry> _entries = [];

        public int ScheduleCount { get; private set; }

        public TimeSpan? LastDelay { get; private set; }

        public int PendingCount => _entries.Count(e => !e.Disposed);

        public IDisposable Schedule(TimeSpan delay, Action callback)
        {
            ScheduleCount++;
            LastDelay = delay;
            var entry = new Entry(callback);
            _entries.Add(entry);
            return entry;
        }

        public void Fire()
        {
            var entry = _entries.LastOrDefault(e => !e.Disposed);
            Assert.NotNull(entry);
            entry!.Fire();
        }

        sealed class Entry(Action callback) : IDisposable
        {
            public bool Disposed { get; private set; }

            public void Fire()
            {
                if (!Disposed)
                {
                    Disposed = true;
                    callback();
                }
            }

            public void Dispose() => Disposed = true;
        }
    }

    static MainViewModel MakeAutoViewModel(Opener opener, FakeScheduler scheduler, ulong docRows = 1000)
    {
        var vm = new MainViewModel(MakeLoc(), opener.Open, scheduler.Schedule);
        vm.AttachDocumentForTest(new StubView { TotalRows = docRows }, docRows);
        return vm;
    }

    /// <summary>防抖间隔固定 300 ms。</summary>
    [Fact]
    public void AutoApplyDelayIs300Milliseconds()
    {
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(new Opener(), scheduler);

        vm.FilterText = "hit";

        Assert.Equal(300, vm.AutoApplyDelayMilliseconds);
        Assert.Equal(TimeSpan.FromMilliseconds(300), scheduler.LastDelay);
    }

    /// <summary>停止输入后计时到点触发一次自动生效请求。</summary>
    [Fact]
    public void AutoApplyFiresOnceAfterDelay()
    {
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(new Opener(), scheduler);
        var due = 0;
        vm.AutoApplyDue += () => due++;

        vm.FilterText = "hit";

        Assert.Equal(1, scheduler.PendingCount);
        scheduler.Fire();

        Assert.Equal(1, due);
        Assert.Equal(0, scheduler.PendingCount);
    }

    /// <summary>连续输入重置计时，只保留最后一次。</summary>
    [Fact]
    public void AutoApplyRestartsOnFurtherInput()
    {
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(new Opener(), scheduler);
        var due = 0;
        vm.AutoApplyDue += () => due++;

        vm.FilterText = "a";
        vm.FilterText = "ab";

        Assert.Equal(2, scheduler.ScheduleCount);
        Assert.Equal(1, scheduler.PendingCount);

        scheduler.Fire();

        Assert.Equal(1, due);
    }

    /// <summary>回车立即生效并取消待生效计时。</summary>
    [Fact]
    public async Task EnterCancelsPendingAutoApply()
    {
        var opener = new Opener();
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(opener, scheduler);
        vm.FilterText = "hit";

        var action = await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>显式清除取消待生效计时。</summary>
    [Fact]
    public void ExplicitSubmitCancelsPendingAutoApply()
    {
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(new Opener(), scheduler);
        vm.FilterText = "hit";

        vm.ClearFilter(null);

        Assert.Equal(0, scheduler.PendingCount);
    }

    /// <summary>装载重置取消待生效计时。</summary>
    [Fact]
    public void ResetCancelsPendingAutoApply()
    {
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(new Opener(), scheduler);
        vm.FilterText = "hit";

        vm.ResetForLoad();

        Assert.Equal(0, scheduler.PendingCount);
    }

    /// <summary>采集等原因禁用过滤时挂起并取消待生效；恢复后重新计时。</summary>
    [Fact]
    public void FilterDisableCancelsPendingAutoApply()
    {
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(new Opener(), scheduler);
        var due = 0;
        vm.AutoApplyDue += () => due++;
        vm.FilterText = "hit";

        vm.AutoApplySuspended = true;

        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(0, due);

        vm.AutoApplySuspended = false;
        Assert.Equal(1, scheduler.PendingCount);
        scheduler.Fire();
        Assert.Equal(1, due);
    }

    /// <summary>查询进行中文本输入保持可编辑。</summary>
    [Fact]
    public async Task TextInputsEditableWhileFiltering()
    {
        using var gate = new ManualResetEventSlim(false);
        var opener = new Opener { Gate = gate };
        var vm = MakeAutoViewModel(opener, new FakeScheduler());
        vm.FilterText = "hit";

        var pending = vm.ApplyFilterAsync(0);

        Assert.True(vm.Filter.IsFiltering);
        Assert.True(vm.TextFilterEnabled);

        gate.Set();
        await pending;
    }

    /// <summary>查询进行中级别入口与仅看标记仍禁用。</summary>
    [Fact]
    public async Task LevelAndMarkedOnlyDisabledWhileFiltering()
    {
        using var gate = new ManualResetEventSlim(false);
        var opener = new Opener { Gate = gate };
        var vm = MakeAutoViewModel(opener, new FakeScheduler());
        vm.FilterText = "hit";

        var pending = vm.ApplyFilterAsync(0);

        Assert.True(vm.Filter.IsFiltering);
        Assert.False(vm.FilterEnabled);

        gate.Set();
        await pending;
    }

    /// <summary>查询期间输入只置脏，查询结束后自动补生效一次且不并发。</summary>
    [Fact]
    public async Task BusyInputCoalescedAndReapplied()
    {
        using var gate = new ManualResetEventSlim(false);
        var opener = new Opener { Gate = gate };
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(opener, scheduler);
        var due = 0;
        vm.AutoApplyDue += () => due++;
        vm.FilterText = "start";

        var first = vm.ApplyFilterAsync(0);
        Assert.True(vm.Filter.IsFiltering);

        vm.FilterText = "timeout";
        scheduler.Fire();

        Assert.Equal(0, due);

        gate.Set();
        await first;

        Assert.Equal(1, due);
        Assert.Equal(1, opener.Opens);

        await vm.ApplyFilterAsync(0);
        Assert.Equal(2, opener.Opens);
    }

    /// <summary>查询期间按回车不发起并发查询。</summary>
    [Fact]
    public async Task BusyEnterDoesNotStartConcurrentQuery()
    {
        using var gate = new ManualResetEventSlim(false);
        var opener = new Opener { Gate = gate };
        var vm = MakeAutoViewModel(opener, new FakeScheduler());
        vm.FilterText = "start";

        var first = vm.ApplyFilterAsync(0);
        for (var i = 0; i < 400 && opener.Opens == 0; i++)
        {
            await Task.Delay(5);
        }
        var second = await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Busy, second);
        Assert.Equal(1, opener.Opens);

        gate.Set();
        await first;
    }

    /// <summary>查询失败后按最新输入补生效一次。</summary>
    [Fact]
    public async Task FailureReappliesLatestInput()
    {
        using var gate = new ManualResetEventSlim(false);
        var opener = new Opener
        {
            Gate = gate,
            Error = new LogcoreException(9999, new Dictionary<string, JsonElement>(StringComparer.Ordinal)),
        };
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(opener, scheduler);
        var due = 0;
        vm.AutoApplyDue += () => due++;
        vm.FilterText = "start";

        var first = vm.ApplyFilterAsync(0);
        Assert.True(vm.Filter.IsFiltering);

        vm.FilterText = "timeout";
        scheduler.Fire();
        gate.Set();

        var action = await first;

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Equal(1, due);
        Assert.Equal(1, opener.Opens);

        opener.Error = null;
        await vm.ApplyFilterAsync(0);
        Assert.Equal(2, opener.Opens);
    }

    /// <summary>归一化后条件相同不重建视图。</summary>
    [Fact]
    public async Task SameConditionsDoNotRebuildOnAutoApply()
    {
        var opener = new Opener();
        var scheduler = new FakeScheduler();
        var vm = MakeAutoViewModel(opener, scheduler);
        vm.FilterText = "hit";
        await vm.ApplyFilterAsync(0);
        var view = vm.Provider;

        vm.FilterText = " hit ";
        scheduler.Fire();
        await vm.ApplyFilterAsync(0);

        Assert.Equal(1, opener.Opens);
        Assert.Same(view, vm.Provider);
    }

    // ── 选中行钉屏（tasks 2.1/2.2，spec 正文过滤锚定） ──

    /// <summary>有选中行：滚动目标为锚点解析出的命中行并携带行偏移，收敛目标同源。</summary>
    [Fact]
    public async Task SelectedAnchorScrollsToResolvedHitRowWithOffset()
    {
        var opener = new Opener { Hits = [2, 5, 9] };
        var controller = MakeController(opener);
        controller.Input = "hit";

        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(5, 100, rowOffset: 3, hasSelection: true));

        // Resolve(5)=5 为文档行号，命中视图行号取页头首行序号：页起点即该命中，FirstOrd=1
        Assert.Equal(1, controller.ConsumeScrollRow());
        Assert.Equal(3, controller.ConsumeScrollOffset());   // 携带原屏幕行偏移
        Assert.Equal(1, controller.ConsumeSelectionTarget());
    }

    /// <summary>无选中行：维持页首定位现状，偏移为 0，收敛目标为空。</summary>
    [Fact]
    public async Task NoSelectionKeepsPageHeadAndNullTarget()
    {
        var opener = new Opener { Hits = [2, 5, 9] };
        var controller = MakeController(opener);
        controller.Input = "hit";

        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(5, 100));

        // Resolve(5)=5，所在页 FirstOrd=1：与既有页首口径一致
        Assert.Equal(1, controller.ConsumeScrollRow());
        Assert.Equal(0, controller.ConsumeScrollOffset());
        Assert.Null(controller.ConsumeSelectionTarget());
    }

    /// <summary>锚点行被滤掉：清空选择（不收敛到临近行），视口仍按原偏移钉到最近存活行。</summary>
    [Fact]
    public async Task FilteredOutAnchorClearsSelectionKeepingViewport()
    {
        var opener = new Opener { Hits = [3, 7] };
        var controller = MakeController(opener);
        controller.Input = "hit";

        // 锚点 5 被滤掉：Resolve 取最近存活文档行 3，命中视图行号 = 页 FirstOrd = 0
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(5, 100, rowOffset: 2, hasSelection: true));

        Assert.Equal(0, controller.ConsumeScrollRow());
        Assert.Equal(2, controller.ConsumeScrollOffset());
        Assert.Null(controller.ConsumeSelectionTarget());
    }

    /// <summary>命中为空：滚动与收敛目标均为空（窗口按空命中口径清空选择）。</summary>
    [Fact]
    public async Task EmptyHitsYieldNullScrollAndSelectionTarget()
    {
        var opener = new Opener { Hits = [] };
        var controller = MakeController(opener);
        controller.Input = "hit";

        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(500, 1000, rowOffset: 4, hasSelection: true));

        Assert.Equal(0, controller.ConsumeScrollRow());
        Assert.Equal(0, controller.ConsumeScrollOffset());
        Assert.Null(controller.ConsumeSelectionTarget());
    }

    /// <summary>清除路径有选中行：收敛目标为源行对应的全量视图行号，并恢复偏移。</summary>
    [Fact]
    public async Task ClearWithSelectionTargetsSourceRowWithOffset()
    {
        var opener = new Opener { Hits = [2, 5, 9] };
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(5, 100, rowOffset: 3, hasSelection: true);
        controller.ConsumeScrollRow();
        controller.ConsumeSelectionTarget();

        Assert.Equal(FilterAction.Cleared, controller.Clear(500, rowOffset: 3, hasSelection: true));

        Assert.Equal(500, controller.ConsumeScrollRow());    // 全量视图：源行号即视图行号
        Assert.Equal(3, controller.ConsumeScrollOffset());
        Assert.Equal(500, controller.ConsumeSelectionTarget());
    }

    /// <summary>清除路径无选中行：维持可见首行口径，收敛目标为空。</summary>
    [Fact]
    public async Task ClearWithoutSelectionKeepsLegacyAnchor()
    {
        var opener = new Opener { Hits = [2, 5, 9] };
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);
        controller.ConsumeScrollRow();

        Assert.Equal(FilterAction.Cleared, controller.Clear(500));

        Assert.Equal(500, controller.ConsumeScrollRow());
        Assert.Equal(0, controller.ConsumeScrollOffset());
        Assert.Null(controller.ConsumeSelectionTarget());
    }

    /// <summary>装载重置丢弃滚动与收敛目标（晚到不残留）。</summary>
    [Fact]
    public async Task ResetClearsPendingSelectionTarget()
    {
        var opener = new Opener { Hits = [2, 5, 9] };
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(5, 100, rowOffset: 3, hasSelection: true);

        controller.Reset();

        Assert.Null(controller.ConsumeScrollRow());
        Assert.Null(controller.ConsumeSelectionTarget());
    }
}
