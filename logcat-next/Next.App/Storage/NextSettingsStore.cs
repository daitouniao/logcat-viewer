using System.Text.Encodings.Web;
using System.Text.Json;
using Next.App.Services;

namespace Next.App.Storage;

/// <summary>新壳设置（design D4）：带 schema 版本，键名 PascalCase。</summary>
public sealed class NextSettings
{
    public int? SchemaVersion { get; set; }
    public string? Lang { get; set; }
    public string? Theme { get; set; }

    /// <summary>最近打开的文件路径，最近在前；缺失或为空按空列表处理。</summary>
    public List<string>? RecentFiles { get; set; }

    /// <summary>
    /// 旧版单一全局列宽（DIP，整数）；只读迁移源：启动时迁移为 Logcat 格式记录的初值，
    /// 保存时不再回写该键（design D4 + 本 change D2）。
    /// </summary>
    public double[]? ColumnWidths { get; set; }

    /// <summary>
    /// 按源格式各成一套的列宽记录（键 = 描述符格式轴取值）；缺失键按该格式默认宽度处理。
    /// </summary>
    public Dictionary<string, double[]>? ColumnWidthsByFormat { get; set; }

    /// <summary>文件代理配置（本 change）；缺失或损坏按关闭处理。</summary>
    public FileProxySettings? FileProxy { get; set; }

    /// <summary>过滤收藏节（design D1）：四个维度各一个字符串数组，最近在前。</summary>
    public FavoriteSettings? Favorites { get; set; }
}

/// <summary>过滤收藏节：Tag / 正文 / APID / CTID 各一个字符串数组。</summary>
public sealed class FavoriteSettings
{
    public List<string>? Tag { get; set; }
    public List<string>? Message { get; set; }
    public List<string>? Apid { get; set; }
    public List<string>? Ctid { get; set; }
}

/// <summary>文件代理设置节：模式原样持久化，取值语义由文件代理契约解析。</summary>
public sealed class FileProxySettings
{
    /// <summary>关闭 / 开启 / 自动三态；原样保存，无法识别时由消费者回退关闭。</summary>
    public string? Mode { get; set; }

    /// <summary>手动接入的管道名（自动拉起时作为基础名）。</summary>
    public string? PipeName { get; set; }

    /// <summary>自动拉起的可执行文件；空表示手动接入。</summary>
    public string? LaunchFile { get; set; }

    /// <summary>自动拉起的参数模板（保留 <c>{pipe}</c> 占位符原样）。</summary>
    public string? LaunchArgs { get; set; }

    /// <summary>拉起超时（毫秒）。</summary>
    public int? LaunchTimeoutMs { get; set; }
}

/// <summary>设置文件读取用 DTO：列宽保留原始 JSON，字段级校验交给服务层（design D4）。</summary>
sealed class SettingsFile
{
    public int? SchemaVersion { get; set; }
    public string? Lang { get; set; }
    public string? Theme { get; set; }
    public List<string>? RecentFiles { get; set; }
    public JsonElement? ColumnWidths { get; set; }
    public JsonElement? ColumnWidthsByFormat { get; set; }
    public JsonElement? FileProxy { get; set; }

    /// <summary>收藏节按原始 JSON 读：逐维度逐条校验，坏条目只丢自身（design D3）。</summary>
    public JsonElement? Favorites { get; set; }
}

public interface INextSettingsStore
{
    NextSettings? Load();
    void Save(NextSettings settings);
}

/// <summary>
/// JSON 文件实现（design D4/D5）：缺失、损坏、版本不识别的文件一律按无设置处理；
/// 写入先落到同目录临时文件再整体替换；失败只留日志，不抛。
/// </summary>
public sealed class JsonNextSettingsStore : INextSettingsStore
{
    public const int CurrentSchemaVersion = 1;

    static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    readonly string _path;

    public JsonNextSettingsStore(string path) => _path = path;

