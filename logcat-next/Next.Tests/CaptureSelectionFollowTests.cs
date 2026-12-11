using Next.App.Services;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 采集期选择保持与暂停跟随（spec 采集期实时刷新不清空行选择 / 选中记录暂停跟随）：
/// 实时计数刷新不重复通知供给；选择非空仅在启动中与运行中暂停跟随。
/// </summary>
public class CaptureSelectionFollowTests
{
    sealed class Opener
    {
        public long[] Hits { get; set; } = [2, 5, 9];
        public int Opens { get; private set; }

        public IQueryPageSource Open(string json)
        {
            Opens++;
            return new FakeQuery(Hits);
        }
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

    static MainViewModel MakeViewModel(Opener opener)
    {
        var vm = new MainViewModel(MarkTestSupport.Loc(), openQuery: opener.Open);
        vm.AttachDocumentForTest(new MarkTestSupport.StubView { TotalRows = 100 }, 100);
        return vm;
    }

    /// <summary>进入采集态并按输入生效一次实时过滤，返回生效后的供给。</summary>
    static async Task<(MainViewModel Vm, object? Provider)> ApplyCaptureFilterAsync(Opener opener, string input)
    {
        var vm = MakeViewModel(opener);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.Filter.LiveMode = true;
        vm.Filter.Input = input;
        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));
        return (vm, vm.Provider);
    }

    [Fact]
    public async Task LiveCountsRefreshDoesNotRaiseProvider()
    {
        var opener = new Opener();
        var (vm, provider) = await ApplyCaptureFilterAsync(opener, "hit");
        var raises = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Provider))
            {
                raises++;
            }
        };

        vm.Filter.UpdateLiveCounts(3, 150);   // 采集批次刷新：命中数与文档行数增长

        Assert.Same(provider, vm.Provider);   // 同一结果集，供给对象不变
        Assert.Equal(0, raises);              // 不重复发供给通知（窗口据此不再清空选择）
    }

    [Fact]
    public async Task ChangedConditionsStillReplaceProvider()
    {
        var opener = new Opener();
        var (vm, provider) = await ApplyCaptureFilterAsync(opener, "hit");

        vm.Filter.Input = "next";   // 条件变化：结果集整体替换
        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));

        Assert.NotSame(provider, vm.Provider);
        Assert.Same(vm.Filter.View, vm.Provider);   // 最终供给为新命中视图（窗口按替换清空选择）

        vm.Filter.Clear(null);      // 清除过滤：回到全量视图，同样构成替换
        Assert.Null(vm.Filter.View);
        Assert.NotSame(provider, vm.Provider);
    }

    [Fact]
    public async Task SelectionPausesFollowWhileCapturing()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);

        vm.SetCaptureStateForTest(CaptureState.Starting);
        vm.FollowEnabled = true;
        vm.NotifySelectionNonEmpty();
        Assert.False(vm.FollowEnabled);   // 启动中：选中即暂停跟随

        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FollowEnabled = true;
        vm.NotifySelectionNonEmpty();
        Assert.False(vm.FollowEnabled);   // 运行中：选中即暂停跟随
    }

    [Fact]
    public async Task SelectionOutsideCaptureKeepsFollow()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);   // 未进入采集态（Idle）

        vm.FollowEnabled = true;
        vm.NotifySelectionNonEmpty();

        Assert.True(vm.FollowEnabled);
    }

    [Fact]
    public async Task SelectionWhileStoppingKeepsFollow()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);

        vm.SetCaptureStateForTest(CaptureState.Stopping);
        vm.FollowEnabled = true;
        vm.NotifySelectionNonEmpty();

        Assert.True(vm.FollowEnabled);   // 停止收尾不动作
    }

    // ── 跟随与选择互斥（tasks 2.4，spec 选中记录暂停跟随 / 采集期实时刷新不清空行选择） ──

    /// <summary>采集暂停态切换过滤：选中行按收敛口径钉回，跟随保持暂停不自动贴底。</summary>
    [Fact]
    public async Task PausedCaptureFilterSwitchConvergesSelection()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.Filter.LiveMode = true;
        vm.Filter.Input = "hit";
        vm.NotifySelectionNonEmpty();   // 选中暂停跟随
        Assert.False(vm.FollowEnabled);

        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(500, rowOffset: 2, hasSelection: true));

        Assert.Equal(2, vm.ConsumeSelectionTarget());   // Resolve(500)=9 为文档行，命中视图行号 = 页 FirstOrd = 2
        Assert.False(vm.FollowEnabled);                 // 跟随保持暂停
    }

    /// <summary>采集运行中恢复跟随：请求清空选择（互斥）；跟随关闭与文件视图不触发。</summary>
    [Fact]
    public async Task FollowResumeWhileCapturingRequestsSelectionClear()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        var resumes = 0;
        vm.FollowResumedWhileCapturing += () => resumes++;

        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FollowEnabled = false;        // 先暂停（缺省即为跟随态）
        vm.FollowEnabled = true;
        Assert.Equal(1, resumes);        // 勾选跟随：互斥清空请求
        vm.NotifySelectionNonEmpty();    // 选中暂停跟随
        Assert.False(vm.FollowEnabled);

        vm.FollowEnabled = true;         // 重新勾选（或回底自动恢复）：再次请求清空
        Assert.Equal(2, resumes);
        Assert.True(vm.FollowEnabled);
    }

    /// <summary>文件视图无跟随语义：恢复路径不触发清空请求。</summary>
    [Fact]
    public async Task FollowResumeOutsideCaptureDoesNotRequestClear()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);   // Idle：文件视图
        var resumes = 0;
        vm.FollowResumedWhileCapturing += () => resumes++;

        vm.FollowEnabled = true;
        Assert.Equal(0, resumes);
        Assert.True(vm.FollowEnabled);
    }

    /// <summary>提升为文件视图：「跟随」开关复位为未勾选。</summary>
    [Fact]
    public async Task PromotedResetsFollowSwitch()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.SetCaptureStateForTest(CaptureState.Capturing);
        vm.FollowEnabled = true;
        Assert.True(vm.FollowEnabled);

        vm.SetCaptureStateForTest(CaptureState.Promoted);

        Assert.False(vm.FollowEnabled);
    }

    // ── 偏移透传（tasks 2.3，spec 清除过滤与恢复位置） ──

    /// <summary>清除过滤携带选中行恢复口径：滚动事件带源行号与偏移，收敛目标为源行号。</summary>
    [Fact]
    public async Task ClearFilterPassesSelectionRestore()
    {
        var opener = new Opener();
        var vm = MakeViewModel(opener);
        vm.Filter.Input = "hit";
        Assert.Equal(FilterAction.Applied, await vm.ApplyFilterAsync(0));

        (long Row, long Offset)? scroll = null;
        vm.ScrollRequested += (row, offset) => scroll = (row, offset);
        Assert.Equal(FilterAction.Cleared, vm.ClearFilter(500, rowOffset: 3, hasSelection: true));

        Assert.Equal((500, 3), scroll);                   // 恢复到源行 500、原屏幕偏移 3
        Assert.Equal(500, vm.ConsumeSelectionTarget());   // 收敛目标：全量视图该行必存活
    }
}
