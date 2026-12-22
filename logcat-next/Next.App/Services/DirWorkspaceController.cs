using Next.App.Localization;
using Next.App.Storage;

namespace Next.App.Services;

/// <summary>
/// 目录工作区会话（dir-timeline 4.2）：跟踪经目录时间轴打开的文档（目录 + 相对名），
/// 承载「先落盘再关旧文档后开新文档」的状态保存与 LRU 排序。切换本体由主窗口执行
/// （LoadFileAsync 内部顶替旧源，同一时刻只持有一份文档列索引）；本类只负责状态与顺序。
/// </summary>
public sealed class DirWorkspaceController
{
    readonly DirWorkspaceStore _store;

    /// <summary>工作区根目录。</summary>
    public string Directory { get; }

    /// <summary>当前跟踪文档的相对名；未跟踪（非本工作区打开）为 null。</summary>
    public string? CurrentRel { get; private set; }

    public DirWorkspaceController(DirWorkspaceStore store, string directory)
    {
        _store = store;
        Directory = directory;
    }

    /// <summary>打开文档：登记当前相对名并置 LRU 最前（立即落盘）。</summary>
    public void OnOpened(string fullPath)
    {
        CurrentRel = RelativeName(fullPath);
        _store.TouchLru(Directory, CurrentRel);
    }

    /// <summary>当前文档状态变更落盘（过滤 / 滚动）；未跟踪文档忽略。</summary>
    public void PersistCurrent(FilterSnapshotSettings? filter, long? scrollRow)
    {
        if (CurrentRel is not { } rel)
        {
            return;
        }
        _store.SaveFile(Directory, rel, new DirFileState { Filter = filter, ScrollRow = scrollRow });
    }

    /// <summary>读目录内文件状态（全路径或相对名皆可）。</summary>
    public DirFileState? StateOf(string fullPathOrRel) =>
        _store.GetFile(Directory, RelativeName(fullPathOrRel));

    /// <summary>LRU 顺序（最近在前）。</summary>
    public IReadOnlyList<string> LruOrder => _store.For(Directory).Lru;

    /// <summary>
    /// LRU 循环切换目标（Ctrl+Tab / Ctrl+Shift+Tab）：按最近使用顺序取当前项的下一个 / 上一个；
    /// 无可切换目标（目录内无其他文件）返回 null。
    /// </summary>
    public string? NextInLru(bool forward)
    {
        var lru = _store.For(Directory).Lru;
        if (lru.Count == 0)
        {
            return null;
        }
        var index = CurrentRel is null ? -1 : lru.FindIndex(n => string.Equals(n, CurrentRel, StringComparison.Ordinal));
        // 当前不在列表（理论不可达）或单文件时循环到相邻项；forward 取当前之后（更旧），backward 取之前（更新）
        var next = forward
            ? (index + 1) % lru.Count
            : (index - 1 + lru.Count) % lru.Count;
        var target = lru[next];
        return string.Equals(target, CurrentRel, StringComparison.Ordinal) && lru.Count == 1 ? null : target;
    }

    /// <summary>相对名：全路径按工作区目录取尾段（`/` 分隔归一）；已是相对名原样返回。</summary>
    string RelativeName(string fullPathOrRel)
    {
        if (!System.IO.Path.IsPathRooted(fullPathOrRel))
        {
            return fullPathOrRel.Replace('\\', '/');
        }
        var full = System.IO.Path.GetFullPath(fullPathOrRel).TrimEnd('\\', '/');
        var root = System.IO.Path.GetFullPath(Directory).TrimEnd('\\', '/');
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rel = full.StartsWith(root, comparison)
            ? full[root.Length..].TrimStart('\\', '/')
            : System.IO.Path.GetFileName(full);
        return rel.Replace('\\', '/');
    }
}