    public NextSettings? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            var file = JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(_path), SerializerOptions);
            if (file?.SchemaVersion != CurrentSchemaVersion)
            {
                return null;
            }
            return new NextSettings
            {
                SchemaVersion = file.SchemaVersion,
                Lang = file.Lang,
                Theme = file.Theme,
                RecentFiles = RecentFilesList.Normalize(file.RecentFiles),
                ColumnWidths = ReadColumnWidths(file.ColumnWidths),
                ColumnWidthsByFormat = ReadColumnWidthsByFormat(file.ColumnWidthsByFormat),
                FileProxy = ReadFileProxy(file.FileProxy),
                Favorites = ReadFavorites(file.Favorites),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Save(NextSettings settings)
    {
        var toWrite = new Dictionary<string, object?>
        {
            ["SchemaVersion"] = CurrentSchemaVersion,
            ["Lang"] = settings.Lang,
            ["Theme"] = settings.Theme,
            ["RecentFiles"] = RecentFilesList.Normalize(settings.RecentFiles),
        };
        if (WriteFileProxy(settings.FileProxy) is { Count: > 0 } proxy)
        {
            toWrite["FileProxy"] = proxy;
        }
        if (WriteFavorites(settings.Favorites) is { Count: > 0 } favorites)
        {
            toWrite["Favorites"] = favorites;
        }
        // 旧版全局列宽键不再回写（只读迁移源，本 change D2）；按源格式分套写入
        if (settings.ColumnWidthsByFormat is { Count: > 0 } byFormat)
        {
            toWrite["ColumnWidthsByFormat"] = byFormat.ToDictionary(
                pair => pair.Key,
                pair => pair.Value
                    .Select(w => (int)Math.Round(w, MidpointRounding.AwayFromZero))
                    .ToArray());
        }
        var temp = _path + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temp, JsonSerializer.Serialize(toWrite, SerializerOptions));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception error)
        {
            TryDelete(temp);
            StartupLog.Write("ERROR", $"设置保存失败：{_path}", error);
        }
    }

    /// <summary>列宽按原始 JSON 读：非数组或含非数值时整组作废，不拖垮其他设置（design D4）。</summary>
    static double[]? ReadColumnWidths(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Array } array)
        {
            return null;
        }

        var widths = new double[array.GetArrayLength()];
        var i = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var value))
            {
                return null;
            }
            widths[i++] = value;
        }
        return widths;
    }

    /// <summary>
    /// 按源格式分套的列宽读：整体形状不符（非对象 / 键值非数组）整组作废；
    /// 单套记录损坏只丢弃该套，其余格式保留（spec：某格式记录损坏不影响其他格式）。
    /// </summary>
    static Dictionary<string, double[]>? ReadColumnWidthsByFormat(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        var result = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var pair in obj.EnumerateObject())
        {
            var widths = ReadColumnWidths(pair.Value);
            if (widths is not null)
            {
                result[pair.Name] = widths;
            }
        }
        return result;
    }

    /// <summary>文件代理节按字段容错读取：节形状不符整节作废，单字段类型不符只丢该字段。</summary>
    static FileProxySettings? ReadFileProxy(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        string? ReadString(string name) =>
            obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        int? ReadInt(string name) =>
            obj.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
                ? number
                : null;

        var proxy = new FileProxySettings
        {
            Mode = ReadString("Mode"),
            PipeName = ReadString("PipeName"),
            LaunchFile = ReadString("LaunchFile"),
            LaunchArgs = ReadString("LaunchArgs"),
            LaunchTimeoutMs = ReadInt("LaunchTimeoutMs"),
        };
        return proxy.Mode is null
            && proxy.PipeName is null
            && proxy.LaunchFile is null
            && proxy.LaunchArgs is null
            && proxy.LaunchTimeoutMs is null
                ? null
                : proxy;
    }

    /// <summary>只写已识别的非空字段；节为空时不落键。</summary>
    static Dictionary<string, object?> WriteFileProxy(FileProxySettings? proxy)
    {
        var section = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (proxy is null)
        {
            return section;
        }
        if (proxy.Mode is not null) section["Mode"] = proxy.Mode;
        if (proxy.PipeName is not null) section["PipeName"] = proxy.PipeName;
        if (proxy.LaunchFile is not null) section["LaunchFile"] = proxy.LaunchFile;
        if (proxy.LaunchArgs is not null) section["LaunchArgs"] = proxy.LaunchArgs;
        if (proxy.LaunchTimeoutMs is not null) section["LaunchTimeoutMs"] = proxy.LaunchTimeoutMs;
        return section;
    }

    /// <summary>
    /// 收藏节按原始 JSON 逐维度逐条读（design D3）：节形状不符整节作废；
    /// 单个维度键非数组只作废该维度，其余维度照常；数组内非文本与空白条目丢弃。
    /// </summary>
    static FavoriteSettings ReadFavorites(JsonElement? raw)
    {
        var favorites = new FavoriteSettings
        {
            Tag = ReadFavoriteList(raw, "Tag"),
            Message = ReadFavoriteList(raw, "Message"),
            Apid = ReadFavoriteList(raw, "Apid"),
            Ctid = ReadFavoriteList(raw, "Ctid"),
        };
        return favorites;
    }

    /// <summary>单个维度的收藏数组读：非数组时该维度按空列表处理（不影响其它维度）。</summary>
    static List<string> ReadFavoriteList(JsonElement? raw, string dimension)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(dimension, out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var values = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;   // 非文本条目丢弃（不拖垮其余条目）
            }
            var text = item.GetString();
            if (text is null)
            {
                continue;
            }
            values.Add(text);
        }
        return FilterFavorites.Normalize(values).ToList();
    }

    /// <summary>收藏节写出：只写已识别的维度键，空列表不落键。</summary>
    static Dictionary<string, object?> WriteFavorites(FavoriteSettings? favorites)
    {
        var section = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (favorites is null)
        {
            return section;
        }
        if (favorites.Tag is { Count: > 0 } tag) section["Tag"] = tag;
        if (favorites.Message is { Count: > 0 } message) section["Message"] = message;
        if (favorites.Apid is { Count: > 0 } apid) section["Apid"] = apid;
        if (favorites.Ctid is { Count: > 0 } ctid) section["Ctid"] = ctid;
        return section;
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // 清理残留失败不影响主流程
        }
    }
}

/// <summary>仅会话内使用：读永远为空，写丢弃。</summary>
public sealed class InMemorySettingsStore : INextSettingsStore
{
    public NextSettings? Load() => null;

    public void Save(NextSettings settings)
    {
    }
}
