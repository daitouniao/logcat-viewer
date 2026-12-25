using System.Text.Json;

namespace Next.App.Storage;

/// <summary>目录工作区单文件状态（dir-timeline 4.1）：过滤快照与滚动行；标记由引擎按文档路径自持久化。</summary>
public sealed class DirFileState
{
    public FilterSnapshotSettings? Filter { get; set; }

    public long? ScrollRow { get; set; }
}

/// <summary>单目录工作区：LRU（最近在前）与每文件状态。</summary>
public sealed class DirWorkspaceDirectory
{
    /// <summary>目录内文件按最近使用排序（最近在前），LRU 快速切换器据此循环。</summary>
    public List<string> Lru { get; set; } = [];

    /// <summary>每文件状态（键 = 目录内相对文件名，`/` 分隔）。</summary>
    public Dictionary<string, DirFileState> Files { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 目录工作区存储（dir-timeline 4.1，FavoritesStore 立即落盘模式）：键 = 目录 + 相对文件名，
/// 状态变更即整文件落盘（原子写：唯一临时文件 + Move 覆盖）；文件损坏时丢弃重建。
/// 单文件上限防膨胀；仅会话内（根不可用）时为内存态不落盘。
/// </summary>
public sealed class DirWorkspaceStore
{
    const int MaxDirectories = 40;
    const int MaxFilesPerDirectory = 500;
    const int MaxLruEntries = 60;

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    readonly Dictionary<string, DirWorkspaceDirectory> _directories =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>本实例落盘路径；null = 仅会话内（测试或无持久化根）。</summary>
    readonly string? _path;

    static DirWorkspaceStore? _default;

    /// <summary>进程级共享实例：持久化根下 dir-workspace.json；根不可用（仅会话内）时为内存态。</summary>
    public static DirWorkspaceStore Default =>
        _default ??= new DirWorkspaceStore(
            AppStorage.Roots.SessionOnly ? null : Path.Combine(AppStorage.Roots.Root!, "dir-workspace.json"));

    /// <summary>构造即初始化（storage-tmp-residue-cleanup design D1）：清理历史中断残骸；仅会话内（path 为空）无落盘目标，跳过。</summary>
    public DirWorkspaceStore(string? path = null)
    {
        _path = path;
        if (path is not null)
        {
            AtomicWriteResidue.Cleanup(path);
        }
    }

    /// <summary>从磁盘加载；文件损坏或不存在时返回空实例（损坏重建）。</summary>
    public static DirWorkspaceStore LoadFrom(string path)
    {
        var store = new DirWorkspaceStore(path);
        try
        {
            if (File.Exists(path))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, DirWorkspaceDirectory>>(
                    File.ReadAllText(path), JsonOpts);
                if (data is not null)
                {
                    foreach (var (key, value) in data)
                    {
                        store._directories[key] = value;
                    }
                }
            }
        }
        catch
        {
            // 损坏重建：丢弃全部内容，保持空实例
        }
        return store;
    }

    /// <summary>取目录工作区（无则建空）；变更后由调用方落盘。</summary>
    public DirWorkspaceDirectory For(string directory)
    {
        if (!_directories.TryGetValue(NormalizeDir(directory), out var entry))
        {
            entry = new DirWorkspaceDirectory();
            _directories[NormalizeDir(directory)] = entry;
        }
        return entry;
    }

    /// <summary>读单文件状态；无记录返回 null。</summary>
    public DirFileState? GetFile(string directory, string relativeName) =>
        _directories.TryGetValue(NormalizeDir(directory), out var entry)
        && entry.Files.TryGetValue(relativeName, out var state)
            ? state
            : null;

    /// <summary>写单文件状态并立即落盘。</summary>
    public void SaveFile(string directory, string relativeName, DirFileState state)
    {
        var entry = For(directory);
        entry.Files[relativeName] = state;
        while (entry.Files.Count > MaxFilesPerDirectory)
        {
            // 淘汰最久未用：LRU 尾部之外的孤立记录先清，仍超限再按序删
            foreach (var name in entry.Files.Keys.Where(n => !entry.Lru.Contains(n)).ToArray())
            {
                entry.Files.Remove(name);
                if (entry.Files.Count <= MaxFilesPerDirectory)
                {
                    break;
                }
            }
            if (entry.Files.Count > MaxFilesPerDirectory)
            {
                foreach (var name in entry.Lru.Skip(MaxFilesPerDirectory).ToArray())
                {
                    entry.Files.Remove(name);
                }
            }
        }
        Save();
    }

    /// <summary>记录一次使用（LRU 置前、去重、截断）并立即落盘。</summary>
    public void TouchLru(string directory, string relativeName)
    {
        var entry = For(directory);
        entry.Lru.RemoveAll(n => string.Equals(n, relativeName, StringComparison.Ordinal));
        entry.Lru.Insert(0, relativeName);
        while (entry.Lru.Count > MaxLruEntries)
        {
            entry.Lru.RemoveAt(entry.Lru.Count - 1);
        }
        Save();
    }

    /// <summary>原子写：唯一临时文件 + Move 覆盖；失败删临时留痕，不抛给调用方。</summary>
    public void Save()
    {
        if (_path is null)
        {
            return;
        }
        var temp = $"{_path}.tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(temp, JsonSerializer.Serialize(_directories, JsonOpts));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception)
        {
            try { File.Delete(temp); } catch { /* 尽力清理 */ }
        }
    }

    static string NormalizeDir(string directory) => directory.TrimEnd('\\', '/');
}
