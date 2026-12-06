using System.Text.Json;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 高级条件（时间区间 / 崩溃类别）的模型、校验与载荷（tasks 2.1–2.3/3.1/4.5）：
/// 端点格式对齐引擎冻结口径、倒置拒绝、崩溃类别归一化、未启用不提交、清除联动与 Esc 恢复。
/// 区间命中与采集可用性属引擎契约与端到端，见 core 与冒烟口径。
/// </summary>
public class FilterAdvancedConditionsTests
{
    static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true };

    static FilterParseResult Parse(
        string timeFrom = "", string timeTo = "", IReadOnlyList<int>? crashKinds = null,
        string message = "", string pid = "") =>
        FilterConditions.Parse(new FilterInputs(
            message, pid, "", "", "", 0, false,
            "", "", "", "", "", "", "", "",
            null, null, false, false, timeFrom, timeTo, crashKinds));

    static JsonDocument Payload(FilterConditionSet conditions) =>
        JsonDocument.Parse(conditions.BuildPayload(), JsonOptions);

    static bool HasKey(JsonDocument doc, string name) => doc.RootElement.TryGetProperty(name, out _);

    // ── 端点校验（design D2：与引擎冻结格式逐条对齐） ──

    /// <summary>双端合法：载荷写 timeRange {from, to}。</summary>
    [Fact]
    public void BothEndsWriteFromAndTo()
    {
        var result = Parse(timeFrom: "12-06 10:00:00", timeTo: "12-06 11:30:00");

        Assert.Null(result.ErrorKey);
        using var doc = Payload(result.Conditions!);
        var range = doc.RootElement.GetProperty("timeRange");
        Assert.Equal("12-06 10:00:00", range.GetProperty("from").GetString());
        Assert.Equal("12-06 11:30:00", range.GetProperty("to").GetString());
    }

    /// <summary>仅起始：不写 to。</summary>
    [Fact]
    public void FromOnlyOmitsTo()
    {
        var result = Parse(timeFrom: "12-06 10:00:00");

        Assert.Null(result.ErrorKey);
        using var doc = Payload(result.Conditions!);
        var range = doc.RootElement.GetProperty("timeRange");
        Assert.Equal("12-06 10:00:00", range.GetProperty("from").GetString());
        Assert.False(range.TryGetProperty("to", out _));
    }

    /// <summary>仅结束：不写 from（不设下限）。</summary>
    [Fact]
    public void ToOnlyOmitsFrom()
    {
        var result = Parse(timeTo: "12-06 10:00:00");

        Assert.Null(result.ErrorKey);
        using var doc = Payload(result.Conditions!);
        var range = doc.RootElement.GetProperty("timeRange");
        Assert.False(range.TryGetProperty("from", out _));
        Assert.Equal("12-06 10:00:00", range.GetProperty("to").GetString());
    }

    /// <summary>两端皆空视为未启用，载荷不出现 timeRange。</summary>
    [Fact]
    public void BothEmptyOmitsTimeRange()
    {
        using var doc = Payload(Parse().Conditions!);
        Assert.False(HasKey(doc, "timeRange"));
    }

    /// <summary>只填空白与首尾空白修剪：空白视为未启用，非空输入修剪后接受。</summary>
    [Fact]
    public void WhitespaceHandling()
    {
        Assert.False(HasKey(Payload(Parse(timeFrom: "   ", timeTo: "\t").Conditions!), "timeRange"));

        var result = Parse(timeFrom: "  12-06 10:00:00  ");
        Assert.Null(result.ErrorKey);
        Assert.Equal("12-06 10:00:00", result.Conditions!.TimeFrom);
    }

    /// <summary>格式非法：长度不足、分隔符错、非数字、含年份均拒绝，并标记对应输入。</summary>
    [Theory]
    [InlineData("12-06 10:00", FilterField.TimeFrom)]
    [InlineData("12-0610:00:00", FilterField.TimeFrom)]
    [InlineData("12/06 10:00:00", FilterField.TimeFrom)]
    [InlineData("12-06 10-00-00", FilterField.TimeFrom)]
    [InlineData("ab-06 10:00:00", FilterField.TimeFrom)]
    [InlineData("2026-12-06 10:00:00", FilterField.TimeFrom)]
    public void InvalidFormatRejected(string text, FilterField field)
    {
        var result = Parse(timeFrom: text);
        Assert.Equal(FilterConditions.TimeInvalid, result.ErrorKey);
        Assert.Equal(field, result.ErrorField);
    }

    /// <summary>结束端非法标记 TimeTo。</summary>
    [Fact]
    public void InvalidToMarksTimeTo()
    {
        var result = Parse(timeTo: "12-06 10:00");
        Assert.Equal(FilterConditions.TimeInvalid, result.ErrorKey);
        Assert.Equal(FilterField.TimeTo, result.ErrorField);
    }

    /// <summary>取值域与引擎一致：月 1–12、日 1–31、时 0–23、分 0–59、秒 0–60（闰秒）。</summary>
    [Theory]
    [InlineData("13-01 00:00:00")]
    [InlineData("00-01 00:00:00")]
    [InlineData("12-32 00:00:00")]
    [InlineData("12-00 00:00:00")]
    [InlineData("12-06 24:00:00")]
    [InlineData("12-06 10:60:00")]
    [InlineData("12-06 10:00:61")]
    public void OutOfRangeFieldsRejected(string text)
    {
        var result = Parse(timeFrom: text);
        Assert.Equal(FilterConditions.TimeInvalid, result.ErrorKey);
    }

    /// <summary>边界值合法：12-31 23:59:60（闰秒）。</summary>
    [Fact]
    public void LeapSecondAccepted()
    {
        var result = Parse(timeFrom: "12-31 23:59:60");
        Assert.Null(result.ErrorKey);
        Assert.Equal("12-31 23:59:60", result.Conditions!.TimeFrom);
    }

    /// <summary>起始晚于结束被拒绝并标记区间（两端标红）。</summary>
    [Fact]
    public void InvertedRangeRejected()
    {
        var result = Parse(timeFrom: "12-06 10:00:02", timeTo: "12-06 10:00:01");
        Assert.Equal(FilterConditions.TimeRangeInverted, result.ErrorKey);
        Assert.Equal(FilterField.TimeRange, result.ErrorField);
    }

    /// <summary>起止相同（单点闭区间）合法。</summary>
    [Fact]
    public void EqualEndpointsAccepted()
    {
        var result = Parse(timeFrom: "12-06 10:00:00", timeTo: "12-06 10:00:00");
        Assert.Null(result.ErrorKey);
    }

    // ── 崩溃类别（design D4：0–3 多选，空集合未启用） ──

    /// <summary>多选写入升序 0–3 数组。</summary>
    [Fact]
    public void CrashKindsWrittenSorted()
    {
        var result = Parse(crashKinds: [2, 0]);

        Assert.Null(result.ErrorKey);
        using var doc = Payload(result.Conditions!);
        Assert.Equal([0, 2],
            doc.RootElement.GetProperty("crashKinds").EnumerateArray().Select(v => v.GetInt32()).ToArray());
    }

    /// <summary>空集合与 null 视为未启用，不写 crashKinds。</summary>
    [Fact]
    public void EmptyCrashKindsOmitted()
    {
        using var doc = Payload(Parse().Conditions!);
        Assert.False(HasKey(doc, "crashKinds"));

        using var doc2 = Payload(Parse(crashKinds: []).Conditions!);
        Assert.False(HasKey(doc2, "crashKinds"));
    }

    /// <summary>集合外编码归一化剔除、重复去重（宿主只发 0–3）。</summary>
    [Fact]
    public void CrashKindsNormalized()
    {
        var result = Parse(crashKinds: [3, 0, 7, 2, 0]);
        Assert.Equal([0, 2, 3], result.Conditions!.CrashKinds);
    }

    // ── 组合与等价 ──

    /// <summary>与正文、PID 条件共存，各维度并列写入。</summary>
    [Fact]
    public void CoexistsWithOtherDimensions()
    {
        var result = Parse(timeFrom: "12-06 10:00:00", crashKinds: [1], message: "error", pid: "100");

        Assert.Null(result.ErrorKey);
        using var doc = Payload(result.Conditions!);
        Assert.True(HasKey(doc, "msg"));
        Assert.True(HasKey(doc, "pids"));
        Assert.True(HasKey(doc, "timeRange"));
        Assert.True(HasKey(doc, "crashKinds"));
    }

    /// <summary>IsEmpty：仅崩溃类别或仅时间区间都算已启用。</summary>
    [Fact]
    public void IsEmptyIncludesNewFields()
    {
        Assert.True(Parse().Conditions!.IsEmpty);
        Assert.False(Parse(crashKinds: [0]).Conditions!.IsEmpty);
        Assert.False(Parse(timeFrom: "12-06 10:00:00").Conditions!.IsEmpty);
    }

    /// <summary>SameAs：时间与类别相同等价；任一不同不等价；空类别与 null 等价。</summary>
    [Fact]
    public void SameAsComparesNewFields()
    {
        var a = Parse(timeFrom: "12-06 10:00:00", crashKinds: [0]).Conditions!;
        var b = Parse(timeFrom: "12-06 10:00:00", crashKinds: [0]).Conditions!;
        Assert.True(a.SameAs(b));

        var c = Parse(timeFrom: "12-06 10:00:01", crashKinds: [0]).Conditions!;
        Assert.False(a.SameAs(c));

        var d = Parse(timeFrom: "12-06 10:00:00", crashKinds: [1]).Conditions!;
        Assert.False(a.SameAs(d));

        var e = Parse(timeFrom: "12-06 10:00:00").Conditions!;
        Assert.True(e.SameAs(Parse(timeFrom: "12-06 10:00:00", crashKinds: []).Conditions!));
        Assert.False(a.SameAs(e));
    }

    // ── 控制器与清除联动（tasks 3.1/4.5） ──

    static readonly Dictionary<string, string> Zh = new()
    {
        ["Status.Loaded"] = "已加载 {0:N0} 行",
        ["Status.Filtering"] = "正在过滤…",
        ["Filter.Counter"] = "命中 {0:N0} / 共 {1:N0} 行 · 耗时 {2}",
        ["Filter.Duration.SubMillisecond"] = "< 1 ms",
        ["Filter.Duration.Milliseconds"] = "{0} ms",
        ["Filter.Duration.Seconds"] = "{0:0.0} s",
        ["Error.FilterFailed"] = "过滤失败",
        ["Error.FilterFailedReason"] = "过滤失败：{0}",
    };

    static readonly Dictionary<string, string> En = new()
    {
        ["Status.Loaded"] = "Loaded {0:N0} rows",
        ["Status.Filtering"] = "Filtering…",
        ["Filter.Counter"] = "Hits {0:N0} / {1:N0} rows · Time {2}",
        ["Filter.Duration.SubMillisecond"] = "< 1 ms",
        ["Filter.Duration.Milliseconds"] = "{0} ms",
        ["Filter.Duration.Seconds"] = "{0:0.0} s",
        ["Error.FilterFailed"] = "Filter failed",
        ["Error.FilterFailedReason"] = "Filter failed: {0}",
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

    sealed class FakeQuery(long[] hits) : IQueryPageSource, IDisposable
    {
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
            var start = Math.Max(0, before - count);
            var rows = new LogcorePageRow[before - start];
            for (var i = 0; i < rows.Length; i++)
            {
                rows[i] = new LogcorePageRow { Ord = (uint)hits[start + i] };
            }
            return new LogcorePage(rows, (uint)start);
        }

        public void Dispose() { }
    }

    sealed class Opener
    {
        public long[] Hits { get; set; } = [2, 5, 9];
        public int Opens { get; private set; }
        public List<string> Payloads { get; } = [];

        public IQueryPageSource Open(string json)
        {
            Opens++;
            lock (Payloads)
            {
                Payloads.Add(json);
            }
            return new FakeQuery(Hits);
        }
    }

    /// <summary>非法时间不发起查询，错误字段标记对应输入。</summary>
    [Fact]
    public async Task InvalidTimeDoesNotOpenQuery()
    {
        var opener = new Opener();
        var controller = new FilterController(MakeLoc(), opener.Open)
        {
            TimeFromInput = "12-06 10:00",
        };

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.True(controller.HasError);
        Assert.Equal(FilterConditions.TimeInvalid, controller.ErrorReasonKey);
        Assert.Equal(FilterField.TimeFrom, controller.ErrorField);
        Assert.Equal(0, opener.Opens);
    }

    /// <summary>合法时间与类别随载荷提交。</summary>
    [Fact]
    public async Task ValidTimeAndKindsApplied()
    {
        var opener = new Opener();
        var controller = new FilterController(MakeLoc(), opener.Open)
        {
            TimeFromInput = "12-06 10:00:00",
            TimeToInput = "12-06 11:00:00",
            CrashKinds = [0, 2],
        };

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal(1, opener.Opens);
        using var doc = JsonDocument.Parse(opener.Payloads[0], JsonOptions);
        Assert.Equal("12-06 10:00:00", doc.RootElement.GetProperty("timeRange").GetProperty("from").GetString());
        Assert.Equal([0, 2],
            doc.RootElement.GetProperty("crashKinds").EnumerateArray().Select(v => v.GetInt32()).ToArray());
        Assert.Equal([0, 2], controller.AppliedCrashKinds);
        Assert.Equal("12-06 10:00:00", controller.AppliedTimeFrom);
    }

    /// <summary>清除过滤联动清空时间区间与崩溃类别（spec 清除过滤清空高级面板条件）。</summary>
    [Fact]
    public async Task ClearResetsAdvancedInputs()
    {
        var opener = new Opener();
        var controller = new FilterController(MakeLoc(), opener.Open)
        {
            TimeFromInput = "12-06 10:00:00",
            CrashKinds = [1],
        };
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));

        var action = controller.Clear(null);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.Equal("", controller.TimeFromInput);
        Assert.Equal("", controller.TimeToInput);
        Assert.Empty(controller.CrashKinds);
    }

    /// <summary>仅时间区间未清除时 Clear 不是 Unchanged（AllInputsEmpty 含新字段）。</summary>
    [Fact]
    public void ClearWithOnlyTimeInputNotUnchanged()
    {
        var controller = new FilterController(MakeLoc(), new Opener().Open)
        {
            TimeToInput = "12-06 10:00:00",
        };

        Assert.Equal(FilterAction.Cleared, controller.Clear(null));
    }

    /// <summary>Reset（装载/采集清空路径）同样清空新字段。</summary>
    [Fact]
    public void ResetClearsAdvancedInputs()
    {
        var controller = new FilterController(MakeLoc(), new Opener().Open)
        {
            TimeFromInput = "12-06 10:00:00",
            CrashKinds = [3],
        };

        controller.Reset();

        Assert.Equal("", controller.TimeFromInput);
        Assert.Equal("", controller.TimeToInput);
        Assert.Empty(controller.CrashKinds);
    }

    // ── 视图模型（Esc 恢复 / 往返） ──

    sealed class StubView : IViewRowSource
    {
        public event Action? Changed { add { } remove { } }

        public ulong TotalRows { get; init; } = 1000;

        public bool HasFailedPages => false;

        public LogcorePageRow? TryGetRow(long index) => null;

        public LogcorePageRow? TryGetCachedRow(long index) => null;

        public void Prefetch(long start, int count) { }

        public Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count) =>
            Task.FromResult<LogcorePageRow[]?>([]);
    }

    static MainViewModel MakeViewModel(Opener opener)
    {
        var vm = new MainViewModel(MakeLoc(), opener.Open);
        vm.AttachDocumentForTest(new StubView(), 1000);
        return vm;
    }

    /// <summary>VM 条件往返并随载荷提交。</summary>
    [Fact]
    public async Task VmAdvancedRoundTrip()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.TimeFromText = "12-06 10:00:00";
        vm.CrashKinds = [0, 1];

        Assert.Equal("12-06 10:00:00", vm.TimeFromText);
        Assert.Equal([0, 1], vm.CrashKinds);

        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));

        using var doc = JsonDocument.Parse(opener.Payloads[0], JsonOptions);
        Assert.True(doc.RootElement.TryGetProperty("timeRange", out _));
        Assert.True(doc.RootElement.TryGetProperty("crashKinds", out _));
    }

    /// <summary>高级面板 Esc 恢复：回到已生效条件，未生效修改被放弃（design D8）。</summary>
    [Fact]
    public async Task RestoreAppliedAdvancedDiscardsPendingEdits()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.CrashKinds = [0];
        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));

        vm.TimeFromText = "12-06 10:00:00";   // 未生效修改
        vm.CrashKinds = [1, 2];

        vm.RestoreAppliedAdvanced();

        Assert.Equal("", vm.TimeFromText);
        Assert.Equal("", vm.TimeToText);
        Assert.Equal([0], vm.CrashKinds);
    }
}
