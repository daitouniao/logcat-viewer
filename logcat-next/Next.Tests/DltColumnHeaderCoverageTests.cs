using Xunit;
using Next.App.Services;

namespace Next.Tests;

/// <summary>
/// 表头覆盖（spec next/log-view-rendering「表头与可见列一一对应」）：
/// 列池中每个数据列（序号列除外）在表头画布里都有对应元素，且在窗口的表头登记表中注册；
/// 任何一列缺项都会让该列出现「有数据、无表头」的空白列位，故用 XAML / 代码文本断言拦截。
/// </summary>
public class DltColumnHeaderCoverageTests
{
    /// <summary>列标识 → 表头元素名；新增列须同批在此登记，否则测试失败。</summary>
    static readonly Dictionary<string, string> HeaderElements = new(StringComparer.Ordinal)
    {
        ["row"] = "HeaderNum",
        ["time"] = "HeaderTime",
        ["timestamp"] = "HeaderTimestamp",
        ["pid"] = "HeaderPid",
        ["tid"] = "HeaderTid",
        ["level"] = "HeaderLevel",
        ["tag"] = "HeaderTag",
        ["ecu"] = "HeaderEcu",
        ["session"] = "HeaderSession",
        ["mcnt"] = "HeaderMcnt",
        ["noar"] = "HeaderNoar",
        ["type"] = "HeaderType",
        ["subtype"] = "HeaderSubtype",
        ["apid"] = "HeaderApid",
        ["ctid"] = "HeaderCtid",
        ["message"] = "HeaderMessage",
    };

    [Fact]
    public void DltColumnPoolHasHeaderElementAndRegistration()
    {
        var views = Path.Combine(RepoRoot(), "logcat-next", "Next.App", "Views");
        var xaml = File.ReadAllText(Path.Combine(views, "MainWindow.axaml"));
        var code = File.ReadAllText(Path.Combine(views, "MainWindow.axaml.cs"));

        foreach (var columnId in ColumnLayout.DltColumnPool.Append(ColumnLayout.RowColumnId))
        {
            Assert.True(
                HeaderElements.TryGetValue(columnId, out var element),
                $"列池新增了列 {columnId}，但没有登记它的表头元素");
            Assert.True(
                xaml.Contains($"x:Name=\"{element}\"", StringComparison.Ordinal),
                $"表头画布缺少 {element}（列 {columnId} 会呈现为空白表头）");
            // 序号列在登记表里用常量键，正文列由独立的正文表头承载（不在这张登记表里），其余列用字面量列标识
            if (columnId == ColumnLayout.MessageColumnId)
            {
                continue;
            }
            var key = columnId == ColumnLayout.RowColumnId
                ? "ColumnLayout.RowColumnId"
                : $"\"{columnId}\"";
            Assert.True(
                code.Contains($"[{key}] = {element}", StringComparison.Ordinal),
                $"表头登记表缺少列 {columnId} → {element} 的映射，该列表头不会呈现");
        }
    }

    /// <summary>缺省可见列是列池的子集：这里钉住时间戳列在缺省列集里，避免「有列无表头」再次出现。</summary>
    [Fact]
    public void DefaultVisibleColumnsAllCovered()
    {
        foreach (var columnId in ColumnLayout.DltDataColumns.Append(ColumnLayout.RowColumnId))
        {
            Assert.True(HeaderElements.ContainsKey(columnId), columnId);
        }
        Assert.Contains("timestamp", ColumnLayout.DltDataColumns);
    }

    static string RepoRoot()
    {
        var attr = typeof(DltColumnHeaderCoverageTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }
}
