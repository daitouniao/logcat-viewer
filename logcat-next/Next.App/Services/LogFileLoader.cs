using System.Text.Json;
using System.Text.Json.Nodes;
using Next.App.Storage;
using Next.Interop;

namespace Next.App.Services;

/// <summary>装载结果：完成后的句柄、行数与描述（列集、警告、格式轴）；失败 / 取消时由装载流程自行释放句柄。</summary>
public sealed record LogLoadOutcome(LogcoreSource Source, ulong Rows, LogcoreDescriptor Descriptor);

/// <summary>
/// 文件装载流程（design D4）：plan → commit → 轮询事件至 done。
/// 只在 done 分支回调 onLoaded（记录最近文件），失败与被取消都不回调。
/// </summary>
public static class LogFileLoader
{
    public static async Task<LogLoadOutcome> LoadAsync(
        string path,
        StorageRoots roots,
        Action<string>? onLoaded,
        CancellationToken token,
        IProgress<LogcoreProgress>? progress = null,
        OpenEncoding encoding = OpenEncoding.Auto,
        string? entry = null,
        FileProxySettings? fileProxy = null)
    {
        var source = Plan(path, roots, encoding, fileProxy);
        return await FinishAsync(source, path, entry, onLoaded, token, progress);
    }

    /// <summary>
    /// 第一段拆分（压缩 change D3）：plan 完成返回句柄供调用方读取压缩信息
    /// （entry 选择对话框在 plan 与 commit 之间进行）。失败抛异常且不产生句柄。
    /// </summary>
    public static LogcoreSource Plan(
        string path,
        StorageRoots roots,
        OpenEncoding encoding = OpenEncoding.Auto,
        FileProxySettings? fileProxy = null)
    {
        return LogcoreSource.Plan(BuildRequest(path, roots, encoding, fileProxy));
    }

    /// <summary>
    /// 第二段拆分（压缩 change D3）：携带 entry 选择（容器源）或缺省提交，轮询事件至终态。
    /// </summary>
    public static async Task<LogLoadOutcome> FinishAsync(
        LogcoreSource source,
        string path,
        string? entry,
        Action<string>? onLoaded,
        CancellationToken token,
        IProgress<LogcoreProgress>? progress = null)
    {
        try
        {
            if (entry is null)
            {
                source.Commit();
            }
            else
            {
                source.CommitEntry(entry);
            }
            var throttle = new LoadProgressThrottle(source.PlanInfo.Route == "ProxySpool");
            ReportProgress(source, progress, throttle);   // 受理后立即上报首个快照（design D2）

            while (true)
            {
                token.ThrowIfCancellationRequested();
                await Task.Delay(100, token);
                foreach (var e in source.PollEvents())
                {
                    if (e.Type == "error")
                    {
                        // 透传事件 params（offset/field 等），丢弃会让 UI 显示哨兵值（如「偏移 -1」）
                        throw new LogcoreException(e.Code ?? LogcoreErrorCodes.Failed,
                            e.Params ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal));
                    }
                    if (e.Type == "done")
                    {
                        var rows = source.RowCount();
                        onLoaded?.Invoke(path);
                        // 描述符在 done 后即含终值（列集恒定、警告随解码累加），读一次带出；
                        // 读取失败按空描述降级（缺省列集走 logcat），不拖垮装载结果
                        var descriptor = TryReadDescriptor(source);
                        return new LogLoadOutcome(source, rows, descriptor);
                    }
                }
                ReportProgress(source, progress, throttle);   // 每轮轮询后再读一次快照
            }
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 读一次进度快照并按变化上报（design D3/D4/D7）：进度是增强信息，
    /// core 业务错误只忽略本次读取，不影响装载结果。
    /// </summary>
    static void ReportProgress(
        LogcoreSource source,
        IProgress<LogcoreProgress>? progress,
        LoadProgressThrottle throttle)
    {
        if (progress is null)
        {
            return;
        }
        LogcoreProgress snapshot;
        try
        {
            snapshot = source.GetProgress();
        }
        catch (LogcoreException)
        {
            return;
        }
        if (throttle.TryNext(snapshot, out _))
        {
            progress.Report(snapshot);
        }
    }

    static LogcoreDescriptor TryReadDescriptor(LogcoreSource source)
    {
        try
        {
            return source.GetDescriptor();
        }
        catch (LogcoreException)
        {
            return new LogcoreDescriptor();
        }
    }

    /// <summary>
    /// 组装 plan 请求：临时目录与索引缓存目录都由持久化根提供（design D8/D9）。
    /// 目录创建交给调用方尽力而为，失败只留日志——缓存不可用必须降级而不是阻断打开。
    /// <paramref name="encoding"/> 非 Auto 时写入 <c>options.encoding</c>；Auto 省略字段
    /// 沿用引擎自动判定（spec encoding-override）。仅作用于本地文件源。
    /// </summary>
    public static string BuildRequest(
        string path,
        StorageRoots roots,
        OpenEncoding encoding = OpenEncoding.Auto,
        FileProxySettings? fileProxy = null)
    {
        EnsureDirectory(roots.TempDir);
        EnsureDirectory(roots.CacheDir);
        var options = new JsonObject
        {
            ["tempDir"] = roots.TempDir,
            ["sidecar"] = new JsonObject { ["dir"] = roots.CacheDir },
        };
        if (encoding.ToWire() is { } wire)
        {
            options["encoding"] = wire;
        }
        var (mode, proxy) = ResolveProxy(fileProxy);
        var root = new JsonObject
        {
            ["kind"] = "File",
            ["mode"] = mode.ToWire(),
            ["path"] = path,
            // proxy 节对 File 源必填（core request.rs）；关闭模式用固定占位形状，不随设置变化。
            ["proxy"] = proxy,
            ["options"] = options,
        };
        return root.ToJsonString();
    }

    /// <summary>
    /// 设置 → 打开请求分流参数（design D3）：默认关闭；三态解析失败、管道名非法或缺失
    /// 一律按关闭处理，普通打开不因配置残缺失败。关闭时下发固定占位 proxy 形状。
    /// </summary>
    static (FileProxyMode Mode, JsonObject Proxy) ResolveProxy(FileProxySettings? settings)
    {
        var mode = FileProxyConfig.ParseMode(settings?.Mode);
        if (mode != FileProxyMode.Off && !FileProxyConfig.IsValidPipeName(settings!.PipeName))
        {
            mode = FileProxyMode.Off;
        }
        if (mode == FileProxyMode.Off)
        {
            return (mode, new JsonObject
            {
                ["pipeName"] = "logcat-next-fileproxy",
                ["launchFile"] = "logcat-next-fileproxy.exe",
                ["launchTimeoutMs"] = 3000,
            });
        }

        var launchArgs = new JsonArray();
        foreach (var token in FileProxyConfig.TokenizeArgs(settings!.LaunchArgs))
        {
            launchArgs.Add(token);
        }
        var proxy = new JsonObject
        {
            ["pipeName"] = settings.PipeName,
            ["launchFile"] = settings.LaunchFile ?? "",
            ["launchTimeoutMs"] = settings.LaunchTimeoutMs is > 0
                ? settings.LaunchTimeoutMs.Value
                : FileProxyConfig.DefaultLaunchTimeoutMs,
        };
        if (launchArgs.Count > 0)
        {
            // 原始模板 tokens：{pipe} 替换与无占位符时的 --pipe 追加由引擎完成。
            proxy["launchArgs"] = launchArgs;
        }
        return (mode, proxy);
    }

    static void EnsureDirectory(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception error)
        {
            StartupLog.Write("ERROR", $"目录不可用：{directory}", error);
        }
    }
}
