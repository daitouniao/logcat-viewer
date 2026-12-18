using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>最近文件菜单展示规则（design D5/D6/D7 + next-recent-menu-fit）：存在性过滤、网络路径、宽度省略与禁用。</summary>
public class RecentFilesMenuTests
{
    const string Missing = @"C:\logs\gone.log";
    const string Present = @"C:\logs\here.log";
    const string Network = @"\\server\share\remote.log";

    [Fact]
    public void HidesMissingLocalEntry()
    {
        var model = RecentFilesMenu.Build([Present, Missing], p => p != Missing);

        Assert.True(model.IsEnabled);
        Assert.Equal([Present], model.Entries.Select(e => e.FullPath));
        Assert.Equal([Missing], model.MissingLocalPaths);
    }

    [Fact]
    public void ReportsMissingLocalEntryForRemoval()
    {
        var stored = new List<string> { Present, Missing };

        var model = RecentFilesMenu.Build(stored, p => p != Missing);

        Assert.Equal([Missing], model.MissingLocalPaths);
        Assert.Equal([Present, Missing], stored);   // 构建函数只上报，不直接改输入
    }

    [Fact]
    public void ShowsNetworkEntryWithoutProbe()
    {
        var probes = 0;
        var model = RecentFilesMenu.Build([Network], _ =>
        {
            probes++;
            return false;
        });

        Assert.True(model.IsEnabled);
        Assert.Equal([Network], model.Entries.Select(e => e.FullPath));
        Assert.Equal(0, probes);
    }

    [Fact]
    public void TreatsProbeFailureAsMissing()
    {
        var model = RecentFilesMenu.Build([Present], _ => throw new IOException("probe failed"));

        Assert.False(model.IsEnabled);
        Assert.Empty(model.Entries);
        Assert.Equal([Present], model.MissingLocalPaths);
    }

    [Fact]
    public void DisablesWhenNoVisibleEntry()
    {
        Assert.False(RecentFilesMenu.Build([], _ => true).IsEnabled);
        Assert.False(RecentFilesMenu.Build([Missing], _ => false).IsEnabled);
    }

