using System.Text.RegularExpressions;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 过滤条件焦点让位判定防回归（本 change 任务 4.4 / design D5）：
/// 条件框集合必须是唯一数据源——隧道绑定与 <c>IsFilterControlFocused</c> 共用，
/// 且 DLT 八框（dlt-columns-redefine 新增）必须收进集合。历史教训：DLT 框
/// 加入界面后未纳入快捷键让位判定，shift+m 等窗口快捷键在输入框内被误触发。
/// 判定本体依赖 Avalonia 焦点状态，无法 headless 构造窗口，故沿
/// <see cref="ThemeTokenTests"/> 的源码解析模式断言接线，不依赖运行时。
/// </summary>
public class FilterFocusGuardTests
{
    static string MainWindowSource()
    {
        var root = RepoRoot();
        return File.ReadAllText(Path.Combine(root, "logcat-next", "Next.App", "Views", "MainWindow.axaml.cs"));
    }

    static string RepoRoot()
    {
        var attr = typeof(ThemeTokenTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }

    /// <summary>条件框集合初始化里覆盖全部 13 框（logcat 五框 + 时间框 + DLT 八框），新增框不许绕过集合。</summary>
    [Fact]
    public void ConditionBoxCollectionCoversAllThirteenBoxes()
    {
        var source = MainWindowSource();
        var match = Regex.Match(source, @"_conditionBoxes = new Control\[\] \{ (?<boxes>[^}]+) \};");
        Assert.True(match.Success, "未找到 _conditionBoxes 集合初始化；条件框必须收进唯一数据源集合");

        string[] expected =
        [
            "FilterBox", "MinuteBox", "PidBox", "TidBox", "TagBox",
            "EcuBox", "SessionBox", "McntBox", "NoarBox", "TypeBox",
            "SubtypeBox", "ApidBox", "CtidBox",
        ];
        var declared = match.Groups["boxes"].Value;
        foreach (var box in expected)
        {
            Assert.Contains(box, declared);
        }
    }

    /// <summary>快捷键让位判定走共享集合遍历，不得逐框枚举（防新增框漏接）。</summary>
    [Fact]
    public void FocusGuardUsesSharedCollection()
    {
        var source = MainWindowSource();
        Assert.Matches(
            @"bool IsFilterControlFocused\(\) =>\s*_conditionBoxes\.Any",
            source);
        Assert.DoesNotMatch(
            @"bool IsFilterControlFocused\(\) =>\s*EcuBox\.IsKeyboardFocusWithin",
            source);
    }

    /// <summary>窗口 KeyDown 与装载后焦点归还两处入口都经由该判定，删判定即失败。</summary>
    [Fact]
    public void KeyDownAndFocusReturnBothGuardOnPredicate()
    {
        var source = MainWindowSource();
        var calls = Regex.Matches(source, @"IsFilterControlFocused\(\)").Count;
        // 定义 + OnKeyDown 让位 + Provider 变更后焦点归还，至少三处出现
        Assert.True(calls >= 3, $"IsFilterControlFocused 调用点不足（{calls} 处），快捷键让位或焦点归还可能被删");
    }
}
