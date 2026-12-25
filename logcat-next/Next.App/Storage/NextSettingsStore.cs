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
    /// 按源格式各成一套的列宽记录（键 = 描述符格式轴取值，值 = 列标识 → 宽度）；
    /// 缺失键按该格式默认宽度处理（本 change D8）。
    /// </summary>
    public Dictionary<string, Dictionary<string, double>>? ColumnWidthsByFormat { get; set; }

    /// <summary>
    /// 按源格式记录的被隐藏列标识集合（本 change D7）；缺该格式键时取描述符缺省可见列。
    /// </summary>
    public Dictionary<string, List<string>>? HiddenColumnsByFormat { get; set; }

    /// <summary>DLT 消息类型四类显示勾选（本 change D9）；缺失按四类全勾选。</summary>
    public DltTypeSettings? DltTypes { get; set; }

    /// <summary>文件代理配置（本 change）；缺失或损坏按关闭处理。</summary>
    public FileProxySettings? FileProxy { get; set; }

    /// <summary>过滤收藏节（design D1）：四个维度各一个字符串数组，最近在前。</summary>
    public FavoriteSettings? Favorites { get; set; }

    /// <summary>主窗口几何（DIP 单位，design D4）：缺失或损坏按缺省几何与正常态处理。</summary>
    public WindowGeometrySettings? WindowGeometry { get; set; }

    /// <summary>日志列表字号档位；仅 9/10/11/12/14 有效，缺失或非法按缺省 10。</summary>
    public int? LogFontSize { get; set; }

    /// <summary>
    /// 按源格式各成一套的过滤快照（键 = 描述符格式轴取值，本 change D1）：
    /// 缺失键按未设置过滤处理；某格式清除后其键移除。
    /// </summary>
    public Dictionary<string, FilterSnapshotSettings>? FilterByFormat { get; set; }
}

/// <summary>
/// 某源格式的过滤快照（本 change D1）：记录最后一次成功生效的条件原文与开关；
/// 缺失字段按未设置该项处理。
/// </summary>
public sealed class FilterSnapshotSettings
{
    public string? Message { get; set; }
    public string? Pid { get; set; }
    public string? Tid { get; set; }
    public string? Tag { get; set; }
    public string? Minute { get; set; }
    public string? Ecu { get; set; }
    public string? Session { get; set; }
    public string? Mcnt { get; set; }
    public string? Noar { get; set; }
    public string? Type { get; set; }
    public string? Subtype { get; set; }
    public string? Apid { get; set; }
    public string? Ctid { get; set; }
    public string? TimeFrom { get; set; }
    public string? TimeTo { get; set; }

    /// <summary>级别位掩码（0 = 未启用）。</summary>
    public int LevelMask { get; set; }

    /// <summary>崩溃类别勾选（0–3）；空集合视为未启用。</summary>
    public List<int>? CrashKinds { get; set; }

    public FilterTextOptionsSettings? MessageOptions { get; set; }
    public FilterTextOptionsSettings? TagOptions { get; set; }
    public bool PidExclude { get; set; }
    public bool TidExclude { get; set; }
    public bool MarkedOnly { get; set; }

    /// <summary>快照是否表达任何条件：全空快照等价于未设置过滤（不落键、不恢复）。</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Message)
        && string.IsNullOrWhiteSpace(Pid)
        && string.IsNullOrWhiteSpace(Tid)
        && string.IsNullOrWhiteSpace(Tag)
        && string.IsNullOrWhiteSpace(Minute)
        && string.IsNullOrWhiteSpace(Ecu)
        && string.IsNullOrWhiteSpace(Session)
        && string.IsNullOrWhiteSpace(Mcnt)
        && string.IsNullOrWhiteSpace(Noar)
        && string.IsNullOrWhiteSpace(Type)
        && string.IsNullOrWhiteSpace(Subtype)
        && string.IsNullOrWhiteSpace(Apid)
        && string.IsNullOrWhiteSpace(Ctid)
        && string.IsNullOrWhiteSpace(TimeFrom)
        && string.IsNullOrWhiteSpace(TimeTo)
        && LevelMask == 0
        && CrashKinds is not { Count: > 0 }
        && (MessageOptions?.IsDefault ?? true)
        && (TagOptions?.IsDefault ?? true)
        && !PidExclude
        && !TidExclude
        && !MarkedOnly;
}

