using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Next.App.Storage;
using Xunit;

namespace Next.Tests;

/// <summary>设置菜单字号入口：纯数字五档、唯一选中态模式、既有入口保留（tasks 5.1 / 5.2）。</summary>
public class FontSizeMenuTests
{
    const string Ns = "https://github.com/avaloniaui";
    const string AxamlRelative = "logcat-next/Next.App/Views/MainWindow.axaml";

    static string RepoRoot() =>
        Assembly.GetExecutingAssembly()
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(a => a.Key == "RepoRoot").Value!;

    static XElement SettingsMenu()
    {
        var root = XDocument.Load(Path.Combine(RepoRoot(), AxamlRelative));
        return root.Descendants(XName.Get("MenuItem", Ns))
            .First(e => Attr(e, "Header") == "{loc:Loc Key=Menu.Settings}");
    }

    static string? Attr(XElement element, string name) =>
        element.Attribute(XName.Get(name))?.Value;

    [Fact]
    public void FontSizeSubmenuHasFivePlainNumericRadioItems()
    {
        var submenu = SettingsMenu().Elements(XName.Get("MenuItem", Ns))
            .First(e => Attr(e, "Header") == "{loc:Loc Key=Menu.FontSize}");
        var items = submenu.Elements(XName.Get("MenuItem", Ns)).ToList();

        Assert.Equal("OnFontSizeMenuOpened", Attr(submenu, "SubmenuOpened"));
        Assert.Equal(LogFontSizes.Allowed.Length, items.Count);
        Assert.Equal(
            LogFontSizes.Allowed.Select(s => s.ToString()).ToArray(),
            items.Select(e => Attr(e, "Header")).ToArray());
        Assert.Equal(
            LogFontSizes.Allowed.Select(s => s.ToString()).ToArray(),
            items.Select(e => Attr(e, "Tag")).ToArray());
        Assert.All(items, item =>
        {
            Assert.Equal("Radio", Attr(item, "ToggleType"));
            Assert.Equal("OnFontSizeClick", Attr(item, "Click"));
        });
    }

    [Fact]
    public void ExistingSettingsEntriesRemainInPlace()
    {
        var headers = SettingsMenu().Elements(XName.Get("MenuItem", Ns))
            .Select(e => Attr(e, "Header")).ToArray();

        Assert.Contains("{loc:Loc Key=Menu.FileProxy}", headers);
        Assert.Contains("{loc:Loc Key=Menu.DltTypes}", headers);
        var root = XDocument.Load(Path.Combine(RepoRoot(), AxamlRelative));
        var topMenus = root.Descendants(XName.Get("MenuItem", Ns))
            .Select(e => Attr(e, "Header")).ToArray();
        Assert.Contains("{loc:Loc Key=Menu.Language}", topMenus);
        Assert.Contains("{loc:Loc Key=Menu.Theme}", topMenus);
    }

    [Fact]
    public void OnlySubmenuTitleIsLocalizedAndPresentInBothLanguages()
    {
        var dir = Path.Combine(RepoRoot(), "logcat-next", "Next.App", "Assets");
        using var zh = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "Strings.zh-CN.json")));
        using var en = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "Strings.en.json")));

        Assert.Equal("字号", zh.RootElement.GetProperty("Menu.FontSize").GetString());
        Assert.Equal("Font Size", en.RootElement.GetProperty("Menu.FontSize").GetString());
        foreach (var size in LogFontSizes.Allowed)
        {
            var key = size.ToString();
            Assert.False(zh.RootElement.TryGetProperty(key, out _));
            Assert.False(en.RootElement.TryGetProperty(key, out _));
        }
    }
}
