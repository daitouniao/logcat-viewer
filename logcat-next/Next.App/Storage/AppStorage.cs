namespace Next.App.Storage;

/// <summary>应用级存储入口：解析结果与设置服务在 Program 启动早期装配一次。</summary>
public static class AppStorage
{
    static StorageRoots? _roots;
    static NextSettingsService? _settings;

    public static StorageRoots Roots =>
        _roots ?? throw new InvalidOperationException("存储根尚未初始化");

    public static NextSettingsService Settings =>
        _settings ?? throw new InvalidOperationException("设置服务尚未初始化");

    /// <summary>已装配的设置服务；尚未初始化时为 null（无窗口环境取缺省设置）。</summary>
    public static NextSettingsService? Current => _settings;

    /// <summary>
    /// 存储降级信息（design D3）：null = 应用所在目录可写、正常持久化；
    /// 非 null = 仅会话内降级且携带探测失败原因（含类别与消息摘要），供界面明示。
    /// </summary>
    public static DirectoryProbeResult? StorageFallback { get; private set; }

    public static void Initialize(
        StorageRoots roots,
        NextSettingsService settings,
        DirectoryProbeResult? storageFallback = null)
    {
        _roots = roots;
        _settings = settings;
        StorageFallback = storageFallback;
    }
}
