using System.Text.Json;
using Next.App;
using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 文本维度语义开关（change next-filter-copy-copy-marks A1）：载荷写出 op/case/exclude、
/// PID/TID 排除键、等价判定对开关敏感、控制层开关传递与复位。
/// </summary>
public class FilterOptionsTests
{
    static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true };

    static FilterParseResult Parse(
        string message = "", string tag = "", string pid = "", string tid = "",
        FilterTextOptions? messageOptions = null, FilterTextOptions? tagOptions = null,
        bool pidExclude = false, bool tidExclude = false, string ecu = "") =>
        FilterConditions.Parse(new FilterInputs(message, pid, tid, tag, "", 0, false,
            ecu, MessageOptions: messageOptions, TagOptions: tagOptions,
            PidExclude: pidExclude, TidExclude: tidExclude));

    static JsonDocument Payload(FilterConditionSet conditions) =>
        JsonDocument.Parse(conditions.BuildPayload(), JsonOptions);

    // ── 载荷 ──

    [Fact]
    public void DefaultOptions_OmitCaseAndExclude_KeepOr()
    {
        var conditions = Parse(message: "anr").Conditions!;
        using var doc = Payload(conditions);
        var msg = doc.RootElement.GetProperty("msg");
        Assert.Equal("or", msg.GetProperty("op").GetString());
        Assert.False(msg.TryGetProperty("case", out _));
        Assert.False(msg.TryGetProperty("exclude", out _));
    }

    [Fact]
    public void AllValuesAndCaseAndExclude_AreWrittenForMessage()
    {
        var conditions = Parse(message: "anr main", messageOptions: new FilterTextOptions(true, true, true)).Conditions!;
        using var doc = Payload(conditions);
        var msg = doc.RootElement.GetProperty("msg");
        Assert.Equal("and", msg.GetProperty("op").GetString());
        Assert.True(msg.GetProperty("case").GetBoolean());
        Assert.True(msg.GetProperty("exclude").GetBoolean());
    }

    [Fact]
    public void TagOptions_AreWrittenWithSubstringMatch()
    {
        var conditions = Parse(tag: "Activity", tagOptions: new FilterTextOptions(true, true, true)).Conditions!;
        using var doc = Payload(conditions);
        var tags = doc.RootElement.GetProperty("tags");
        Assert.Equal("substring", tags.GetProperty("match").GetString());
        Assert.Equal("and", tags.GetProperty("op").GetString());
        Assert.True(tags.GetProperty("case").GetBoolean());
        Assert.True(tags.GetProperty("exclude").GetBoolean());
    }

    [Fact]
    public void DltStringDimensions_KeepFixedContract()
    {
        var conditions = Parse(ecu: "MGUL").Conditions!;
        using var doc = Payload(conditions);
        var ecus = doc.RootElement.GetProperty("ecus");
        Assert.Equal("or", ecus.GetProperty("op").GetString());
        Assert.False(ecus.TryGetProperty("case", out _));
        Assert.False(ecus.TryGetProperty("exclude", out _));
    }

    [Fact]
    public void PidExclude_IsWrittenOnlyWhenEnabled()
    {
        var without = Parse(pid: "100").Conditions!;
        using (var doc = Payload(without))
        {
            Assert.False(doc.RootElement.GetProperty("pids").TryGetProperty("exclude", out _));
        }

        var with = Parse(pid: "100", pidExclude: true).Conditions!;
        using (var doc = Payload(with))
        {
            Assert.True(doc.RootElement.GetProperty("pids").GetProperty("exclude").GetBoolean());
        }

        var tid = Parse(tid: "200", tidExclude: true).Conditions!;
        using (var doc = Payload(tid))
        {
            Assert.True(doc.RootElement.GetProperty("tids").GetProperty("exclude").GetBoolean());
        }
    }

    // ── 等价判定 ──

    [Fact]
    public void SameAs_IgnoresIdenticalDefaults()
    {
        var left = Parse(message: "anr").Conditions!;
        var right = Parse(message: "anr").Conditions!;
        Assert.True(left.SameAs(right));
    }

    [Fact]
    public void SameAs_IsSensitiveToOptionChanges()
    {
        var baseline = Parse(message: "anr").Conditions!;
        Assert.False(baseline.SameAs(Parse(message: "anr", messageOptions: new FilterTextOptions(true)).Conditions!));
        Assert.False(baseline.SameAs(Parse(message: "anr", messageOptions: new FilterTextOptions(false, true)).Conditions!));
        Assert.False(baseline.SameAs(Parse(message: "anr", messageOptions: new FilterTextOptions(false, false, true)).Conditions!));
        Assert.False(baseline.SameAs(Parse(tag: "a").Conditions!));
        Assert.False(Parse(pid: "100").Conditions!.SameAs(Parse(pid: "100", pidExclude: true).Conditions!));
        Assert.False(Parse(tid: "100").Conditions!.SameAs(Parse(tid: "100", tidExclude: true).Conditions!));
    }

    // ── 控制层：开关传递与复位 ──

    sealed class EmptyQuery : IQueryPageSource, IDisposable
    {
        public bool Disposed { get; private set; }
        public ulong RowCount => 0;
        public long? Resolve(long docRow) => null;
        public LogcorePage GetPage(long start, int count) => LogcorePage.Empty;
        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Controller_CarriesOptionsIntoConditions_AndResetsOnClear()
    {
        var controller = new FilterController(MarkTestSupport.Loc(), json => new EmptyQuery());
        controller.MessageOptions = new FilterTextOptions(true, true, true);
        controller.TagOptions = new FilterTextOptions(false, true, false);
        controller.PidExclude = true;
        controller.TidExclude = true;
        controller.Input = "anr";
        controller.TagInput = "Activity";
        controller.PidInput = "100";

        controller.ApplyAsync(0, 100ul).GetAwaiter().GetResult();

        Assert.True(controller.IsActive);
        Assert.Equal(new FilterTextOptions(true, true, true), controller.AppliedMessageOptions);
        Assert.Equal(new FilterTextOptions(false, true, false), controller.AppliedTagOptions);

        controller.Clear(null);
        Assert.Equal(FilterTextOptions.Default, controller.MessageOptions);
        Assert.Equal(FilterTextOptions.Default, controller.TagOptions);
        Assert.False(controller.PidExclude);
        Assert.False(controller.TidExclude);
    }
}

