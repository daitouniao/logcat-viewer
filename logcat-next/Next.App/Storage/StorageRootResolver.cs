namespace Next.App.Storage;

/// <summary>
/// 根解析结果（design D1）：正常时 <see cref="FallbackReason"/> 为 null；
/// 仅会话内降级时携带失败原因（最后一个候选的探测结果），供界面明示与日志留痕。
/// </summary>
public sealed record ResolvedStorageRoots(StorageRoots Roots, DirectoryProbeResult? FallbackReason)
{
    /// <summary>仅会话内 = 持久化根不可用（与 Roots.SessionOnly 同源）。</summary>
    public bool SessionOnly => Roots.SessionOnly;
}

/// <summary>
/// 可写根解析（design D1/D6）：启动时解析一次，运行期不再探测。
/// 顺序：应用所在目录可写则使用；不可写直接降级仅会话内——用户应用数据目录不再是候选
/// （change next-storage-root-unify：产物统一留在应用所在目录，不静默散落）。
/// 临时产物跟随持久化根（根下 <c>temp/</c>），因此只有仅会话内时才用系统临时目录兜底。
/// </summary>
public static class StorageRootResolver
{
    public const string UserDirectoryName = "logcat-next";

    /// <summary>
    /// 纯函数：候选顺序与探测都注入，便于覆盖各分支。
    /// <paramref name="tempDirectory"/> 仅用于「仅会话内」兜底（持久化根下不落任何临时产物时）。
    /// 全部候选均不可写时降级仅会话内，<see cref="ResolvedStorageRoots.FallbackReason"/>
    /// 取最后一次探测的失败原因（含类别与消息摘要）。
    /// </summary>
    public static ResolvedStorageRoots Resolve(
        IReadOnlyList<string> rootCandidates,
        IDirectoryProbe probe,
        string tempDirectory)
    {
        DirectoryProbeResult? lastFailure = null;
        foreach (var candidate in rootCandidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }
            var result = probe.Probe(candidate);
            if (result.Writable)
            {
                return new ResolvedStorageRoots(new StorageRoots(candidate, tempDirectory), null);
            }
            lastFailure = result;
        }

        return new ResolvedStorageRoots(new StorageRoots(null, tempDirectory), lastFailure);
    }

    public static ResolvedStorageRoots ResolveDefault() =>
        Resolve(DefaultCandidates(), new FileSystemProbe(), DefaultTempDirectory());

    /// <summary>唯一候选 = 应用所在目录（不进调试输出）。</summary>
    public static IReadOnlyList<string> DefaultCandidates() =>
    [
        Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
    ];

    /// <summary>仅会话内兜底临时目录（系统临时目录下的应用子目录）。</summary>
    public static string DefaultTempDirectory() =>
        Path.Combine(Path.GetTempPath(), UserDirectoryName);
}
