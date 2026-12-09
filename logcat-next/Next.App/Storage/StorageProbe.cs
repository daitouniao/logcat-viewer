namespace Next.App.Storage;

/// <summary>可写探测失败类别（design D2）：明示按类别取本地化文案，原始消息作摘要随行。</summary>
public enum DirectoryProbeFailure
{
    /// <summary>权限拒绝（UnauthorizedAccessException）。</summary>
    Unauthorized,

    /// <summary>写入失败（IOException 等 I/O 异常）。</summary>
    IoError,

    /// <summary>其他异常，按异常类型名呈现。</summary>
    Other,
}

/// <summary>
/// 目录可写探测结果（design D2）：可写时 <see cref="Failure"/> 无意义、<see cref="Detail"/> 为 null；
/// 不可写时携带失败类别与异常消息摘要（原始系统消息，不本地化），供降级明示呈现。
/// </summary>
public sealed record DirectoryProbeResult(bool Writable, DirectoryProbeFailure Failure, string? Detail)
{
    public static DirectoryProbeResult Ok() => new(true, DirectoryProbeFailure.Other, null);

    public static DirectoryProbeResult Fail(DirectoryProbeFailure failure, string? detail) =>
        new(false, failure, detail);
}

/// <summary>目录可写探测（design D2）：做成接口以便测试注入，不依赖真实 ACL。</summary>
public interface IDirectoryProbe
{
    DirectoryProbeResult Probe(string directory);
}

/// <summary>真实探测：建目录、写临时文件、删除；任何异常视为不可写并按异常类型归类携带原因摘要。</summary>
public sealed class FileSystemProbe : IDirectoryProbe
{
    const int MaxDetailLength = 300;

    public DirectoryProbeResult Probe(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }
            File.Delete(probe);
            return DirectoryProbeResult.Ok();
        }
        catch (UnauthorizedAccessException e)
        {
            return DirectoryProbeResult.Fail(DirectoryProbeFailure.Unauthorized, Summarize(e));
        }
        catch (IOException e)
        {
            return DirectoryProbeResult.Fail(DirectoryProbeFailure.IoError, Summarize(e));
        }
        catch (Exception e)
        {
            return DirectoryProbeResult.Fail(DirectoryProbeFailure.Other, $"{e.GetType().Name}: {Summarize(e)}");
        }
    }

    /// <summary>异常消息摘要：截断防长路径刷屏；空消息返回空串（明示只显示类别）。</summary>
    static string Summarize(Exception e)
    {
        var message = e.Message?.Trim() ?? "";
        if (message.Length > MaxDetailLength)
        {
            message = message[..MaxDetailLength] + "…";
        }
        return message;
    }
}
