using Xunit;
using System.Text.Json;
using Next.App.Localization;
using Next.App.Storage;

namespace Next.Tests;

/// <summary>双语目录契约（tasks 4.1 / 4.2）：键集合、占位符、非空、启动来源、缺译回退。</summary>
public class LocalizationTests
{
    static (IReadOnlyDictionary<string, string> Zh, IReadOnlyDictionary<string, string> En) RealStrings()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        var zh = LocalizationService.LoadStrings(dir, "Strings.zh-CN.json");
        var en = LocalizationService.LoadStrings(dir, "Strings.en.json");
        return (zh, en);
    }

    static LocalizationService MakeService(
        IReadOnlyDictionary<string, string>? zh = null,
        IReadOnlyDictionary<string, string>? en = null,
        NextSettings? settings = null,
        string systemLang = "zh-CN") =>
        new(
            zh ?? new Dictionary<string, string>(),
            en ?? new Dictionary<string, string>(),
            new FixedSettingsService(settings ?? new NextSettings()),
            () => systemLang);

    sealed class FixedSettingsService(NextSettings value) : ISettingsService
    {
        public string? Lang => value.Lang;

        public void SetLanguage(string langCode) => value.Lang = langCode;
    }

    [Fact]
    public void KeySetsMatch()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh);
        Assert.Equal(zh.Keys.OrderBy(k => k, StringComparer.Ordinal), en.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>导出键双语在位（§一.4 口径：双语各断言，防单边漏键）。</summary>
    [Fact]
    public void ExportKeysExistInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh); // 先断言扫到了东西（防假绿）
        string[] keys =
        [
            "Menu.ExportMarked", "Menu.ExportSelected", "Export.SaveAsTitle", "Export.FileTypeLog",
            "Export.Progress", "Export.Completed", "Export.Cancelled", "Export.Failed",
            "Export.OpenQueryFailed", "Export.NothingToExport", "Status.ExportCancel",
            "Menu.ExportResultSet", "Export.OptionsTitle", "Export.Format", "Export.Gzip",
            "Export.Columns", "Export.Ok", "Export.Cancel", "Export.CompletedWithWarnings",
            "Export.InvalidArg.Path", "Export.InvalidArg.Format", "Export.InvalidArg.Columns",
            "Export.InvalidArg.Gzip", "Export.FileTypeText", "Export.FileTypeCsv", "Export.FileTypeJson",
        ];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
        }
        Assert.StartsWith("导出标记行", zh["Menu.ExportMarked"]);
        Assert.StartsWith("Export Marked", en["Menu.ExportMarked"]);
        Assert.StartsWith("正在导出", zh["Export.Progress"]);
        Assert.StartsWith("Exporting", en["Export.Progress"]);
        Assert.StartsWith("已导出", zh["Export.Completed"]);
        Assert.StartsWith("Exported", en["Export.Completed"]);
    }

    /// <summary>无命中 / 无标记提示键双语在位（本 change 任务 8.2，§一.4 口径）。</summary>
    [Fact]
    public void FilterHintKeysExistInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh); // 先断言扫到了东西（防假绿）
        string[] keys = ["Status.FilterNoHits", "Status.MarkedOnlyNoMarks"];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
        }
        Assert.Equal("当前过滤无命中", zh["Status.FilterNoHits"]);
        Assert.Equal("No rows match the current filter", en["Status.FilterNoHits"]);
        Assert.Equal("当前源没有标记行", zh["Status.MarkedOnlyNoMarks"]);
        Assert.Equal("No marked rows in the current source", en["Status.MarkedOnlyNoMarks"]);
    }

    /// <summary>文件变更检测与重载键双语在位（§一.4 口径：双语各断言，防单边漏键）。</summary>
    [Fact]
    public void FileChangeKeysExistInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh); // 先断言扫到了东西（防假绿）
        string[] keys =
        [
            "Menu.ReloadFile",
            "FileChange.ConfirmTitle", "FileChange.ConfirmText", "FileChange.MissingText",
            "FileChange.ConfirmOk", "Capture.ClearConfirmCancel",
        ];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
        }
        Assert.StartsWith("重新加载", zh["Menu.ReloadFile"]);
        Assert.StartsWith("Reload", en["Menu.ReloadFile"]);
        Assert.StartsWith("重新加载", zh["FileChange.ConfirmOk"]);
        Assert.StartsWith("Reload", en["FileChange.ConfirmOk"]);
        Assert.Equal("取消", zh["Capture.ClearConfirmCancel"]);
        Assert.Equal("Cancel", en["Capture.ClearConfirmCancel"]);
    }

    /// <summary>文件代理设置键双语在位（tasks 3.1：设置菜单与对话框）。</summary>
    [Fact]
    public void FileProxyKeysExistInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh); // 先断言扫到了东西（防假绿）
        string[] keys =
        [
            "Menu.Settings", "Menu.FileProxy", "FileProxy.Title", "FileProxy.Mode",
            "FileProxy.ModeOff", "FileProxy.ModeOn", "FileProxy.ModeAuto", "FileProxy.Manual",
            "FileProxy.PipeName", "FileProxy.PipeNameHint", "FileProxy.Auto",
            "FileProxy.LaunchFile", "FileProxy.LaunchArgs", "FileProxy.LaunchTimeout",
            "FileProxy.InvalidPipeName", "FileProxy.Preview", "FileProxy.Save", "FileProxy.Cancel",
            "Channel.Local", "Channel.FileProxy", "Channel.Capture",
            "Status.LoadingProxyGrowing", "Stage.Spooling",
            "FileProxy.HugeConfirmTitle", "FileProxy.HugeConfirmText", "FileProxy.HugeConfirmOk",
        ];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
        }
        Assert.StartsWith("设置", zh["Menu.Settings"]);
        Assert.StartsWith("Settings", en["Menu.Settings"]);
        Assert.StartsWith("文件代理", zh["Menu.FileProxy"]);
        Assert.StartsWith("File Proxy", en["Menu.FileProxy"]);
        Assert.Equal("关闭", zh["FileProxy.ModeOff"]);
        Assert.Equal("Off", en["FileProxy.ModeOff"]);
    }

    /// <summary>行右键菜单键双语在位（tasks 3.5）：文案双语各断言一次，取值与行数占位按模板拼装。</summary>
    [Fact]
    public void RowMenuKeysExistInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh); // 先断言扫到了东西（防假绿）
        string[] keys =
        [
            "Menu.Copy", "Menu.FilterByTag", "Menu.FilterByPid",
            "Menu.FilterByTid", "Menu.Mark", "Menu.Unmark", "Menu.ViewDetail",
        ];
        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"zh 缺 {key}");
            Assert.True(en.ContainsKey(key), $"en 缺 {key}");
        }
        Assert.StartsWith("复制（", zh["Menu.Copy"]);
        Assert.StartsWith("Copy (", en["Menu.Copy"]);
        Assert.StartsWith("按此 tag 过滤", zh["Menu.FilterByTag"]);
        Assert.StartsWith("Filter by this tag", en["Menu.FilterByTag"]);
        Assert.StartsWith("按此 PID 过滤", zh["Menu.FilterByPid"]);
        Assert.StartsWith("Filter by this PID", en["Menu.FilterByPid"]);
        Assert.StartsWith("按此 TID 过滤", zh["Menu.FilterByTid"]);
        Assert.StartsWith("Filter by this TID", en["Menu.FilterByTid"]);
        Assert.Equal("标记", zh["Menu.Mark"]);
        Assert.Equal("Mark", en["Menu.Mark"]);
        Assert.Equal("取消标记", zh["Menu.Unmark"]);
        Assert.Equal("Unmark", en["Menu.Unmark"]);
        Assert.Equal("查看完整记录", zh["Menu.ViewDetail"]);
        Assert.Equal("View full record", en["Menu.ViewDetail"]);
        // 取值 / 行数原样插入模板，不被翻译
        Assert.Contains("MyTag", string.Format(zh["Menu.FilterByTag"], "MyTag"));
        Assert.Contains("MyTag", string.Format(en["Menu.FilterByTag"], "MyTag"));
        Assert.Contains("3", string.Format(zh["Menu.Copy"], 3));
        Assert.Contains("3", string.Format(en["Menu.Copy"], 3));
    }

    /// <summary>占位符索引集合一致（{0:N0} 与 {0} 视为同一索引），避免格式错位。</summary>
    [Fact]
    public void PlaceholdersMatch()
    {        var (zh, en) = RealStrings();
        foreach (var (key, zhText) in zh)
        {
            Assert.Equal(Indices(zhText), Indices(en[key]));
        }
    }

    static ISet<int> Indices(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"\{(\d+)(?::[^}]+)?\}")
            .Select(m => int.Parse(m.Groups[1].Value))
            .ToHashSet();

    [Fact]
    public void NoEmptyTranslations()
    {
        var (zh, en) = RealStrings();
        Assert.All(zh, kv => Assert.NotEqual("", kv.Value.Trim()));
        Assert.All(en, kv => Assert.NotEqual("", kv.Value.Trim()));
    }

    /// <summary>启动语言：上次保存的选择优先于系统区域。</summary>
    [Theory]
    [InlineData("en", "ja-JP")]
    [InlineData("zh-CN", "en-US")]
    public void StartupPrefersSavedChoice(string saved, string system)
    {
        var svc = MakeService(settings: new NextSettings { Lang = saved }, systemLang: system);
        svc.Initialize(new NextSettings { Lang = saved });
        Assert.Equal(saved == "en", svc.IsEnglish);
    }

    /// <summary>无保存记录：中文系统取中文，其余一律英文。</summary>
    [Theory]
    [InlineData("zh-CN", false)]
    [InlineData("en-US", true)]
    [InlineData("ja-JP", true)]
    [InlineData("", true)]
    public void NonChineseEnglishSystemFallsBackToEnglish(string system, bool expectEnglish)
    {
        var svc = MakeService(systemLang: system);
        svc.Initialize(new NextSettings());
        Assert.Equal(expectEnglish, svc.IsEnglish);
    }

    /// <summary>缺译回退中文原文；两语言都没有的键兜底返回键本身（运行时防线，完整性由 KeySetsMatch 把关）。</summary>
    [Fact]
    public void MissingKeyFallsBackToChineseThenKey()
    {
        var svc = MakeService(
            zh: new Dictionary<string, string> { ["A"] = "中文" },
            en: new Dictionary<string, string>());
        svc.Initialize(new NextSettings { Lang = "en" });
        Assert.Equal("中文", svc["A"]);
        Assert.Equal("NotA.Key", svc["NotA.Key"]);
    }

    /// <summary>切换语言触发索引器变更通知（绑定自动刷新的机制基础）。
    /// Avalonia 11.3 只认 "Item" 作为索引器失效名，空名不会刷新绑定。</summary>
    [Fact]
    public void SetLanguageNotifiesAllBindings()
    {
        var svc = MakeService(settings: new NextSettings());
        svc.Initialize(new NextSettings());
        var notifications = new List<string?>();
        svc.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        svc.SetLanguage("en");
        Assert.Contains("Item", notifications);
        Assert.True(svc.IsEnglish);
    }

    /// <summary>切换语言不得清掉已持久化的主题选择（单写入入口整体落盘）。</summary>
    [Fact]
    public void SetLanguageKeepsSavedTheme()
    {
        var store = new FixedStore(new NextSettings { SchemaVersion = 1, Lang = "zh-CN", Theme = "dark" });
        var svc = new LocalizationService(
            new Dictionary<string, string> { ["A"] = "甲" },
            new Dictionary<string, string> { ["A"] = "A" },
            new NextSettingsService(store),
            () => "zh-CN");
        svc.Initialize(new NextSettings());
        svc.SetLanguage("en");
        Assert.Equal("en", store.Value?.Lang);
        Assert.Equal("dark", store.Value?.Theme);
    }

    /// <summary>设置 → 字号子菜单标题双语在位（档位为纯数字，不入词条）。</summary>
    [Fact]
    public void FontSizeMenuTitleExistsInBothLanguages()
    {
        var (zh, en) = RealStrings();
        Assert.NotEmpty(zh);
        Assert.True(zh.ContainsKey("Menu.FontSize"), "zh 缺 Menu.FontSize");
        Assert.True(en.ContainsKey("Menu.FontSize"), "en 缺 Menu.FontSize");
        Assert.Equal("字号", zh["Menu.FontSize"]);
        Assert.Equal("Font Size", en["Menu.FontSize"]);
    }

    sealed class FixedStore(NextSettings value) : INextSettingsStore
    {
        public NextSettings? Value { get; private set; } = value;

        public NextSettings? Load() => Value;

        public void Save(NextSettings settings) => Value = settings;
    }
}
