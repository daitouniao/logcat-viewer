using System.Xml.Linq;
using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>
/// 整行文字按级别着色（design D1）：所有纯文本列取该行 Level.X 前景 token，
/// 标记行行号保留 Mark.Foreground，崩溃角标与选中底色不被级别色覆盖。
/// token 键由决策函数给出，两套主题的实际存在性在此解析源文件断言。
/// </summary>
public class LogRowLevelColorTests
{
    static readonly (byte Level, string Name)[] Levels =
    [
        (0, "Unknown"), (1, "Verbose"), (2, "Debug"), (3, "Info"),
        (4, "Warn"), (5, "Error"), (6, "Fatal"), (7, "Assert"),
    ];

    [Fact]
    public void LightThemeAllTextColumns()
    {
        var palette = Palette("Light");
        foreach (var (level, name) in Levels)
        {
            var paint = RowTextPaint.For(level, marked: false);
            Assert.Equal($"Level.{name}", paint.LevelBrushKey);
            Assert.Equal(paint.LevelBrushKey, paint.NumberBrushKey);
            Assert.True(palette.ContainsKey(paint.LevelBrushKey), $"Light 缺少 token：{paint.LevelBrushKey}");
        }
    }

    [Fact]
    public void DarkThemeAllTextColumns()
    {
        var palette = Palette("Dark");
        foreach (var (level, name) in Levels)
        {
            var paint = RowTextPaint.For(level, marked: false);
            Assert.Equal($"Level.{name}", paint.LevelBrushKey);
            Assert.Equal(paint.LevelBrushKey, paint.NumberBrushKey);
            Assert.True(palette.ContainsKey(paint.LevelBrushKey), $"Dark 缺少 token：{paint.LevelBrushKey}");
        }
    }

    [Fact]
    public void PreservesSemanticColumns()
    {
        foreach (var (level, _) in Levels)
        {
            var paint = RowTextPaint.For(level, marked: true);
            Assert.Equal("Mark.Foreground", paint.NumberBrushKey);
            Assert.StartsWith("Level.", paint.LevelBrushKey);
        }
        // 崩溃角标仍由 CrashPaint 决定，级别色不覆盖其语义色
        Assert.Equal("J", CrashPaint.For(0).BadgeGlyph);
    }

    static Dictionary<string, string> Palette(string theme)
    {
        var attr = typeof(LogRowLevelColorTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        var root = (string)attr!.ConstructorArguments[1].Value!;
        var path = Path.Combine(root, "logcat-next", "Next.App", "Assets", "DesignTokens.axaml");
        var doc = XDocument.Load(path);
        var xKey = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        var brush = XName.Get("SolidColorBrush", "https://github.com/avaloniaui");
        var dict = doc.Descendants(XName.Get("ResourceDictionary", "https://github.com/avaloniaui"))
            .First(d => d.Attribute(xKey)?.Value == theme);
        return dict.Elements(brush)
            .ToDictionary(b => b.Attribute(xKey)!.Value, b => b.Attribute("Color")!.Value, StringComparer.Ordinal);
    }
}
