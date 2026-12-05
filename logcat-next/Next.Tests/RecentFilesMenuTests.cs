using Xunit;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>最近文件菜单展示规则（design D5/D6/D7）：存在性过滤、网络路径、省略与禁用。</summary>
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

    /// <summary>省略边界：恰好等于上限原样显示，超过一个字符才省略。</summary>
    [Fact]
    public void ElidesOnlyBeyondLimit()
    {
        var limit = RecentFilesMenu.MaxDisplayLength;
        var exact = new string('x', limit);
        var over = new string('x', limit + 1);
        Assert.Equal(exact, RecentFilesMenu.ElideMiddle(exact, limit));
        Assert.Equal(limit, RecentFilesMenu.ElideMiddle(over, limit).Length);
        Assert.Contains("…", RecentFilesMenu.ElideMiddle(over, limit));
    }

    /// <summary>显示上限已调为 120：超长路径按新上限省略，仍是首尾保留 + 原路径不变。</summary>
    [Fact]
    public void LongerDisplayLimit()
    {
        Assert.Equal(120, RecentFilesMenu.MaxDisplayLength);
        var path = @"C:\logs\" + new string('a', 90) + @"\" + new string('b', 60) + ".log";
        var model = RecentFilesMenu.Build([path], _ => true);

        var entry = Assert.Single(model.Entries);
        Assert.Equal(RecentFilesMenu.MaxDisplayLength, entry.DisplayText.Length);
        Assert.Contains("…", entry.DisplayText);
        Assert.StartsWith(@"C:\logs\", entry.DisplayText, StringComparison.Ordinal);
        Assert.EndsWith(".log", entry.DisplayText, StringComparison.Ordinal);
        Assert.Equal(path, entry.FullPath);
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
