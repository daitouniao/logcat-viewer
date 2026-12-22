using System.Diagnostics;
using Next.App.Localization;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 目录时间轴弹窗生命周期（dir-timeline tasks 3.1）：打开不阻塞、关闭即取消并释放。
/// 弹窗本身需要 Avalonia 控件树，本类在承载其状态的 <see cref="DirTimelineViewModel"/> 上验证契约。
/// </summary>
public class DirTimelineWindowTests
{
    [Fact]
    public void OpenDoesNotBlockMain()
    {
        var dir = TempDir(800);
        try
        {
            var vm = new DirTimelineViewModel(Loc(), dir);

            var watch = Stopwatch.StartNew();
            vm.Opened();
            watch.Stop();

            // 发起即返：枚举与时间探针在 core 线程，调用线程不做文件 IO
            Assert.True(watch.ElapsedMilliseconds < 2000, $"打开耗时 {watch.ElapsedMilliseconds}ms");
            Assert.True(vm.IsScanning);

            // 重复打开不重扫（弹窗单实例前提下不产生第二条后台任务）
            vm.Opened();
            Assert.True(vm.IsScanning);

            // 扫描在 core 线程推进，不依赖调用方：轮询到终态即停
            Assert.True(PumpToTerminal(vm), "扫描未在期限内终结");
            Assert.False(vm.IsScanning);
            vm.Close();
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void CloseCancelsScan()
    {
        var scan = new RecordingScan();
        var vm = new DirTimelineViewModel(Loc(), "any-dir", _ => scan);
        vm.Opened();
        Assert.True(vm.IsScanning);

        vm.Close();

        // 关闭即关：取消一次并释放作业，之后不再轮询
        Assert.Equal(1, scan.CancelCount);
        Assert.True(scan.Disposed);
        Assert.False(vm.IsScanning);

        vm.Tick();
        Assert.Equal(0, scan.PollCount);   // 关闭后不再取事件

        // 重复关闭幂等（不重复取消 / 释放）
        vm.Close();
        Assert.Equal(1, scan.CancelCount);
    }

    [Fact]
    public void TerminalReportStopsScanning()
    {
        var scan = new RecordingScan();
        var vm = new DirTimelineViewModel(Loc(), "any-dir", _ => scan);
        vm.Opened();
        scan.Pending.Add(new LogcoreDirEvent { Type = "file", Path = "a.log", Category = "text" });
        vm.Tick();
        Assert.True(vm.IsScanning);   // 非终态不作收尾

        scan.Pending.Add(new LogcoreDirEvent { Type = "done" });
        vm.Tick();
        Assert.False(vm.IsScanning);

        vm.Close();
        Assert.True(scan.Disposed);
    }

    [Fact]
    public void UnsupportedEngineShowsHint()
    {
        var vm = new DirTimelineViewModel(
            Loc(),
            "any-dir",
            _ => throw new NotSupportedException("logcore_begin_dir_scan 导出缺失"));

        vm.Opened();

        // 旧引擎缺导出：面板呈不可用提示，不抛给窗口、不进入扫描态
        Assert.True(vm.Unavailable);
        Assert.False(vm.IsScanning);
        Assert.Equal("引擎不支持目录扫描", vm.StatusText);

        vm.Tick();
        vm.Close();
        Assert.True(vm.Unavailable);
    }

    static bool PumpToTerminal(DirTimelineViewModel vm)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (vm.IsScanning && DateTime.UtcNow < deadline)
        {
            vm.Tick();
            Thread.Sleep(5);
        }
        return !vm.IsScanning;
    }

    static LocalizationService Loc()
    {
        var zh = new Dictionary<string, string>
        {
            ["DirTimeline.WindowTitle"] = "目录时间轴",
            ["DirTimeline.Directory"] = "目录",
            ["DirTimeline.Scanning"] = "正在扫描…",
            ["DirTimeline.EmptyHint"] = "扫描进行中",
            ["DirTimeline.Unsupported"] = "引擎不支持目录扫描",
        };
        return new LocalizationService(zh, zh, new NullSettings(), () => "zh-CN");
    }

    static string TempDir(int files)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"next-dirtimeline-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        for (var i = 0; i < files; i++)
        {
            File.WriteAllText(Path.Combine(dir, $"f{i:D4}.log"), "11-14 12:00:01.000  1  2 I Tag: x\n");
        }
        return dir;
    }

    static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    sealed class NullSettings : ISettingsService
    {
        public string? Lang => null;

        public void SetLanguage(string langCode) { }
    }

    /// <summary>记录调用的假扫描会话：验证关闭的取消 / 释放语义与轮询次数。</summary>
    sealed class RecordingScan : IDirScanSession
    {
        public List<LogcoreDirEvent> Pending { get; } = [];

        public int PollCount { get; private set; }

        public int CancelCount { get; private set; }

        public bool Disposed { get; private set; }

        public IReadOnlyList<LogcoreDirEvent> PollEvents()
        {
            PollCount++;
            var events = Pending.ToArray();
            Pending.Clear();
            return events;
        }

        public void Cancel() => CancelCount++;

        public void Dispose() => Disposed = true;
    }
}
