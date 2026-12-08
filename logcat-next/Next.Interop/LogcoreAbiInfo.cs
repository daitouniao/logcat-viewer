using System.Text.Json;

namespace Next.Interop;

/// <summary>能力三态（design D1/D5）：支持 / 明确不支持 / 未知（缺导出、调用失败或解析失败）。</summary>
public enum CapabilitySupport
{
    /// <summary>能力未知：保守禁用对应入口，既有行为不受影响。</summary>
    Unknown,

    /// <summary>引擎明确声明不支持。</summary>
    Unsupported,

    /// <summary>引擎明确声明支持。</summary>
    Supported,
}

/// <summary>
/// 引擎能力快照（design D5）：菜单与详情窗口读取同一份结果，避免两处判断漂移。
/// <see cref="Unknown"/> 实例表示自省不可用；<see cref="AbiVersion"/> 与
/// <see cref="EngineVersion"/> 仅保留在互操作层供诊断，不进界面（proposal 口径）。
/// </summary>
public sealed class EngineCapabilities
{
    public static readonly EngineCapabilities Unknown = new(
        CapabilitySupport.Unknown, CapabilitySupport.Unknown, null, null);

    public EngineCapabilities(
        CapabilitySupport encodingOverride,
        CapabilitySupport contextWindow,
        string? abiVersion,
        string? engineVersion,
        CapabilitySupport compressedOpen = CapabilitySupport.Unknown)
    {
        EncodingOverride = encodingOverride;
        ContextWindow = contextWindow;
        AbiVersion = abiVersion;
        EngineVersion = engineVersion;
        CompressedOpen = compressedOpen;
    }

    /// <summary>显式编码覆盖能力（`encodingOverride`）。</summary>
    public CapabilitySupport EncodingOverride { get; }

    /// <summary>上下文窗口能力（`contextWindow`）。</summary>
    public CapabilitySupport ContextWindow { get; }

    /// <summary>压缩打开能力（`compressedOpen`，压缩 change）：未知时打开入口照常，
    /// 引擎按既有嗅探拒收压缩文件；对话框与扩展名放行走此判定。</summary>
    public CapabilitySupport CompressedOpen { get; }

    /// <summary>ABI 兼容版本（诊断用，可为 null）。</summary>
    public string? AbiVersion { get; }

    /// <summary>引擎版本（诊断用，可为 null）。</summary>
    public string? EngineVersion { get; }

    /// <summary>
    /// 解析 <c>logcore_abi_info</c> 回执：能力集按名取值，缺名即「明确不支持」；
    /// 形状不符整体按未知降级（design D1）。
    /// </summary>
    public static EngineCapabilities Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("capabilities", out var caps)
                || caps.ValueKind != JsonValueKind.Array)
            {
                return Unknown;
            }
            var has = caps.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString())
                .ToHashSet(StringComparer.Ordinal);
            var abi = ReadVersion(root, "abiVersion");
            var engine = ReadVersion(root, "engineVersion");
            return new EngineCapabilities(
                has.Contains("encodingOverride") ? CapabilitySupport.Supported : CapabilitySupport.Unsupported,
                has.Contains("contextWindow") ? CapabilitySupport.Supported : CapabilitySupport.Unsupported,
                abi,
                engine,
                has.Contains("compressedOpen") ? CapabilitySupport.Supported : CapabilitySupport.Unsupported);
        }
        catch (Exception)
        {
            return Unknown;
        }
    }

    /// <summary>版本字段读值：字符串或数字均接受（core 的 abiVersion 为 u32），其余为 null。</summary>
    static string? ReadVersion(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    /// <summary>
    /// 实测当前引擎：缺导出、调用失败或回执异常一律按未知降级，不抛（design D1）。
    /// </summary>
    public static EngineCapabilities Probe(Exports exports)
    {
        var abiInfo = exports.AbiInfo;
        if (abiInfo is null)
        {
            return Unknown;
        }
        try
        {
            var code = abiInfo(out var ptr);
            if (code != LogcoreErrorCodes.Ok)
            {
                return Unknown;
            }
            return Parse(LogcoreJson.Take(exports, ptr));
        }
        catch (Exception)
        {
            return Unknown;
        }
    }
}

/// <summary>打开文件的显式编码选择（proposal：Auto 缺省，仅本地文件源生效）。</summary>
public enum OpenEncoding
{
    /// <summary>省略 <c>options.encoding</c>，沿用引擎自动判定。</summary>
    Auto,

    Utf8,
    Gbk,
    Utf16Le,
    Utf16Be,
}

public static class OpenEncodingExtensions
{
    /// <summary>写入 plan 请求 <c>options.encoding</c> 的线格式值；Auto 返回 null（省略字段）。</summary>
    public static string? ToWire(this OpenEncoding encoding) => encoding switch
    {
        OpenEncoding.Utf8 => "Utf8",
        OpenEncoding.Gbk => "Gbk",
        OpenEncoding.Utf16Le => "Utf16Le",
        OpenEncoding.Utf16Be => "Utf16Be",
        _ => null,
    };
}
