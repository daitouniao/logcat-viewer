using Xunit;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// Esc 不再清除过滤（本 change 任务 7.x/D8）：日志区与空条件框 Esc 不改变条件、视图与快照；
/// 非空条件框 Esc 只清该输入；清除过滤的唯一入口是清空全部条件后回车。
/// 窗口 ESC 判定依赖 Avalonia 焦点状态，无法 headless 构造窗口，故沿
/// <see cref="FilterFocusGuardTests"/> 的源码解析模式断言接线，行为口径用 VM 断言。
/// </summary>
[Collection("app-storage")]
public class EscDoesNotClearFilterTests
{
    static string MainWindowSource()
    {
        var attr = typeof(EscDoesNotClearFilterTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        var root = (string)attr!.ConstructorArguments[1].Value!;
        return File.ReadAllText(Path.Combine(root, "logcat-next", "Next.App", "Views", "MainWindow.axaml.cs"));
    }

    static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"未找到方法：{signature}");
        var depth = 0;
        var i = source.IndexOf('{', start);
        var begin = i;
        for (; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[begin..(i + 1)];
                }
            }
        }
        return source[begin..];
    }

    /// <summary>日志区 Esc 不清除过滤：窗口 KeyDown 不再有清除路径。</summary>
    [Fact]
    public void LogAreaEscDoesNotClearFilter()
    {
        var source = MainWindowSource();

        Assert.DoesNotContain("ClearFilterAndFocus", source);
        var body = MethodBody(source, "async void OnKeyDown(");
        Assert.DoesNotContain("ClearFilter", body);
        Assert.DoesNotContain("Key.Escape", body);
    }

    /// <summary>空条件框 Esc 不清除其他条件；非空条件框 Esc 只清该框并重新生效。</summary>
    [Fact]
    public void EmptyConditionBoxEscKeepsOtherConditions()
    {
        var source = MainWindowSource();
        var body = MethodBody(source, "void OnConditionKeyDown(");

        Assert.Contains("Key.Escape", body);
        Assert.DoesNotContain("ClearFilter", body);
        Assert.Contains("ClearCondition(box)", body);
        Assert.Contains("ApplyFilterFromInputAsync", body);
        // 清空该框的分支以「非空文本」为前提
        Assert.Matches(@"if \(sender is TextBox box && !string\.IsNullOrEmpty\(box\.Text\)\)", body);
    }

    /// <summary>面板 Esc（级别 / 高级条件）仍放弃本次修改，未被一并移除。</summary>
    [Fact]
    public void PanelEscStillCancels()
    {
        var source = MainWindowSource();
        var advanced = MethodBody(source, "void OnAdvancedPanelKeyDown(");
        Assert.Contains("Key.Escape", advanced);
        Assert.Contains("_advancedCancel = true", advanced);
    }

    // ── 行为口径（VM）──

    sealed class TempScope : IDisposable
    {
        public string Root { get; }

        public TempScope()
        {
            Root = Path.Combine(Path.GetTempPath(), $"next-esc-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            var roots = new StorageRoots(Root, Path.Combine(Root, "temp"));
            AppStorage.Initialize(roots, NextSettingsService.Create(roots));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    static string WriteLog(string root)
    {
        var path = Path.Combine(root, $"esc-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, "11-24 10:00:00.000  1  1 I Tag : start line\n");
        return path;
    }

    static async Task PumpUntil(Task task, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(null);
            await Task.Delay(10);
        }
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(null);
        Assert.True(task.IsCompletedSuccessfully, "任务未在时限内完成");
        await task;
    }

    static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Esc 不清空快照：条件保持不变时快照与恢复行为不变。</summary>
    [Fact]
    public async Task EscKeepsSnapshotAndRestoreBehavior()
    {
        using var scope = new TempScope();
        var vm = new MainViewModel(MarkTestSupport.Loc());
        await PumpUntil(vm.LoadFileAsync(WriteLog(scope.Root)), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        vm.FilterText = "start";
        await PumpUntil(vm.ApplyFilterAsync(0), LoadTimeout);
        var snapshot = AppStorage.Current!.FilterStateFor("Logcat");
        Assert.NotNull(snapshot);

        // Esc 在日志区 / 空条件框不触发任何清除：条件与快照保持不变
        await PumpUntil(vm.ApplyFilterAsync(0), LoadTimeout);

        Assert.True(vm.IsFilterActive);
        Assert.Equal("start", vm.FilterText);
        var after = AppStorage.Current!.FilterStateFor("Logcat");
        Assert.NotNull(after);
        Assert.Equal(snapshot!.Message, after!.Message);
    }

    /// <summary>清除仍只由「清空全部条件后回车」触发，并写空快照（spec Esc 不清除过滤）。</summary>
    [Fact]
    public async Task ExplicitClearStillWipesSnapshot()
    {
        using var scope = new TempScope();
        var vm = new MainViewModel(MarkTestSupport.Loc());
        await PumpUntil(vm.LoadFileAsync(WriteLog(scope.Root)), LoadTimeout);
        await PumpUntil(vm.FilterRestoreTaskForTest, LoadTimeout);
        vm.FilterText = "start";
        await PumpUntil(vm.ApplyFilterAsync(0), LoadTimeout);
        Assert.NotNull(AppStorage.Current!.FilterStateFor("Logcat"));

        vm.FilterText = "";
        var action = await vm.ApplyFilterAsync(0);

        Assert.Equal(FilterAction.Cleared, action);
        Assert.False(vm.IsFilterActive);
        Assert.Null(AppStorage.Current!.FilterStateFor("Logcat"));
    }
}