/// <summary>快照里的文本维度开关（本 change D1）：仅「全部命中 / 区分大小写 / 排除」三项。</summary>
public sealed class FilterTextOptionsSettings
{
    public bool AllValues { get; set; }
    public bool CaseSensitive { get; set; }
    public bool Exclude { get; set; }

    /// <summary>是否与缺省口径一致（任一命中 / 忽略大小写 / 不排除）。</summary>
    public bool IsDefault => !AllValues && !CaseSensitive && !Exclude;
}

/// <summary>主窗口几何：位置与尺寸均为 DIP（design D4），最大化时保存最后一次正常态几何。</summary>
public sealed class WindowGeometrySettings
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>日志字号档位约定（spec next/desktop-integration）。</summary>
public static class LogFontSizes
{
    public const int Default = 10;
    public static readonly int[] Allowed = [9, 10, 11, 12, 14];

    public static bool IsAllowed(int size) => Array.IndexOf(Allowed, size) >= 0;

    /// <summary>字号→行高线性派生（design D5）：保持 12→17 基线，每档至少变化 1 DIP。</summary>
    public static double RowHeightFor(int size) => size + 5;
}

/// <summary>过滤收藏节：Tag / 正文 / APID / CTID 各一个字符串数组。</summary>
public sealed class FavoriteSettings
{
    public List<string>? Tag { get; set; }
    public List<string>? Message { get; set; }
    public List<string>? Apid { get; set; }
    public List<string>? Ctid { get; set; }
}

/// <summary>DLT 消息类型显示勾选：四类各一个布尔开关，缺失按全勾选。</summary>
public sealed class DltTypeSettings
{
    public bool Log { get; set; } = true;
    public bool AppTrace { get; set; } = true;
    public bool NwTrace { get; set; } = true;
    public bool Control { get; set; } = true;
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
    public JsonElement? HiddenColumnsByFormat { get; set; }
    public JsonElement? DltTypes { get; set; }
    public JsonElement? FileProxy { get; set; }

    /// <summary>收藏节按原始 JSON 读：逐维度逐条校验，坏条目只丢自身（design D3）。</summary>
    public JsonElement? Favorites { get; set; }
    public JsonElement? WindowGeometry { get; set; }
    public JsonElement? LogFontSize { get; set; }

    /// <summary>过滤快照按原始 JSON 读：整节、单格式条目与单字段三层容错（本 change D1）。</summary>
    public JsonElement? FilterByFormat { get; set; }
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

