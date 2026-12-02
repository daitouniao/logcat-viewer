using System.Text;

namespace Next.App.Services;

/// <summary>
/// 采集内容另存为（design D11）：保存动作必须在关闭采集源之前完成，
/// 取消或目标已存在且未允许覆盖时保持目标文件不变。
/// </summary>
public static class CaptureSaveFile
{
    /// <summary>
    /// 把源文件复制到目标路径。目标已存在且 <paramref name="overwrite"/> 为 false 时返回 false，
    /// 不修改目标。成功返回 true。
    /// </summary>
    public static async Task<bool> CopyAsync(
        string sourcePath,
        string targetPath,
        bool overwrite,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        if (!overwrite && File.Exists(targetPath))
        {
            return false;
        }
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await using var target = new FileStream(
            targetPath,
            overwrite ? FileMode.Create : FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        await source.CopyToAsync(target, token);
        return true;
    }

    /// <summary>默认文件名：logcat_&lt;序列号&gt;_&lt;yyyyMMdd_HHmmss&gt;.log。</summary>
    public static string DefaultFileName(string serial, DateTime when)
    {
        var safe = Sanitize(serial);
        return $"logcat_{safe}_{when:yyyyMMdd_HHmmss}.log";
    }

    static string Sanitize(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            builder.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }
        var value = builder.ToString().Trim();
        return value.Length == 0 ? "device" : value;
    }
}
