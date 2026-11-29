using System.Text.Json;
using Next.App.Services;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 「仅看标记」条件（tasks 3.1/3.2）：载荷字段、与关键词 AND 组合、等价判定、
/// 开关切换重建与清除联动。
/// </summary>
public class FilterMarkedOnlyTests
{
    sealed class Query : IQueryPageSource, IDisposable
    {
        public ulong RowCount => 2;

        public long? Resolve(long docRow) => 0;

        public LogcorePage GetPage(long start, int count)
        {
            var rows = new[]
            {
                new LogcorePageRow { Ord = 0 },
                new LogcorePageRow { Ord = 3 },
            };
            return new LogcorePage(rows, 0);
        }

        public LogcorePage GetPageBackward(long end, int count) => LogcorePage.Empty;

        public void Dispose() { }
    }

    sealed class Opener
    {
        public int Opens { get; private set; }

        public List<string> Payloads { get; } = [];

        public IQueryPageSource Open(string json)
        {
            Opens++;
            Payloads.Add(json);
            return new Query();
        }
    }

    static FilterController MakeController(Opener opener) =>
        new(MarkTestSupport.Loc(), opener.Open);

    /// <summary>只有开关：载荷写 markedOnly，不带 msg。</summary>
    [Fact]
    public void PayloadWithSwitchOnly()
    {
        using var doc = JsonDocument.Parse(FilterKeywords.BuildPayload([], markedOnly: true));

        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
        Assert.False(doc.RootElement.TryGetProperty("msg", out _));
    }

    /// <summary>关键词与开关同时生效：两个顶层条件并列（core 按 AND 组合）。</summary>
    [Fact]
    public void PayloadCombinesMessageAndSwitch()
    {
        using var doc = JsonDocument.Parse(FilterKeywords.BuildPayload(["timeout"], markedOnly: true));

        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
        Assert.Equal(["timeout"], doc.RootElement.GetProperty("msg")
            .GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToArray());
    }

    /// <summary>空关键词 + 开关开启照常开查询，不被当作清除。</summary>
    [Fact]
    public async Task EmptyKeywordsWithSwitchQueries()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.MarkedOnly = true;

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.True(controller.IsActive);
        Assert.Equal(1, opener.Opens);
        using var doc = JsonDocument.Parse(opener.Payloads[0]);
        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
    }

    /// <summary>空关键词 + 开关关闭才清除。</summary>
    [Fact]
    public async Task EmptyKeywordsWithSwitchOffClears()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);

        controller.Input = "   ";
        controller.MarkedOnly = false;
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(controller.IsActive);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>关键词与开关都未变化时回车不重建。</summary>
    [Fact]
    public async Task SameConditionsDoNotRebuild()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        Assert.Equal(FilterAction.Applied, await controller.ApplyAsync(0, 100));
        var view = controller.View;

        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Unchanged, action);
        Assert.Same(view, controller.View);
        Assert.Equal(1, opener.Opens);
    }

    /// <summary>开关变化立即重建并带上开关条件。</summary>
    [Fact]
    public async Task SwitchChangeRebuilds()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        await controller.ApplyAsync(0, 100);

        controller.MarkedOnly = true;
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal(2, opener.Opens);
        using var doc = JsonDocument.Parse(opener.Payloads[1]);
        Assert.True(doc.RootElement.GetProperty("markedOnly").GetBoolean());
        Assert.True(doc.RootElement.TryGetProperty("msg", out _));
    }

    /// <summary>关掉开关且保留关键词：重建为仅按关键词过滤。</summary>
    [Fact]
    public async Task SwitchOffWithKeywordsRebuildsWithoutSwitch()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.Input = "hit";
        controller.MarkedOnly = true;
        await controller.ApplyAsync(0, 100);

        controller.MarkedOnly = false;
        var action = await controller.ApplyAsync(0, 100);

        Assert.Equal(FilterAction.Applied, action);
        Assert.Equal(2, opener.Opens);
        using var doc = JsonDocument.Parse(opener.Payloads[1]);
        Assert.False(doc.RootElement.TryGetProperty("markedOnly", out _));
        Assert.True(doc.RootElement.TryGetProperty("msg", out _));
    }

    /// <summary>Esc / 清空输入：关闭开关并恢复全量。</summary>
    [Fact]
    public async Task ClearClosesSwitch()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.MarkedOnly = true;
        await controller.ApplyAsync(0, 100);

        var action = controller.Clear(null);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(controller.MarkedOnly);
        Assert.False(controller.IsActive);
        Assert.Equal("", controller.Input);
    }

    [Fact]
    public async Task ResetClosesSwitch()
    {
        var opener = new Opener();
        var controller = MakeController(opener);
        controller.MarkedOnly = true;
        await controller.ApplyAsync(0, 100);

        controller.Reset();

        Assert.False(controller.MarkedOnly);
        Assert.False(controller.IsActive);
        Assert.Null(controller.View);
    }
}
