namespace Next.App.Services;

/// <summary>
/// 拖放路径判定（design D3）：从候选本地路径字符串集合中取首个可用的文件路径。
/// 窗口层负责把 Avalonia 文件条目转成字符串候选，本类不依赖任何界面控件，
/// 多文件取舍、无本地路径与目录分支均可在无窗口环境下单测。
/// </summary>
internal static class FileDropResolver
{
    /// <summary>
    /// 跳过空白、无本地路径（null / 空串）与目录的候选，返回首个可用文件路径；
    /// 无可用项返回空。不探测文件是否存在：装载失败走既有打开失败路径（spec 拖入的文件不可解析）。
    /// </summary>
    internal static string? Resolve(IEnumerable<string?> candidates)
    {
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }
            if (Directory.Exists(candidate))
            {
                continue;   // 目录不当作日志文件装载（spec 拖入内容的接受范围）
            }
            return candidate;
        }
        return null;
    }
}
