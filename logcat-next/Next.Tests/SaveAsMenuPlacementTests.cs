using System.Xml.Linq;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 另存为入口位置（design D3）：File 菜单项绑定原命令与可用性判定，
/// 采集工具栏不再保留同一入口，避免两处入口状态漂移。
/// </summary>
public class SaveAsMenuPlacementTests
{
    const string AxamlRelative = "logcat-next/Next.App/Views/MainWindow.axaml";

    [Fact]
    public void MenuItemBoundToSameCommand()
    {
        var fileMenu = FileMenu();
        var item = fileMenu.Elements(XName.Get("MenuItem", Ns))
            .FirstOrDefault(e => Attr(e, "Click") == "OnSaveAsClick");
        Assert.NotNull(item);
        Assert.Equal("{Binding CanSaveAs}", Attr(item!, "IsEnabled"));
    }

    [Fact]
    public void DisabledWhileCapturing()
    {
        // 可用性由 CanSaveAs 统一判定（其定义含 !CaptureActive），菜单项不得绕过
        var fileMenu = FileMenu();
        var item = fileMenu.Elements(XName.Get("MenuItem", Ns))
            .First(e => Attr(e, "Click") == "OnSaveAsClick");
        Assert.Contains("CanSaveAs", item.ToString());
    }

    [Fact]
    public void NoToolbarButton()
    {
        // 工具栏内不再有 OnSaveAsClick 入口
        var root = XDocument.Load(Path.Combine(RepoRoot(), AxamlRelative));
        var toolbar = root.Descendants(XName.Get("StackPanel", Ns))
            .First(e => e.Ancestors(XName.Get("Border", Ns)).Any(b =>
                Attr(b, "Background") == "{DynamicResource Surface.Panel}"));
        Assert.DoesNotContain("OnSaveAsClick", toolbar.ToString());
    }

    static XElement FileMenu()
    {
        var root = XDocument.Load(Path.Combine(RepoRoot(), AxamlRelative));
        return root.Descendants(XName.Get("MenuItem", Ns))
            .First(e => Attr(e, "Header") == "{loc:Loc Key=Menu.File}");
    }

    static string? Attr(XElement e, string name) => e.Attribute(XName.Get(name))?.Value;

    static string Ns => "https://github.com/avaloniaui";

    static string RepoRoot()
    {
        var attr = typeof(SaveAsMenuPlacementTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }
}