/// <summary>
/// 复制为表格行拼装（A6）：行号起头、界面列序、崩溃行正文还原全文、不转义。
/// </summary>
public class TableCopyBuilderTests
{
    static LogcorePageRow Row(uint ord, string time = "12-06 09:00:00.000", int pid = 100, int tid = 200,
        string? tag = "Activity", byte level = 3, string message = "hello", byte[]? raw = null,
        byte? crashKind = null) => new()
    {
        Ord = ord,
        Time = time,
        Pid = pid,
        Tid = tid,
        Tag = tag,
        Level = level,
        Message = message,
        Raw = raw ?? System.Text.Encoding.UTF8.GetBytes($"{time} {pid}/{tid} {tag} {message}"),
        CrashKind = crashKind,
    };

    [Fact]
    public void BuildsNumberAndColumnsInUiOrder()
    {
        var text = TableCopyBuilder.Build(
            [Row(4, message: "a\tb")],
            ["time", "pid", "tid", "level", "tag", "message"],
            dltLayout: false);
        // 行号 = Ord + 1（纯数字）；单元格不转义：正文中的制表符原样保留
        Assert.Equal("5\t12-06 09:00:00.000\t100\t200\tI\tActivity\ta\tb", text);
    }

    [Fact]
    public void JoinsMultipleRowsWithNewline()
    {
        var text = TableCopyBuilder.Build(
            [Row(0), Row(1)],
            ["pid", "message"],
            dltLayout: false);
        Assert.Equal("1\t100\thello\n2\t100\thello", text);
    }

    [Fact]
    public void CrashRow_RestoresFullRawText()
    {
        var raw = System.Text.Encoding.UTF8.GetBytes("12-06 09:00:00.000 100/200 Activity FATAL EXCEPTION: full original");
        var text = TableCopyBuilder.Build(
            [Row(9, level: 5, message: "FATAL EXCEPTION: summary", raw: raw, crashKind: 0)],
            ["level", "message"],
            dltLayout: false);
        Assert.Equal("10\tE\t12-06 09:00:00.000 100/200 Activity FATAL EXCEPTION: full original", text);
    }

