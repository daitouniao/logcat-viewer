using System.Xml.Linq;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 设备列表布局（design D4）：ComboBox 加宽到 300，且位于按钮行最右
/// （其后只有设备刷新按钮，无采集操作按钮）。
/// </summary>
public class DevicePickerLayoutTests
{
    const string AxamlRelative = "logcat-next/Next.App/Views/MainWindow.axaml";

    [Fact]
    public void WidenedAndRightAligned()
    {
        var root = XDocument.Load(Path.Combine(RepoRoot(), AxamlRelative));
        var combo = root.Descendants(XName.Get("ComboBox", Ns))
            .First(e => Attr(e, "x:Name") == "DeviceCombo");
        Assert.Equal("300", Attr(combo, "Width"));

        var bar = combo.Parent!;
        var children = bar.Elements().ToList();
        var comboIdx = children.IndexOf(combo);
        var after = children.Skip(comboIdx + 1).ToList();
        // 设备 ComboBox 之后只剩刷新按钮；采集 Start/Stop/Clear 均在其之前
        Assert.Single(after);
        Assert.Equal("OnRefreshDevicesClick", Attr(after[0].DescendantsAndSelf(XName.Get("Button", Ns)).First(), "Click"));
        Assert.True(children.Take(comboIdx).Any(e => Attr(e.DescendantsAndSelf(XName.Get("Button", Ns)).FirstOrDefault(), "Click") == "OnStartCaptureClick"));
    }

    static string? Attr(XElement? e, string name)
    {
        if (e is null) return null;
        var ns = name.StartsWith("x:") ? "http://schemas.microsoft.com/winfx/2006/xaml" : "";
        var local = name.StartsWith("x:") ? name[2..] : name;
        return e.Attribute(XName.Get(local, ns))?.Value;
    }

    static string Ns => "https://github.com/avaloniaui";

    static string RepoRoot()
    {
        var attr = typeof(DevicePickerLayoutTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }
}
