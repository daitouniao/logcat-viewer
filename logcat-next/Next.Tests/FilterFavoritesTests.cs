using Xunit;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>
/// 过滤收藏（spec next/filter-favorites；tasks 2.1–2.4）：
/// 设置层容错读写、纯逻辑规则、收藏值形态与长度上限、按类清空与会话内降级。
/// </summary>
[Collection("startup-log")]
public class FilterFavoritesTests
{
    static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logcat-next-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static (NextSettingsService Service, string Path) CreateService()
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        return (new NextSettingsService(new JsonNextSettingsStore(path)), path);
    }

    static string WriteSettings(string json)
    {
        var path = Path.Combine(TempDirectory(), "next-settings.json");
        File.WriteAllText(path, json);
        return path;
    }

    // ── 2.1 设置层容错读写 ──

    [Fact]
    public void LoadsFavoritesFromSettings()
    {
        var path = WriteSettings("""
            { "SchemaVersion": 1, "Favorites": { "Tag": ["timeout"], "Apid": ["0x1234"] } }
            """);

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.NotNull(loaded);
        Assert.Equal(["timeout"], loaded!.Favorites?.Tag);
        Assert.Equal(["0x1234"], loaded.Favorites?.Apid);
    }

    [Fact]
    public void MissingFavoriteKeysYieldEmpty()
    {
        var path = WriteSettings("""{ "SchemaVersion": 1, "Lang": "en" }""");

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.NotNull(loaded);
        Assert.Empty(loaded!.Favorites?.Tag ?? []);
        Assert.Empty(loaded.Favorites?.Message ?? []);
        Assert.Empty(loaded.Favorites?.Apid ?? []);
        Assert.Empty(loaded.Favorites?.Ctid ?? []);
    }

    [Fact]
    public void IgnoresInvalidFavoriteEntries()
    {
        var path = WriteSettings("""
            { "SchemaVersion": 1, "Favorites": { "Tag": ["ok", "", "  ", 42, null] } }
            """);

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.Equal(["ok"], loaded?.Favorites?.Tag);
    }

    [Fact]
    public void TruncatesOverlongFavoritesOnLoad()
    {
        var many = string.Join(",", Enumerable.Range(0, 70).Select(i => $"\"t{i}\""));
        var path = WriteSettings($$"""{ "SchemaVersion": 1, "Favorites": { "Tag": [{{many}}] } }""");

        var loaded = new JsonNextSettingsStore(path).Load();

        var tag = loaded?.Favorites?.Tag ?? [];
        Assert.Equal(FilterFavorites.MaxPerDimension, tag.Count);
        Assert.Equal("t0", tag[0]);   // 保留最靠前（最近）的 60 条
        Assert.DoesNotContain("t60", tag);
    }

    [Fact]
    public void KeepsMostRecentWhenTruncating()
    {
        var many = string.Join(",", Enumerable.Range(0, 70).Select(i => $"\"t{i}\""));
        var path = WriteSettings($$"""{ "SchemaVersion": 1, "Favorites": { "Tag": [{{many}}] } }""");

        var loaded = new JsonNextSettingsStore(path).Load();

        var tag = loaded?.Favorites?.Tag ?? [];
        Assert.Equal("t59", tag[^1]);
    }

    [Fact]
    public void SavesFavoritesRoundTrip()
    {
        var (service, path) = CreateService();

        service.ToggleFavorite(FavoriteDimension.Tag, "timeout");
        service.ToggleFavorite(FavoriteDimension.Ctid, "0x0007");

        var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
        Assert.Equal(["timeout"], reloaded.FavoritesFor(FavoriteDimension.Tag));
        Assert.Equal(["0x0007"], reloaded.FavoritesFor(FavoriteDimension.Ctid));
    }

    [Fact]
    public void FavoriteSavePreservesOtherSettings()
    {
        var (service, path) = CreateService();
        service.SetLanguage("en");
        service.SetTheme("dark");
        service.AddRecentFile(@"C:\logs\a.log");

        service.ToggleFavorite(FavoriteDimension.Tag, "timeout");

        var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));
        Assert.Equal("en", reloaded.Lang);
        Assert.Equal("dark", reloaded.Theme);
        Assert.Equal([@"C:\logs\a.log"], reloaded.RecentFiles);
        Assert.Equal(["timeout"], reloaded.FavoritesFor(FavoriteDimension.Tag));
    }

    /// <summary>某维度键损坏（非数组）只作废该维度，其余维度与其它设置照常。</summary>
    [Fact]
    public void BrokenDimensionDoesNotAffectOthers()
    {
        var path = WriteSettings("""
            { "SchemaVersion": 1, "Lang": "en", "Favorites": { "Apid": "not-array", "Tag": ["timeout"] } }
            """);

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.Equal("en", loaded?.Lang);
        Assert.Empty(loaded?.Favorites?.Apid ?? []);
        Assert.Equal(["timeout"], loaded?.Favorites?.Tag ?? []);
    }

    /// <summary>收藏节整体形状不符时四个维度按空列表处理，其它设置不受影响。</summary>
    [Fact]
    public void BrokenFavoritesSectionDoesNotAffectOtherSettings()
    {
        var path = WriteSettings("""{ "SchemaVersion": 1, "Lang": "en", "Favorites": 42 }""");

        var loaded = new JsonNextSettingsStore(path).Load();

        Assert.Equal("en", loaded?.Lang);
        Assert.Empty(loaded?.Favorites?.Tag ?? []);
        Assert.Empty(loaded?.Favorites?.Message ?? []);
    }

    // ── 2.2 收藏归一化与切换纯逻辑 ──

    [Fact]
    public void TrimsAndDropsBlank()
    {
        var result = FilterFavorites.Normalize(["  timeout  ", "", "   "]);

        Assert.Equal(["timeout"], result);
    }

    [Fact]
    public void DedupesCaseInsensitiveKeepingFirst()
    {
        var result = FilterFavorites.Normalize(["ActivityManager", "activitymanager", "other"]);

        Assert.Equal(["ActivityManager", "other"], result);
    }

    [Fact]
    public void CapsAtSixty()
    {
        var raw = Enumerable.Range(0, 80).Select(i => $"t{i}").ToList();

        var result = FilterFavorites.Normalize(raw);

        Assert.Equal(FilterFavorites.MaxPerDimension, result.Count);
        Assert.Equal("t0", result[0]);
        Assert.Equal("t59", result[^1]);
    }

    [Fact]
    public void ToggleAddsNewestFirst()
    {
        var (items, added) = FilterFavorites.Toggle(["old"], "new");

        Assert.True(added);
        Assert.Equal(["new", "old"], items);
    }

    [Fact]
    public void ToggleRemovesExistingCaseInsensitive()
    {
        var (items, added) = FilterFavorites.Toggle(["ActivityManager"], "activitymanager");

        Assert.False(added);
        Assert.Empty(items);
    }

    [Fact]
    public void ToggleRejectsBlank()
    {
        var (items, added) = FilterFavorites.Toggle(["keep"], "   ");

        Assert.False(added);
        Assert.Equal(["keep"], items);
    }

    /// <summary>切换时超过上限从尾部淘汰最旧一条（spec 超过上限淘汰最旧）。</summary>
    [Fact]
    public void ToggleEvictsOldestBeyondCap()
    {
        var full = Enumerable.Range(0, FilterFavorites.MaxPerDimension).Select(i => $"t{i}").ToList();

        var (items, added) = FilterFavorites.Toggle(full, "new");

        Assert.True(added);
        Assert.Equal(FilterFavorites.MaxPerDimension, items.Count);
        Assert.Equal("new", items[0]);
        Assert.DoesNotContain("t59", items);   // 尾部最旧一条被淘汰
        Assert.Equal("t58", items[^1]);
    }

    // ── 2.3 收藏值形态与长度上限 ──

    [Fact]
    public void KeepsWholeTextAsSingleFavorite()
    {
        var (items, added) = FilterFavorites.Toggle([], "timeout anr");

        Assert.True(added);
        Assert.Equal(["timeout anr"], items);
    }

    [Fact]
    public void TruncatesOverlongFavoriteValue()
    {
        var longText = new string('x', FilterFavorites.MaxValueScalars + 50);

        var (items, added) = FilterFavorites.Toggle([], longText);

        Assert.True(added);
        Assert.Equal(FilterFavorites.MaxValueScalars, Assert.Single(items).Length);
    }

    [Fact]
    public void PreservesOriginalCasing()
    {
        var (items, added) = FilterFavorites.Toggle(["0xAbCd"], "0xABCD");

        Assert.False(added);
        Assert.Empty(items);

        var (fresh, freshAdded) = FilterFavorites.Toggle([], "0xAbCd");
        Assert.True(freshAdded);
        Assert.Equal(["0xAbCd"], fresh);
    }

    // ── 2.4 设置服务收藏入口 ──

    [Fact]
    public void MutationsPersistAcrossReload()
    {
        var (service, path) = CreateService();

        service.ToggleFavorite(FavoriteDimension.Message, "timeout");
        var reloaded = new NextSettingsService(new JsonNextSettingsStore(path));

        Assert.Equal(["timeout"], reloaded.FavoritesFor(FavoriteDimension.Message));
    }

    [Fact]
    public void ClearSeparatesDimensions()
    {
        var (service, _) = CreateService();
        service.ToggleFavorite(FavoriteDimension.Tag, "a");
        service.ToggleFavorite(FavoriteDimension.Message, "b");
        service.ToggleFavorite(FavoriteDimension.Apid, "c");
        service.ToggleFavorite(FavoriteDimension.Ctid, "d");

        service.ClearFavorites(FavoriteDimension.Tag);

        Assert.Empty(service.FavoritesFor(FavoriteDimension.Tag));
        Assert.Equal(["b"], service.FavoritesFor(FavoriteDimension.Message));
        Assert.Equal(["c"], service.FavoritesFor(FavoriteDimension.Apid));
        Assert.Equal(["d"], service.FavoritesFor(FavoriteDimension.Ctid));
    }

    [Fact]
    public void SessionOnlyKeepsFavoritesInMemory()
    {
        var service = new NextSettingsService(new InMemorySettingsStore());

        service.ToggleFavorite(FavoriteDimension.Tag, "timeout");

        Assert.Equal(["timeout"], service.FavoritesFor(FavoriteDimension.Tag));
    }

    /// <summary>仅会话内模式下收藏变更不落盘（内存存储丢弃写入）。</summary>
    [Fact]
    public void SessionOnlyDoesNotWriteFile()
    {
        var sessionPath = Path.Combine(TempDirectory(), "next-settings.json");
        var sessionOnly = new NextSettingsService(new InMemorySettingsStore());

        sessionOnly.ToggleFavorite(FavoriteDimension.Tag, "timeout");

        Assert.False(File.Exists(sessionPath));
        Assert.Equal(["timeout"], sessionOnly.FavoritesFor(FavoriteDimension.Tag));
    }

    // ── 3.7 双语文案 ──

    /// <summary>
    /// 收藏相关文案键双语在位（tasks 3.7 / 4.1）：按键取值比对，不用硬编码中文断言；
    /// 两语言取值互异（各有译文）且占位符索引一致。
    /// </summary>
    [Fact]
    public void FavoriteKeysExistInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh); // 先断言扫到了东西（防假绿）
        string[] keys =
        [
            "Filter.Favorites.Title", "Filter.Favorites.Add", "Filter.Favorites.Remove",
            "Filter.Favorites.Empty", "Filter.Favorites.Clear", "Filter.Favorites.ButtonTooltip",
            "Filter.Favorites.ClearConfirmTitle", "Filter.Favorites.ClearConfirmText",
            "Status.FavoriteAdded", "Status.FavoriteRemoved", "Status.FavoriteEmpty", "Status.FavoriteCleared",
        ];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
            Assert.NotEqual("", zh[key].Trim());
            Assert.NotEqual("", en[key].Trim());
            Assert.NotEqual(zh[key], en[key]);              // 双语各有译文（非同一串）
            Assert.Equal(Indices(zh[key]), Indices(en[key])); // 占位符索引一致
        }
    }

    /// <summary>
    /// 收藏文案经 <see cref="LocalizationService"/> 键取值：切换语言后取到对应语言的目录值
    /// （收藏数据不随语言变化，仅文案随语言切换）。
    /// </summary>
    [Fact]
    public void FavoriteKeysResolveThroughService()
    {
        var (zh, en) = RealStrings();
        var svc = new LocalizationService(zh, en, new FixedLangService(), () => "zh-CN");
        svc.Initialize(new NextSettings { Lang = "zh-CN" });

        var zhTitle = svc["Filter.Favorites.Title"];
        var zhEmpty = svc["Filter.Favorites.Empty"];
        svc.SetLanguage("en", save: false);
        var enTitle = svc["Filter.Favorites.Title"];
        var enEmpty = svc["Filter.Favorites.Empty"];

        Assert.Equal(zh["Filter.Favorites.Title"], zhTitle);
        Assert.Equal(zh["Filter.Favorites.Empty"], zhEmpty);
        Assert.Equal(en["Filter.Favorites.Title"], enTitle);
        Assert.Equal(en["Filter.Favorites.Empty"], enEmpty);
        Assert.NotEqual(zhTitle, enTitle);
        Assert.NotEqual(zhEmpty, enEmpty);
    }

    static (IReadOnlyDictionary<string, string> Zh, IReadOnlyDictionary<string, string> En) RealStrings()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        var zh = LocalizationService.LoadStrings(dir, "Strings.zh-CN.json");
        var en = LocalizationService.LoadStrings(dir, "Strings.en.json");
        return (zh, en);
    }

    static ISet<int> Indices(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"\{(\d+)(?::[^}]+)?\}")
            .Select(m => int.Parse(m.Groups[1].Value))
            .ToHashSet();

    sealed class FixedLangService : ISettingsService
    {
        public string? Lang => "zh-CN";

        public void SetLanguage(string langCode) { }
    }
}
