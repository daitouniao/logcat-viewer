namespace Next.App.Storage;

/// <summary>
/// 原子写残骸清理（storage-tmp-residue-cleanup design D2/D3）：扫描目标文件同目录中
/// 「<目标文件名>.tmp.」前缀的历史残骸并删除。仅清理最后写入时间早于时效阈值的条目，
/// 保护并存实例的在途写入；严格按前缀匹配，不使用通配泛匹配。
/// </summary>
public static class AtomicWriteResidue
{
    /// <summary>
    /// 时效阈值（design D2）：远大于任何一次真实写盘的合法耗时，又足够短——
    /// 正常使用下重启间隔超过阈值，历史残骸首次初始化即被回收。
    /// </summary>
    internal static readonly TimeSpan StaleThreshold = TimeSpan.FromMinutes(10);

    /// <summary>
    /// 清理目标文件的历史写入残骸，返回删除数量。仅异常记诊断日志（design D4），
    /// 单文件失败跳过不抛出，由下次启动重试；目录不存在按无残骸处理。
    /// </summary>
    public static int Cleanup(string targetPath)
    {
        var directory = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        var removed = 0;
        try
        {
            var cutoff = DateTime.Now - StaleThreshold;
            foreach (var file in Directory.EnumerateFiles(
                directory, Path.GetFileName(targetPath) + ".tmp.*"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) > cutoff)
                    {
                        continue;   // 阈值内可能是并存实例的在途写入，不碰（design D2）
                    }
                    File.Delete(file);
                    removed++;
                }
                catch (Exception error)
                {
                    StartupLog.Write("ERROR", $"残骸清理失败：{file}", error);
                }
            }
        }
        catch (Exception error)
        {
            StartupLog.Write("ERROR", $"残骸清理扫描失败：{directory}", error);
        }
        return removed;
    }
}
