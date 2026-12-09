using System.Globalization;
using System.Text;
using Next.App.Storage;

namespace Next.App.Services;

/// <summary>文件代理三态（持久化取值：off / on / auto，精确小写）。</summary>
public enum FileProxyMode
{
    Off,
    On,
    Auto,
}

/// <summary>
/// 文件代理配置判据（spec next/file-proxy）：三态解析、管道名校验与命令预览拼装。
/// 预览只用于展示；下发给引擎的参数保持模板原样，由引擎完成占位符替换与派生管道名追加。
/// </summary>
public static class FileProxyConfig
{
    /// <summary>与 core 的 PIPE_NAME_MAX_LEN 一致。</summary>
    public const int MaxPipeNameLength = 256;

    /// <summary>未配置拉起超时时的默认值（毫秒）。</summary>
    public const int DefaultLaunchTimeoutMs = 5000;

    /// <summary>超大文件确认阈值（1 GB，写死不进设置）。</summary>
    public const long HugeFileThreshold = 1L * 1024 * 1024 * 1024;

    /// <summary>经代理装载的预计大小达到阈值时需用户确认。</summary>
    public static bool NeedsHugeFileConfirm(long? estimatedSize)
        => estimatedSize is { } size && size >= HugeFileThreshold;

    /// <summary>基础管道名上限：引擎拉起的派生名 `&lt;基础名&gt;-&lt;pid&gt;` 仍不超过 256。</summary>
    public static int MaxBasePipeNameLength =>
        MaxPipeNameLength - 1 - Environment.ProcessId.ToString(CultureInfo.InvariantCulture).Length;

    /// <summary>只认精确小写取值；其余（含大小写变体、空白变体与空值）一律回退关闭。</summary>
    public static FileProxyMode ParseMode(string? raw) => raw switch
    {
        "off" => FileProxyMode.Off,
        "on" => FileProxyMode.On,
        "auto" => FileProxyMode.Auto,
        _ => FileProxyMode.Off,
    };

    /// <summary>
    /// 设置对话框初始模式：无文件代理配置（含从未保存）时默认自动；
    /// 已有配置时按保存值解析，无法识别回退关闭。
    /// </summary>
    public static FileProxyMode InitialMode(FileProxySettings? settings)
        => settings is null ? FileProxyMode.Auto : ParseMode(settings.Mode);

    /// <summary>引擎打开请求的 mode 线格式。</summary>
    public static string ToWire(this FileProxyMode mode) => mode switch
    {
        FileProxyMode.On => "On",
        FileProxyMode.Auto => "Auto",
        _ => "Off",
    };

    /// <summary>非空、不含路径分隔符、派生名不超长。</summary>
    public static bool IsValidPipeName(string? pipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return false;
        }
        if (pipeName.IndexOfAny(['\\', '/']) >= 0)
        {
            return false;
        }
        return pipeName.Length <= MaxBasePipeNameLength;
    }

    /// <summary>模式为关闭时管道名不参与判定；开启 / 自动时管道名必须合法。</summary>
    public static bool IsConfigurationValid(FileProxyMode mode, string? pipeName)
        => mode == FileProxyMode.Off || IsValidPipeName(pipeName);

    /// <summary>
    /// 参数模板分词：空白分隔，半角双引号内的空白不切分（引号本身剥除）。
    /// `{pipe}` 占位符原样保留，供引擎替换。
    /// </summary>
    public static IReadOnlyList<string> TokenizeArgs(string? template)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(template))
        {
            return tokens;
        }

        var current = new StringBuilder();
        var inQuotes = false;
        var hasContent = false;
        foreach (var ch in template)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                hasContent = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(ch))
            {
                if (hasContent || current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasContent = false;
                }
                continue;
            }
            current.Append(ch);
            hasContent = true;
        }
        if (hasContent || current.Length > 0)
        {
            tokens.Add(current.ToString());
        }
        return tokens;
    }

    /// <summary>预览参数：占位符替换为带引号的管道名；无占位符时末尾追加 `--pipe &lt;管道名&gt;`。</summary>
    public static string BuildPreviewArgs(string? template, string pipeName)
    {
        var tokens = TokenizeArgs(template);
        var hasPlaceholder = tokens.Any(token => token.Contains("{pipe}", StringComparison.Ordinal));
        var preview = tokens
            .Select(token => token.Replace("{pipe}", pipeName, StringComparison.Ordinal))
            .ToList();
        if (!hasPlaceholder)
        {
            preview.Add("--pipe");
            preview.Add(pipeName);
        }
        return string.Join(" ", preview.Select(QuoteIfNeeded));
    }

    /// <summary>完整命令行预览：可执行文件 + 组装后的参数；含空白处加半角引号。</summary>
    public static string BuildPreviewCommand(string? launchFile, string? template, string pipeName)
    {
        var args = BuildPreviewArgs(template, pipeName);
        var exe = QuoteIfNeeded(launchFile ?? "");
        return args.Length > 0 ? exe + " " + args : exe;
    }

    /// <summary>仅预览用：含空格或制表符的 token 加半角引号。</summary>
    public static string QuoteIfNeeded(string value)
        => value.Length > 0 && (value.Contains(' ') || value.Contains('\t'))
            ? "\"" + value + "\""
            : value;
}
