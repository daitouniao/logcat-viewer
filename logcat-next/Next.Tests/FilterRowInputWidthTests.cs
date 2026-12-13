using Xunit;

namespace Next.Tests;

/// <summary>
/// 过滤行输入框宽度约束（spec next/message-filter「各控件与对应列对齐」）：
/// 主题默认给 TextBox 的 64 DIP 最小宽度会把 PID/TID（列最小 48）与 Tag（最小 60）撑到相邻列，
/// 造成输入框互相覆盖、列分隔线穿过输入框。这里钉住过滤行全部条件输入显式声明 MinWidth=0，
/// 宽度只由列宽决定。
/// </summary>
public class FilterRowInputWidthTests
{
    /// <summary>过滤行的条件输入框（含正文与 DLT 八维），与 MainWindow.axaml 的 x:Name 对齐。</summary>
    static readonly string[] FilterInputs =
    [
        "MinuteBox", "PidBox", "TidBox", "TagBox",
        "EcuBox", "SessionBox", "McntBox", "NoarBox",
        "TypeBox", "SubtypeBox", "ApidBox", "CtidBox", "FilterBox",
    ];

    [Fact]
    public void FilterRowInputsDeclareZeroMinWidth()
    {
        var window = Path.Combine(RepoRoot(), "logcat-next", "Next.App", "Views", "MainWindow.axaml");
        var xaml = File.ReadAllText(window);

        foreach (var name in FilterInputs)
        {
            var start = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
            Assert.True(start >= 0, $"未找到过滤行输入框 {name}");
            var end = xaml.IndexOf("/>", start, StringComparison.Ordinal);
            var element = xaml[start..end];
            Assert.Contains("MinWidth=\"0\"", element);
        }
    }

    /// <summary>
    /// 过滤行输入框宽度只随列宽：用户保存的窄列宽（PID/TID 48、Tag 60）都小于主题默认最小宽度 64，
    /// 若输入框不声明 MinWidth=0 就会撑到相邻列。此处固定「布局给出的宽度照原样生效」。
    /// </summary>
    [Fact]
    public void NarrowStoredColumnWidthsAreAppliedAsIs()
    {
        var layout = new Next.App.Services.ColumnLayout(
            Next.App.Services.ColumnLayout.LogcatDataColumns,
            new Dictionary<string, double>
            {
                ["row"] = 53, ["time"] = 80, ["pid"] = 48, ["tid"] = 48, ["level"] = 24, ["tag"] = 60,
            });

        Assert.Equal(48, layout.Widths[layout.IndexOf("pid")]);
        Assert.Equal(48, layout.Widths[layout.IndexOf("tid")]);
        Assert.Equal(60, layout.Widths[layout.IndexOf("tag")]);
    }

    /// <summary>
    /// 行首区（「仅看标记」勾选框 + 计数文本 + 高级条件入口）只占序号列，不得压到分钟输入：
    /// 序号列最小宽度须容纳 内边距 8 + 勾选框约 36 + 间距 4 + 入口 18 = 66。
    /// 用户此前保存的 53 会在装载时按最小值截断（spec app-storage 容错读取）。
    /// </summary>
    [Fact]
    public void StartPanelFitsRowColumnAtMinimumWidth()
    {
        const double checkboxWidth = 36;   // 「☐ [0]」实测宽度（12 号字）
        const double spacing = 4;          // FilterStartPanel.Spacing
        const double advancedEntry = 18;   // 高级条件入口宽度
        const double padding = Next.App.Controls.LogCanvas.TextPadding;

        var available = Next.App.Services.ColumnLayout.RowColumnMinWidth - padding;

        Assert.True(
            available >= checkboxWidth + spacing + advancedEntry,
            $"序号列最小宽度 {Next.App.Services.ColumnLayout.RowColumnMinWidth} 容纳不下过滤行行首区，会压到分钟输入");
    }

    static string RepoRoot()
    {
        var attr = typeof(FilterRowInputWidthTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }
}