    [Fact]
    public void DltLayout_UsesDltColumnsAndSkipsLogcatColumns()
    {
        var row = new LogcorePageRow
        {
            Ord = 2,
            Time = "12-06 09:00:00.000",
            Level = 0,
            Ecu = "MGUL",
            Apid = "APP",
            Message = "msg",
            Raw = System.Text.Encoding.UTF8.GetBytes("raw"),
        };
        var text = TableCopyBuilder.Build([row], ["time", "ecu", "apid", "message"], dltLayout: true);
        // DLT 级别码 0：级别留空；不出现 logcat 专有列
        Assert.DoesNotContain("V\t", text);
        Assert.Equal("3\t12-06 09:00:00.000\tMGUL\tAPP\tmsg", text);
    }
}

/// <summary>
/// 清空全部标记（A9）：控制层清空与计数、视图模型确认链路（取消零副作用 / 确认清空 / 失败保持）。
/// </summary>
public class ClearMarksTests
{
    [Fact]
    public void ControllerClear_EmptiesCountAndRaises()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var controller = new MarkController(store);
        store.Mark(3);
        store.Mark(4);
        var raised = 0;
        controller.Changed += () => raised++;

        controller.Clear();

        Assert.Equal(0ul, controller.Count);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void ControllerClear_WriteFailure_PropagatesAndKeepsState()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var controller = new MarkController(store);
        controller.Toggle(3);   // 经控制层打标，控制层计数与标记同步
        store.ThrowOnWrite = true;   // 先打标后置失败开关：Mark 与 Clear 共用写失败注入
        Assert.Throws<InvalidOperationException>(() => controller.Clear());
        Assert.Equal(1ul, controller.Count);
    }

    static MainViewModel Vm() => new(MarkTestSupport.Loc());

    [Fact]
    public async Task VmClearAllMarks_Confirmed_ClearsAndReports()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var vm = Vm();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 10, store);
        vm.ToggleMark(3);
        Assert.True(vm.CanClearMarks);

        vm.ConfirmClearMarks = () => Task.FromResult(true);
        await vm.ClearAllMarksAsync();

        Assert.Equal(0ul, vm.MarkCount);
        Assert.Equal(MarkTestSupport.Loc()["Mark.Cleared"], vm.StatusText);
        Assert.False(vm.CanClearMarks);
    }

    [Fact]
    public async Task VmClearAllMarks_Cancelled_KeepsMarks()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var vm = Vm();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 10, store);
        vm.ToggleMark(3);

        vm.ConfirmClearMarks = () => Task.FromResult(false);
        await vm.ClearAllMarksAsync();

        Assert.Equal(1ul, vm.MarkCount);
        Assert.True(vm.CanClearMarks);
    }

    [Fact]
    public async Task VmClearAllMarks_Failure_KeepsMarksAndReports()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var vm = Vm();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 10, store);
        vm.ToggleMark(3);
        store.ThrowOnWrite = true;   // 先打标后置失败开关

        vm.ConfirmClearMarks = () => Task.FromResult(true);
        await vm.ClearAllMarksAsync();

        Assert.Equal(1ul, vm.MarkCount);
        Assert.Equal(MarkTestSupport.Loc()["Mark.Failed"], vm.StatusText);
    }

    [Fact]
    public async Task VmClearAllMarks_NoMarks_EntryDisabled()
    {
        var store = new MarkTestSupport.FakeMarkStore();
        var vm = Vm();
        vm.AttachDocumentForTest(new MarkTestSupport.StubView(), 10, store);
        Assert.False(vm.CanClearMarks);
        await vm.ClearAllMarksAsync(); // 门控拦截，无副作用
        Assert.Equal(0ul, vm.MarkCount);
    }

    [Fact]
    public async Task VmOptions_ProxyIntoController()
    {
        var vm = Vm();
        vm.MessageOptions = new FilterTextOptions(true, true, false);
        vm.TagOptions = new FilterTextOptions(false, false, true);
        vm.PidExclude = true;
        Assert.Equal(new FilterTextOptions(true, true, false), vm.Filter.MessageOptions);
        Assert.Equal(new FilterTextOptions(false, false, true), vm.Filter.TagOptions);
        Assert.True(vm.Filter.PidExclude);
    }
}