    /// <summary>省略边界：恰好等于显示宽度预算原样显示，超过才省略。</summary>
    [Fact]
    public void ElidesOnlyBeyondLimit()
    {
        var budget = RecentFilesMenu.DefaultDisplayWidthBudget;
        var exact = new string('x', budget);
        var over = new string('x', budget + 1);
        Assert.Equal(exact, RecentFilesMenu.ElideMiddle(exact, budget));
        var elided = RecentFilesMenu.ElideMiddle(over, budget);
        Assert.Contains("…", elided);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(elided) <= budget);
    }

    /// <summary>默认预算由宽度推导得出；超长路径按显示宽度省略、保留末尾文件名与原路径。</summary>
    [Fact]
    public void LongerDisplayLimit()
    {
        var budget = RecentFilesMenu.DefaultDisplayWidthBudget;
        Assert.True(budget > RecentFilesMenu.MinDisplayWidthBudget);
        var tail = new string('b', 60) + ".log";
        var path = @"C:\logs\" + new string('a', 90) + @"\" + tail;
        var model = RecentFilesMenu.Build([path], _ => true);

        var entry = Assert.Single(model.Entries);
        Assert.Contains("…", entry.DisplayText);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(entry.DisplayText) <= budget);
        Assert.StartsWith(@"C:\logs\", entry.DisplayText, StringComparison.Ordinal);
        Assert.EndsWith(tail, entry.DisplayText, StringComparison.Ordinal);
        Assert.Equal(path, entry.FullPath);
    }

    /// <summary>省略判定按显示宽度预算而非 char 数，且宽度计量可注入。</summary>
    [Fact]
    public void ElidesByDisplayWidthNotCharCount()
    {
        var path = @"\\server\share\" + new string('x', 40) + @"\crash.log";
        var custom = (string s) => s.Length * 3;

        var elided = RecentFilesMenu.ElideMiddle(path, 60, custom);

        Assert.Contains("…", elided);
        Assert.True(custom(elided) <= 60);
        Assert.EndsWith("crash.log", elided, StringComparison.Ordinal);
    }

    /// <summary>中文/全角按 2 单位计量，与同预算 ASCII 的可见长度一致。</summary>
    [Fact]
    public void WideCharsCountMoreThanAscii()
    {
        const int budget = 20;
        var ascii = new string('a', 20);
        var wide = new string('中', 10);

        Assert.Equal(20, RecentFilesMenu.EstimateDisplayWidth(ascii));
        Assert.Equal(20, RecentFilesMenu.EstimateDisplayWidth(wide));
        Assert.Equal(ascii, RecentFilesMenu.ElideMiddle(ascii, budget));
        Assert.Equal(wide, RecentFilesMenu.ElideMiddle(wide, budget));

        var elided = RecentFilesMenu.ElideMiddle(new string('中', 11), budget);
        Assert.Contains("…", elided);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(elided) <= budget);
    }

    [Fact]
    public void ExactBudgetKeepsFullPath()
    {
        const string path = @"C:\logs\a.log";
        var width = RecentFilesMenu.EstimateDisplayWidth(path);

        Assert.Equal(path, RecentFilesMenu.ElideMiddle(path, width));
        Assert.Equal(path, RecentFilesMenu.ElideMiddle(path, width + 5));
        Assert.Contains("…", RecentFilesMenu.ElideMiddle(path, width - 1));
    }

    [Fact]
    public void ZeroAndTinyBudget()
    {
        Assert.Equal(string.Empty, RecentFilesMenu.ElideMiddle(Present, 0));
        Assert.Equal("…", RecentFilesMenu.ElideMiddle(Present, 1));

        var tiny = RecentFilesMenu.ElideMiddle(@"C:\long\very_long_name.txt", 8);
        Assert.Contains("…", tiny);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(tiny) <= 8);
        Assert.EndsWith(".txt", tiny, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesTrailingFileName()
    {
        var path = @"\\server\share\" + new string('a', 80) + @"\crash_badges_test_log.log";

        var model = RecentFilesMenu.Build([path], _ => true, 60);
        var entry = Assert.Single(model.Entries);

        Assert.Contains("…", entry.DisplayText);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(entry.DisplayText) <= 60);
        Assert.EndsWith("crash_badges_test_log.log", entry.DisplayText, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsFileNameAndParentDirectory()
    {
        var path = @"C:\" + new string('x', 60) + @"\logs\report.log";

        var elided = RecentFilesMenu.ElideMiddle(path, 40);

        Assert.Contains("…", elided);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(elided) <= 40);
        Assert.EndsWith(@"logs\report.log", elided, StringComparison.Ordinal);
        Assert.StartsWith(@"C:\", elided, StringComparison.Ordinal);
    }

    [Fact]
    public void DistinguishesDeepPathsWithSamePrefix()
    {
        var common = @"\\server\share\" + new string('a', 60) + @"\";
        var first = RecentFilesMenu.ElideMiddle(common + @"teamA\crash.log", 40);
        var second = RecentFilesMenu.ElideMiddle(common + @"teamB\crash.log", 40);

        Assert.NotEqual(first, second);
        Assert.EndsWith(@"teamA\crash.log", first, StringComparison.Ordinal);
        Assert.EndsWith(@"teamB\crash.log", second, StringComparison.Ordinal);
    }

    [Fact]
    public void FallsBackToFileNameTailAndExtensionWhenBudgetTiny()
    {
        var elided = RecentFilesMenu.ElideMiddle(@"C:\logs\supercalifragilistic_crash_2026.log", 12);

        Assert.Contains("…", elided);
        Assert.True(RecentFilesMenu.EstimateDisplayWidth(elided) <= 12);
        Assert.EndsWith(".log", elided, StringComparison.Ordinal);
        Assert.DoesNotContain("supercalifragilistic", elided, StringComparison.Ordinal);
    }

    [Fact]
    public void BudgetMonotonicWithAvailableWidth()
    {
        var previous = 0;
        foreach (var available in new[] { 300.0, 400.0, 600.0, 800.0, 1200.0 })
        {
            var layout = RecentFilesMenu.DeriveLayout(available, 1400.0);
            Assert.True(layout.DisplayWidthBudget >= previous);
            previous = layout.DisplayWidthBudget;
        }
        Assert.True(previous > RecentFilesMenu.DeriveLayout(300.0, 1400.0).DisplayWidthBudget);
    }

    [Fact]
    public void BudgetHasConservativeFloor()
    {
        var layout = RecentFilesMenu.DeriveLayout(1.0, 1.0);

        Assert.True(layout.DisplayWidthBudget >= RecentFilesMenu.MinDisplayWidthBudget);
        Assert.True(layout.MenuMaxWidth <= 1);
    }

    [Fact]
    public void WidthClampedByScreenMargin()
    {
        var layout = RecentFilesMenu.DeriveLayout(5000.0, 640.0);

        Assert.True(layout.MenuMaxWidth <= 640);
        Assert.True(layout.HeaderMaxWidth <= 640);
    }

    [Fact]
    public void BudgetAndMaxWidthShareSource()
    {
        var wide = RecentFilesMenu.DeriveLayout(900.0, 1400.0);
        var clamped = RecentFilesMenu.DeriveLayout(900.0, 600.0);

        Assert.Equal(600, clamped.MenuMaxWidth);
        Assert.True(clamped.DisplayWidthBudget < wide.DisplayWidthBudget);
        Assert.Equal((int)Math.Round(wide.MenuMaxWidth - 24.0), wide.HeaderMaxWidth);
    }

    /// <summary>显示长度变化不改变规模口径：上限仍由存储层 MaxCount=10 决定（本函数只显示传入集合）。</summary>
    [Fact]
    public void CapStillTen()
    {
        Assert.Equal(10, RecentFilesList.MaxCount);
        var paths = Enumerable.Range(0, 15).Select(i => $@"C:\logs\file{i}.log").ToArray();
        var capped = RecentFilesList.Normalize(paths);
        Assert.Equal(10, capped.Count);
    }

    [Fact]
    public void KeepsShortPathUnchanged()
    {
        var model = RecentFilesMenu.Build([Present], _ => true);

        var entry = Assert.Single(model.Entries);
        Assert.Equal(Present, entry.DisplayText);
        Assert.Equal(Present, entry.FullPath);
    }
}
