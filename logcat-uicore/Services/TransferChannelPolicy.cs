namespace logcat.Services;

/// <summary>传输方向。</summary>
public enum TransferDirection
{
    /// <summary>设备 → 本机（下载）。</summary>
    Read,
    /// <summary>本机 → 设备（上传）。</summary>
    Write,
}

/// <summary>设备当前具备的访问身份（决定受限路径的可用通道）。</summary>
public enum TransferIdentity
{
    /// <summary>无任何提权能力。</summary>
    None,
    /// <summary>su 型 root：shell 命令可提权，但 adb 的 sync 服务恒为普通身份。</summary>
    Su,
    /// <summary>adbd 型 root：adbd 本身以 root 运行，sync 通道随之具备同等权限。</summary>
    Adbd,
    /// <summary>run-as 模式：以某个应用的身份执行命令。</summary>
    RunAs,
}

/// <summary>传输通道。</summary>
public enum TransferChannel
{
    /// <summary>同步通道直传：路径可被 sync 直接收发。</summary>
    SyncDirect,
    /// <summary>adbd 型 root 直连同步通道：无需设备端中转。</summary>
    SyncAdbdDirect,
    /// <summary>su 型 root：设备端中转 + 同步通道。</summary>
    SyncRootRelay,
    /// <summary>流式通道（exec-out / exec-in）：不经设备端中转目录。</summary>
    Stream,
    /// <summary>流式不可用时的代码级兜底中转（候选目录固定）。</summary>
    RelayFallback,
    /// <summary>无提权能力：直接失败并引导用户。</summary>
    DirectFailure,
}

/// <summary>
/// 受限路径的通道选择（纯逻辑，不依赖设备）。
/// 判定口径：sync 通道恒以 adbd 的身份运行——su 型 root 提不动它，
/// adbd 型 root 则 sync 本身就是 root，可直接收发受限路径；
/// 非 root 的 run-as 身份走流式通道，流式不可用时退回固定候选目录中转。
/// </summary>
public static class TransferChannelPolicy
{
    /// <summary>同步通道（push/pull）能直接收发的路径前缀。沿用既有口径，不新增、不改动。</summary>
    public static readonly string[] SyncDirectPrefixes = ["/sdcard", "/storage", "/data/local/tmp"];

    /// <summary>
    /// 流式不可用时的兜底中转候选目录（代码固定，不提供用户配置）。
    /// 顺序即尝试顺序：先设备本地临时目录，再共享存储目录。
    /// </summary>
    public static readonly string[] FallbackRelayDirs = ["/data/local/tmp", "/sdcard/Download"];

    /// <summary>该路径能否被同步通道直接收发。</summary>
    public static bool IsSyncDirect(string remotePath)
    {
        var p = remotePath ?? "";
        return SyncDirectPrefixes.Any(prefix =>
            p.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 按身份与流式通道可用性选择通道。
    /// </summary>
    /// <param name="direction">传输方向。</param>
    /// <param name="remotePath">设备端路径。</param>
    /// <param name="identity">设备当前身份。</param>
    /// <param name="streamAvailable">流式通道是否可用（仅非 root 路径需要该信息）。</param>
    public static TransferChannel Decide(
        TransferDirection direction,
        string remotePath,
        TransferIdentity identity,
        bool streamAvailable)
    {
        // 同步通道可直接收发的路径：任何身份都走同步通道
        if (IsSyncDirect(remotePath)) return TransferChannel.SyncDirect;

        return identity switch
        {
            // su 型 root：sync 仍是普通身份，只能先由提权身份搬到中转目录再拉回
            TransferIdentity.Su => TransferChannel.SyncRootRelay,
            // adbd 型 root：sync 本身就是 root，直连即可，中转多余
            TransferIdentity.Adbd => TransferChannel.SyncAdbdDirect,
            // 非 root 的 run-as：中转在分区存储下必然失败，流式优先
            TransferIdentity.RunAs => streamAvailable ? TransferChannel.Stream : TransferChannel.RelayFallback,
            _ => TransferChannel.DirectFailure,
        };
    }
}

/// <summary>传输失败类别。</summary>
public enum TransferFailure
{
    /// <summary>设备权限不足（需 root 或 run-as）。</summary>
    PermissionDenied,
    /// <summary>应用不可调试，run-as 不可用。</summary>
    PackageNotDebuggable,
    /// <summary>文件不存在。</summary>
    NotFound,
    /// <summary>设备端读写失败（其它原因）。</summary>
    DeviceError,
    /// <summary>传输不完整（实收字节数与预期不符）。</summary>
    Incomplete,
}

/// <summary>
/// 设备端输出文本 → 失败类别（纯逻辑）。
/// 流式通道的设备端错误文本会混入数据流且不携带退出状态，
/// 因此判定必须在预检阶段完成：预检命令的输出就是要解析的文本，stderr 是否合并无妨。
/// </summary>
public static class TransferFailureClassifier
{
    /// <summary>按设备端文本特征判定失败类别。</summary>
    public static TransferFailure Classify(string deviceText)
    {
        var text = deviceText ?? "";
        if (text.Contains("not debuggable", StringComparison.OrdinalIgnoreCase))
            return TransferFailure.PackageNotDebuggable;
        if (text.Contains("No such file", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return TransferFailure.NotFound;
        if (text.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase))
            return TransferFailure.PermissionDenied;
        return TransferFailure.DeviceError;
    }
}
