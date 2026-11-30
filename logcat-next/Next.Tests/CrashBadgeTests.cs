using Next.App.Services;
using Xunit;

namespace Next.Tests;

/// <summary>崩溃类别到角标字母与主题令牌键的映射（design D2）。</summary>
public class CrashBadgeTests
{
    /// <summary>四类已知崩溃各自映射到固定字母与令牌键。</summary>
    [Fact]
    public void MapsFourKnownKinds()
    {
        var cases = new (byte Kind, CrashBadgeKind Expected, string Glyph)[]
        {
            (0, CrashBadgeKind.Java, "J"),
            (1, CrashBadgeKind.Native, "N"),
            (2, CrashBadgeKind.Anr, "R"),
            (3, CrashBadgeKind.Tombstone, "T"),
        };

        foreach (var (kind, expected, glyph) in cases)
        {
            var mapped = CrashBadge.FromKind(kind);
            Assert.Equal(expected, mapped);
            Assert.Equal(glyph, CrashBadge.Glyph(mapped));
            Assert.EndsWith(".Badge", CrashBadge.BadgeBrushKey(mapped));
            Assert.EndsWith(".Row", CrashBadge.RowBrushKey(mapped));
        }

        // 四类的字母与令牌键两两不同
        Assert.Equal(4, cases.Select(c => CrashBadge.Glyph(CrashBadge.FromKind(c.Kind))).Distinct().Count());
        Assert.Equal(4, cases.Select(c => CrashBadge.BadgeBrushKey(CrashBadge.FromKind(c.Kind))).Distinct().Count());
    }

    /// <summary>超出现有范围的类别统一落到中性未知角标。</summary>
    [Fact]
    public void MapsUnknownKindToNeutral()
    {
        foreach (var kind in new byte[] { 4, 9, byte.MaxValue })
        {
            var mapped = CrashBadge.FromKind(kind);
            Assert.Equal(CrashBadgeKind.Unknown, mapped);
            Assert.Equal("?", CrashBadge.Glyph(mapped));
            Assert.Equal("Crash.Unknown.Badge", CrashBadge.BadgeBrushKey(mapped));
            Assert.Equal("Crash.Unknown.Row", CrashBadge.RowBrushKey(mapped));
        }
    }

    /// <summary>非崩溃无角标、无颜色键。</summary>
    [Fact]
    public void NonCrashHasNoBadge()
    {
        var mapped = CrashBadge.FromKind(null);
        Assert.Equal(CrashBadgeKind.None, mapped);
        Assert.Null(CrashBadge.Glyph(mapped));
        Assert.Null(CrashBadge.BadgeBrushKey(mapped));
        Assert.Null(CrashBadge.RowBrushKey(mapped));
    }
}