    /// <summary>构造即初始化（design D1）：清理历史中断残骸后再进入读写；失败静默不阻断。</summary>
    public JsonNextSettingsStore(string path)
    {
        _path = path;
        AtomicWriteResidue.Cleanup(path);
    }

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
                HiddenColumnsByFormat = ReadHiddenColumnsByFormat(file.HiddenColumnsByFormat),
                DltTypes = ReadDltTypes(file.DltTypes),
                FileProxy = ReadFileProxy(file.FileProxy),
                Favorites = ReadFavorites(file.Favorites),
                WindowGeometry = ReadWindowGeometry(file.WindowGeometry),
                LogFontSize = ReadLogFontSize(file.LogFontSize),
                FilterByFormat = ReadFilterByFormat(file.FilterByFormat),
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
                pair => pair.Value.ToDictionary(
                    width => width.Key,
                    width => (object)(int)Math.Round(width.Value, MidpointRounding.AwayFromZero)));
        }
        if (settings.HiddenColumnsByFormat is { Count: > 0 } hidden)
        {
            toWrite["HiddenColumnsByFormat"] = hidden.ToDictionary(
                pair => pair.Key,
                pair => (object)pair.Value.ToArray());
        }
        if (settings.DltTypes is { } types)
        {
            toWrite["DltTypes"] = new Dictionary<string, object?>
            {
                ["Log"] = types.Log,
                ["AppTrace"] = types.AppTrace,
                ["NwTrace"] = types.NwTrace,
                ["Control"] = types.Control,
            };
        }
        if (settings.WindowGeometry is { } geometry
            && double.IsFinite(geometry.X) && double.IsFinite(geometry.Y)
            && double.IsFinite(geometry.Width) && geometry.Width > 0
            && double.IsFinite(geometry.Height) && geometry.Height > 0)
        {
            toWrite["WindowGeometry"] = new Dictionary<string, object?>
            {
                ["X"] = geometry.X,
                ["Y"] = geometry.Y,
                ["Width"] = geometry.Width,
                ["Height"] = geometry.Height,
                ["Maximized"] = geometry.Maximized,
            };
        }
        if (settings.LogFontSize is { } fontSize && LogFontSizes.IsAllowed(fontSize))
        {
            toWrite["LogFontSize"] = fontSize;
        }
        if (WriteFilterByFormat(settings.FilterByFormat) is { Count: > 0 } filters)
        {
            toWrite["FilterByFormat"] = filters;
        }
        // 临时文件名按进程与写入批次唯一（design D9）：多实例并存时互不取走对方的半写文件
        var temp = $"{_path}.tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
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
    /// 按源格式分套的列宽读：映射形态按列标识读；按位置存放的旧数组按其格式既有列序
    /// 映射为列标识（本 change D8），长度不符视为不可用。单套记录损坏只丢弃该套。
    /// </summary>
    static Dictionary<string, Dictionary<string, double>>? ReadColumnWidthsByFormat(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        var result = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var pair in obj.EnumerateObject())
        {
            var widths = ReadWidthRecord(pair.Value, pair.Name);
            if (widths is not null)
            {
                result[pair.Name] = widths;
            }
        }
        return result;
    }

    /// <summary>旧版按位置列宽数组的列序（含序号列，本 change D8 迁移口径）。</summary>
    static readonly string[] LegacyLogcatWidthOrder = ["row", "time", "pid", "tid", "level", "tag"];
    static readonly string[] LegacyDltWidthOrder =
        ["row", "time", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level"];

    /// <summary>某源格式的旧列宽列序；未知格式无旧列序（旧数组记录不可用）。</summary>
    public static string[]? LegacyWidthOrder(string format) =>
        string.Equals(format, "Logcat", StringComparison.OrdinalIgnoreCase)
            ? LegacyLogcatWidthOrder
            : string.Equals(format, "Dlt", StringComparison.OrdinalIgnoreCase)
                ? LegacyDltWidthOrder
                : null;

    /// <summary>单套列宽读：映射形态逐列校验，数组形态按旧列序映射。</summary>
    static Dictionary<string, double>? ReadWidthRecord(JsonElement raw, string format)
    {
        if (raw.ValueKind == JsonValueKind.Object)
        {
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var pair in raw.EnumerateObject())
            {
                if (pair.Value.ValueKind == JsonValueKind.Number
                    && pair.Value.TryGetDouble(out var width)
                    && width > 0)
                {
                    map[pair.Name] = width;
                }
            }
            return map.Count > 0 ? map : null;
        }
        if (raw.ValueKind != JsonValueKind.Array || LegacyWidthOrder(format) is not { } order)
        {
            return null;
        }

        var values = new List<double>();
        foreach (var item in raw.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number
                || !item.TryGetDouble(out var width)
                || width <= 0)
            {
                return null;   // 旧数组只要有一项不可用就整条作废（沿用旧版口径）
            }
            values.Add(width);
        }
        if (values.Count != order.Length)
        {
            return null;
        }
        var legacy = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var i = 0; i < order.Length; i++)
        {
            legacy[order[i]] = values[i];
        }
        return legacy;
    }

    /// <summary>
    /// 列显隐读：整节非对象作废；单套非数组只丢该套；数组内非文本与空白条目丢弃
    /// （spec：某格式记录损坏不影响其他格式）。
    /// </summary>
    static Dictionary<string, List<string>>? ReadHiddenColumnsByFormat(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var pair in obj.EnumerateObject())
        {
            if (pair.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            var hidden = new List<string>();
            foreach (var item in pair.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } id)
                {
                    hidden.Add(id);
                }
            }
            result[pair.Name] = hidden;
        }
        return result;
    }

    /// <summary>DLT 消息类型勾选读：非对象整节作废（四类全勾选）；单个字段非布尔按勾选处理。</summary>
    static DltTypeSettings? ReadDltTypes(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        bool ReadFlag(string name)
        {
            if (!obj.TryGetProperty(name, out var value))
            {
                return true;
            }
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => true,
            };
        }

        return new DltTypeSettings
        {
            Log = ReadFlag("Log"),
            AppTrace = ReadFlag("AppTrace"),
            NwTrace = ReadFlag("NwTrace"),
            Control = ReadFlag("Control"),
        };
    }

    /// <summary>窗口几何逐字段容错读：非对象、缺字段、非有限数、非正尺寸或非布尔最大化标志整节作废。</summary>
    static WindowGeometrySettings? ReadWindowGeometry(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        static double? ReadNumber(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number)
            && double.IsFinite(number)
                ? number
                : null;

        if (!obj.TryGetProperty("Maximized", out var maximizedValue)
            || maximizedValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }
        if (ReadNumber(obj, "X") is not { } x
            || ReadNumber(obj, "Y") is not { } y
            || ReadNumber(obj, "Width") is not { } width
            || ReadNumber(obj, "Height") is not { } height
            || width <= 0 || height <= 0)
        {
            return null;
        }

        return new WindowGeometrySettings
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Maximized = maximizedValue.GetBoolean(),
        };
    }

    /// <summary>日志字号逐字段容错读：仅五档整数有效，其余按缺省 10。</summary>
    static int? ReadLogFontSize(JsonElement? raw) =>
        raw is { ValueKind: JsonValueKind.Number } value
        && value.TryGetInt32(out var size)
        && LogFontSizes.IsAllowed(size)
            ? size
            : null;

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

    /// <summary>
    /// 过滤快照读（本 change D1）：整节非对象作废；单格式条目非对象只丢该条；
    /// 条目内逐字段容错——非文本维度按未设置、未知维度忽略、级别越界归零、崩溃类别只留 0–3；
    /// 解析后全空的条目按未设置过滤处理（不保留键）。
    /// </summary>
    static Dictionary<string, FilterSnapshotSettings>? ReadFilterByFormat(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        var result = new Dictionary<string, FilterSnapshotSettings>(StringComparer.Ordinal);
        foreach (var pair in obj.EnumerateObject())
        {
            if (pair.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            var snapshot = ReadFilterSnapshot(pair.Value);
            if (!snapshot.IsEmpty)
            {
                result[pair.Name] = snapshot;
            }
        }
        return result;
    }

    /// <summary>单格式快照读：每个维度独立容错，坏字段只丢自身。</summary>
    static FilterSnapshotSettings ReadFilterSnapshot(JsonElement obj)
    {
        string? ReadText(string name) =>
            obj.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;
        bool ReadFlag(string name) =>
            obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        return new FilterSnapshotSettings
        {
            Message = ReadText("Message"),
            Pid = ReadText("Pid"),
            Tid = ReadText("Tid"),
            Tag = ReadText("Tag"),
            Minute = ReadText("Minute"),
            Ecu = ReadText("Ecu"),
            Session = ReadText("Session"),
            Mcnt = ReadText("Mcnt"),
            Noar = ReadText("Noar"),
            Type = ReadText("Type"),
            Subtype = ReadText("Subtype"),
            Apid = ReadText("Apid"),
            Ctid = ReadText("Ctid"),
            TimeFrom = ReadText("TimeFrom"),
            TimeTo = ReadText("TimeTo"),
            LevelMask = obj.TryGetProperty("LevelMask", out var mask)
                && mask.ValueKind == JsonValueKind.Number
                && mask.TryGetInt32(out var maskValue)
                && maskValue is >= 0 and <= FilterConditions.AllLevelsMask
                    ? maskValue
                    : 0,
            CrashKinds = ReadCrashKinds(obj),
            MessageOptions = ReadTextOptions(obj, "MessageOptions"),
            TagOptions = ReadTextOptions(obj, "TagOptions"),
            PidExclude = ReadFlag("PidExclude"),
            TidExclude = ReadFlag("TidExclude"),
            MarkedOnly = ReadFlag("MarkedOnly"),
        };
    }

    /// <summary>崩溃类别读：非数组按未设置；数组内只保留 0–3 的整数值。</summary>
    static List<int>? ReadCrashKinds(JsonElement obj)
    {
        if (!obj.TryGetProperty("CrashKinds", out var raw) || raw.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var kinds = new List<int>();
        foreach (var item in raw.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number
                && item.TryGetInt32(out var kind)
                && kind is >= 0 and <= 3)
            {
                kinds.Add(kind);
            }
        }
        return kinds.Count > 0
            ? FilterConditions.NormalizeCrashKinds(kinds).ToList()
            : null;
    }

    /// <summary>文本维度开关读：非对象或三键全缺省时按缺省口径（null）；单键非布尔按未开启。</summary>
    static FilterTextOptionsSettings? ReadTextOptions(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var raw) || raw.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        bool ReadFlag(string flag) =>
            raw.TryGetProperty(flag, out var value) && value.ValueKind == JsonValueKind.True;

        var options = new FilterTextOptionsSettings
        {
            AllValues = ReadFlag("AllValues"),
            CaseSensitive = ReadFlag("CaseSensitive"),
            Exclude = ReadFlag("Exclude"),
        };
        return options.IsDefault ? null : options;
    }

    /// <summary>过滤快照写出：空条目跳过；每个条目只写非空 / 非缺省字段。</summary>
    static Dictionary<string, object?> WriteFilterByFormat(
        Dictionary<string, FilterSnapshotSettings>? byFormat)
    {
        var section = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (byFormat is null)
        {
            return section;
        }
        foreach (var pair in byFormat)
        {
            if (WriteFilterSnapshot(pair.Value) is { Count: > 0 } snapshot)
            {
                section[pair.Key] = snapshot;
            }
        }
        return section;
    }

    /// <summary>单格式快照写出：缺省字段不落键（读侧按未设置处理）。</summary>
    static Dictionary<string, object?> WriteFilterSnapshot(FilterSnapshotSettings snapshot)
    {
        var entry = new Dictionary<string, object?>(StringComparer.Ordinal);
        void Text(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                entry[name] = value;
            }
        }

        Text("Message", snapshot.Message);
        Text("Pid", snapshot.Pid);
        Text("Tid", snapshot.Tid);
        Text("Tag", snapshot.Tag);
        Text("Minute", snapshot.Minute);
        Text("Ecu", snapshot.Ecu);
        Text("Session", snapshot.Session);
        Text("Mcnt", snapshot.Mcnt);
        Text("Noar", snapshot.Noar);
        Text("Type", snapshot.Type);
        Text("Subtype", snapshot.Subtype);
        Text("Apid", snapshot.Apid);
        Text("Ctid", snapshot.Ctid);
        Text("TimeFrom", snapshot.TimeFrom);
        Text("TimeTo", snapshot.TimeTo);
        if (snapshot.LevelMask > 0)
        {
            entry["LevelMask"] = snapshot.LevelMask;
        }
        if (snapshot.CrashKinds is { Count: > 0 } kinds)
        {
            entry["CrashKinds"] = FilterConditions.NormalizeCrashKinds(kinds).ToArray();
        }
        if (WriteTextOptions(snapshot.MessageOptions) is { Count: > 0 } messageOptions)
        {
            entry["MessageOptions"] = messageOptions;
        }
        if (WriteTextOptions(snapshot.TagOptions) is { Count: > 0 } tagOptions)
        {
            entry["TagOptions"] = tagOptions;
        }
        if (snapshot.PidExclude)
        {
            entry["PidExclude"] = true;
        }
        if (snapshot.TidExclude)
        {
            entry["TidExclude"] = true;
        }
        if (snapshot.MarkedOnly)
        {
            entry["MarkedOnly"] = true;
        }
        return entry;
    }

    /// <summary>文本维度开关写出：只写开启项，缺省口径不落键。</summary>
    static Dictionary<string, object?> WriteTextOptions(FilterTextOptionsSettings? options)
    {
        var section = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (options is null)
        {
            return section;
        }
        if (options.AllValues) section["AllValues"] = true;
        if (options.CaseSensitive) section["CaseSensitive"] = true;
        if (options.Exclude) section["Exclude"] = true;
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
