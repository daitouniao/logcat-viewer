namespace Next.App.Storage;

/// <summary>
/// 持久化根解析结果（design D2/D3）：设置、诊断日志、派生缓存与采集临时产物共用同一个根。
/// 布局为便携式：配置文件在根下、缓存在 <c>cache/</c>、临时产物在 <c>temp/</c>。
/// 根不可用（仅会话内）时：设置不落盘、日志不写，缓存与临时产物退回系统临时目录。
/// </summary>
public sealed class StorageRoots
{
    public const string SettingsFileName = "next-settings.json";
    public const string LogFileName = "next-startup.log";

    /// <summary>临时产物子目录名（根下，与缓存并列）。</summary>
    public const string TempDirectoryName = "temp";

    internal StorageRoots(string? root, string tempDirectory)
    {
        Root = root;
        if (root is null)
        {
            TempDir = tempDirectory;
            CacheDir = Path.Combine(tempDirectory, "sidecar");
            return;
        }

        SettingsPath = Path.Combine(root, SettingsFileName);
        LogPath = Path.Combine(root, LogFileName);
        CacheDir = Path.Combine(root, "cache", "core");
        TempDir = Path.Combine(root, TempDirectoryName);
    }

    /// <summary>持久化根；仅会话内时为 null。</summary>
    public string? Root { get; }

    public string? SettingsPath { get; }

    public string? LogPath { get; }

    /// <summary>派生缓存目录：持久化根下；仅会话内时退到系统临时目录。</summary>
    public string CacheDir { get; }

    /// <summary>临时产物目录：持久化根下的 <c>temp/</c>；仅会话内时退到系统临时目录。</summary>
    public string TempDir { get; }

    public bool SessionOnly => Root is null;
}
