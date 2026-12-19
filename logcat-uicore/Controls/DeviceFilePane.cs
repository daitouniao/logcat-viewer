using System.Text.RegularExpressions;
using logcat.Forms;
using logcat.Models;
using logcat.Services;

namespace logcat.Controls;

/// <summary>
/// 左侧面板：Android 设备目录。支持 root 与 run-as 模式。
/// </summary>
public class DeviceFilePane : FilePane
{
    readonly AdbManager _manager;
    readonly string _serial;
    readonly RootMode _rootMode;

    Button _btnRunAs = null!;

    public override bool IsRemote => true;
    protected override string DragFormat => DeviceDragFormat;
    protected override string PeerDragFormat => LocalDragFormat;

    /// <summary>当前 run-as 包名，null 表示未启用。</summary>
    public string? RunAsPackage { get; private set; }

    public DeviceFilePane(AdbManager manager, string serial, RootMode rootMode)
        : base(Loc.F("Android 设备 — {0}{1}", serial, rootMode != RootMode.None ? "  [root]" : ""))
    {
        _manager = manager;
        _serial = serial;
        _rootMode = rootMode;
        UpdateRunAsUi();
    }

    // ── 列与行 ──

    protected override void CreateColumns(ListView list)
    {
        // BindCol 不负责入列，必须包在 Columns.Add 里
        list.Columns.Add(Loc.BindCol(new ColumnHeader { Text = Loc.T("名称"), Width = 220 }, "名称"));
        list.Columns.Add(Loc.BindCol(new ColumnHeader { Text = Loc.T("大小"), Width = 80, TextAlign = HorizontalAlignment.Right }, "大小"));
        list.Columns.Add(Loc.BindCol(new ColumnHeader { Text = Loc.T("权限"), Width = 95 }, "权限"));
        list.Columns.Add(Loc.BindCol(new ColumnHeader { Text = Loc.T("所有者"), Width = 80 }, "所有者"));
        list.Columns.Add(Loc.BindCol(new ColumnHeader { Text = Loc.T("修改日期"), Width = 130 }, "修改日期"));
    }

    protected override string[] GetRow(FileEntry e) => new[]
    {
        (e.IsDir ? "📁 " : "📄 ") + e.Name,
        e.IsDir ? "" : HumanSize(e.Size),
        e.Permissions,
        e.Owner,
        e.DateStr,
    };

    // ── 路径 ──

    protected override string NormalizePath(string path)
    {
        var p = (path ?? "").Trim().Replace('\\', '/');
        while (p.Contains("//")) p = p.Replace("//", "/");
        if (!p.StartsWith('/')) p = "/" + p;
        p = p.TrimEnd('/');
        return p.Length == 0 ? "/" : p;
    }

    protected override string? GetParentPath(string path)
    {
        if (path is "" or "/") return null;
        int i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    // ── 列目录 ──

    protected override Task<List<FileEntry>> ListAsync(string path, CancellationToken ct) =>
        LsAsync(path, ct);

    /// <summary>列目录。ls 失败时没有任何 stdout，靠哨兵区分「列不出」和「列出来是空目录」。</summary>
    async Task<List<FileEntry>> LsAsync(string path, CancellationToken ct)
    {
        var dir = path.EndsWith('/') ? path : path + "/";
        string output;
        try
        {
            output = await ShellAsync($"ls -la '{dir}' 2>/dev/null && echo {OkMarker}", 15, NeedsElevation(path));
        }
        catch (Exception ex)
        {
            throw new PermissionException($"无法访问 {path}，权限不足或目录不存在{ReasonOf(ex)}");
        }
        ct.ThrowIfCancellationRequested();
        if (!output.Contains(OkMarker))
            throw new PermissionException($"无法访问 {path}，权限不足或目录不存在");

        var prefix = path == "/" ? "" : path;
        var entries = new List<FileEntry>();
        foreach (var raw in output.Split('\n'))
        {
            // 必须去掉行尾的 \r：否则文件名会带上不可见的 \r，
            // 界面显示正常，但 adb pull/push 会报 "No such file or directory"
            var line = raw.TrimEnd('\r');
            if (line.Contains(OkMarker)) continue;
            var entry = ParseLsLine(line);
            if (entry == null) continue;
            entry.Path = prefix + "/" + entry.Name;
            entries.Add(entry);
        }
        return entries;
    }

    static readonly Regex LsRegex = new(
        @"^([drwxlsStT\-?]{10})\s+\d+\s+(\S+)\s+\S+\s+(\d+)\s+" +
        @"(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2})\s+(.+)$",
        RegexOptions.Compiled);

    static FileEntry? ParseLsLine(string line)
    {
        var m = LsRegex.Match(line);
        if (!m.Success) return null;
        var perms = m.Groups[1].Value;
        var owner = m.Groups[2].Value;
        var size = long.Parse(m.Groups[3].Value);
        var dateStr = m.Groups[4].Value;
        var name = m.Groups[5].Value;
        if (name is "." or "..") return null;
        if (name.Contains(" -> ")) name = name.Split(" -> ")[0];
        var isDir = perms.StartsWith('d') || perms.StartsWith('l');
        return new FileEntry
        {
            Name = name,
            IsDir = isDir,
            Size = size,
            Permissions = perms,
            Owner = owner,
            DateStr = dateStr,
        };
    }

    protected override void OnLoadFailed(string path, Exception ex)
    {
        // 只在 /data/data/*（run-as 唯一能救场的范围）引导进入 run-as，
        // 其他路径失败多半是输错或需要 root，弹 run-as 只会打扰
        if (ex is PermissionException && _rootMode == RootMode.None && RunAsPackage == null &&
            path.StartsWith("/data/data/", StringComparison.Ordinal))
        {
            _ = ApplyRunAsAsync(path);
            return;
        }
        base.OnLoadFailed(path, ex);
    }

    // ── Shell 包装 ──

    /// <summary>
    /// 该路径上的操作是否需要提权（su / run-as）。
    /// sync 通道能直接收发的路径（/sdcard 等）shell 自身就有权限，
    /// 不加提权包裹，避免浏览普通目录时反复触发 root 授权。
    /// </summary>
    bool NeedsElevation(string devicePath) =>
        !IsSyncDirect(devicePath) && (_rootMode != RootMode.None || RunAsPackage != null);

    string ShellCmd(string inner, bool elevated)
    {
        if (!elevated) return inner;
        // run-as 直接 exec 命令而非交给 shell，因此不能整体加引号，也不支持 && 串联
        if (_rootMode == RootMode.Su) return $"su -c {AdbManager.ShellQuote(inner)}";
        if (RunAsPackage != null) return $"run-as {RunAsPackage} {inner}";
        // Adbd：shell 本身已是 uid=0（adb root 生效），不加包裹——
        // 无 su 二进制的设备上包 su -c 必然失败
        return inner;
    }

    Task<string> ShellAsync(string cmd, int timeoutSec = 15, bool elevated = false) =>
        _manager.ShellAsync(_serial, ShellCmd(cmd, elevated), timeoutSec);

    /// <summary>
    /// 成功哨兵。命令末尾接 &amp;&amp; echo 该标记，只有退出码为 0 时才会输出。
    /// </summary>
    const string OkMarker = "__LC_OK__";

    /// <summary>
    /// 执行设备端命令并确认成功（靠命令末尾的哨兵判定，失败时抛 PermissionException）。
    /// 不能把 stderr 并进 stdout：只要输出里出现“No such file or directory”这类报错文本，
    /// adb 就会判定命令失联并抛异常，报错内容反而会把正常输出（如整个目录列表）一起拖没；
    /// 所以失败详情只能从 failMessage 里给出，设备端的报错则丢弃。
    /// </summary>
    async Task ShellOkAsync(string inner, string failMessage, int timeoutSec = 60, bool elevated = false)
    {
        try
        {
            var output = await ShellAsync($"{inner} 2>/dev/null && echo {OkMarker}", timeoutSec, elevated);
            if (!output.Contains(OkMarker)) throw new PermissionException(failMessage);
        }
        catch (PermissionException) { throw; }
        catch (Exception ex) { throw new PermissionException($"{failMessage}{ReasonOf(ex)}"); }
    }

    /// <summary>
    /// 把底层异常转成可拼接的补充说明。
    /// adb 对「没拿到输出的失败命令」一律报 The shell command has become unresponsive，
    /// 这种描述对用户没有信息量，直接丢掉，失败原因由调用方传入的 failMessage 说明。
    /// </summary>
    static string ReasonOf(Exception ex) =>
        ex.Message.Contains("unresponsive", StringComparison.OrdinalIgnoreCase) ? "" : $"：{ex.Message}";

    /// <summary>尽力而为地执行设备端命令：失败只忽略，用于 chmod / chown / rm 这类收尾动作。</summary>
    async Task ShellBestEffortAsync(string inner, int timeoutSec = 15, bool elevated = false)
    {
        try { await ShellAsync(inner, timeoutSec, elevated); } catch { }
    }

    // ── 按钮 ──

    protected override void BuildButtons(FlowLayoutPanel bar)
    {
        var btnUp = NewBarButton("⬅ 下载到本机", 106);
        btnUp.Click += (_, _) => RequestTransferSelection();
        bar.Controls.Add(btnUp);

        var btnPush = NewBarButton("上传文件到此处…", 122);
        btnPush.Click += OnPickFilesToUpload;
        bar.Controls.Add(btnPush);

        var btnDel = NewBarButton("删除选中", 76);
        btnDel.Click += async (_, _) => await DeleteSelectedAsync();
        bar.Controls.Add(btnDel);

        var btnRename = NewBarButton("重命名", 76);
        btnRename.Click += async (_, _) => await RenameSelectedAsync();
        bar.Controls.Add(btnRename);

        _btnRunAs = NewBarButton("run-as…", 72);
        _btnRunAs.AutoSize = true;   // 显示当前包名时宽度可变
        _btnRunAs.Click += (_, _) => OnModeButtonClicked();
        bar.Controls.Add(_btnRunAs);
    }

    void OnPickFilesToUpload(object? sender, EventArgs e)
    {
        using var dlg = new OpenFileDialog
        {
            Title = Loc.T("选择要上传到设备的文件"),
            Multiselect = true,
            Filter = Loc.T("所有文件 (*.*)|*.*"),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        RaiseFilesDropped(dlg.FileNames, "", CurrentPath);
    }

    // ── 右键菜单 ──

    protected override void OnBuildContextMenu(ContextMenuStrip menu)
    {
        menu.Items.Add(Loc.T("⬅ 下载到本机"), null, (_, _) => RequestTransferSelection());
        menu.Items.Add(Loc.T("上传文件到此处…"), null, (_, _) => OnPickFilesToUpload(this, EventArgs.Empty));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Loc.T("新建文件夹"), null, (_, _) => _ = CreateFolderAsync());
        menu.Items.Add(Loc.T("删除选中"), null, (_, _) => _ = DeleteSelectedAsync());
        menu.Items.Add(new ToolStripSeparator());
    }

    async Task CreateFolderAsync()
    {
        if (string.IsNullOrEmpty(CurrentPath)) return;
        var name = SimpleInputBox.Show(this, Loc.T("新建文件夹"), Loc.T("文件夹名称："), Loc.T("新建文件夹"));
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var dir = CurrentPath == "/" ? "/" + name.Trim() : $"{CurrentPath}/{name.Trim()}";
            await MkdirPAsync(dir);
            await RefreshAsync();
            SelectByName(name.Trim());
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("创建失败：{0}", ex.Message));
        }
    }

    // ── 模式切换（root / run-as）──

    /// <summary>
    /// run-as 按钮点击：未启用时直接弹设置对话框；已启用时弹模式下拉菜单
    /// （退出 / 切换包名），免确认框，root 机退出即回到 root 模式。
    /// </summary>
    void OnModeButtonClicked()
    {
        if (RunAsPackage == null)
        {
            _ = ApplyRunAsAsync(null);
            return;
        }

        var menu = new ContextMenuStrip();
        menu.Items.Add(_rootMode != RootMode.None ? Loc.T("回到 root 模式") : Loc.T("退出 run-as 模式"), null,
            (_, _) => ExitRunAs());
        menu.Items.Add(Loc.T("切换包名…"), null, (_, _) => _ = ApplyRunAsAsync(null));

        var visited = FavoritesStore.Default.RunAsPackages;
        if (visited.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            foreach (var pkg in visited)
            {
                if (pkg == RunAsPackage) continue;
                var p = pkg;   // 闭包捕获
                menu.Items.Add(p, null, (_, _) => SwitchRunAsPackage(p));
            }
        }
        menu.Show(_btnRunAs, new Point(0, _btnRunAs.Height));
    }

    /// <summary>退出 run-as：不弹确认框。受限目录回 /sdcard，其余原地刷新。</summary>
    void ExitRunAs()
    {
        RunAsPackage = null;
        UpdateRunAsUi();
        if (CurrentPath == "/data/data" ||
            CurrentPath.StartsWith("/data/data/", StringComparison.Ordinal))
            NavigateTo("/sdcard");
        else
            _ = RefreshAsync();
    }

    /// <summary>免弹窗直接切换到某个访问过的包名。</summary>
    void SwitchRunAsPackage(string pkg)
    {
        RunAsPackage = pkg;
        RememberRunAs(pkg);
        UpdateRunAsUi();
        NavigateTo($"/data/data/{pkg}");
    }

    /// <summary>更新按钮文字与面板标题，让当前身份模式一目了然。</summary>
    void UpdateRunAsUi()
    {
        _btnRunAs.Text = RunAsPackage == null ? "run-as…" : $"run-as: {RunAsPackage}";
        Box.Text = Loc.F("Android 设备 — {0}{1}", _serial, _rootMode != RootMode.None ? "  [root]" : "") +
                   (RunAsPackage == null ? "" : $"  [run-as: {RunAsPackage}]");
    }

    /// <summary>
    /// 进入 run-as 模式。targetPath 非空表示由权限失败触发，成功后直接打开原路径
    /// （而不是固定跳 /data/data/包名）；弹出前用最近用过的包名预填，回车即生效。
    /// </summary>
    async Task ApplyRunAsAsync(string? targetPath)
    {
        using var dlg = new RunAsDialog(FavoritesStore.Default.RunAsPackages);
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return;

        RunAsPackage = dlg.Package;
        RememberRunAs(dlg.Package);
        UpdateRunAsUi();
        NavigateTo(targetPath ?? $"/data/data/{dlg.Package}");
    }

    /// <summary>记住包名收藏（置顶）。</summary>
    void RememberRunAs(string pkg)
    {
        var fav = FavoritesStore.Default;
        fav.RemoveRunAsPackage(pkg);   // 先移除再插入，让最近用的包排最前
        if (fav.AddRunAsPackage(pkg))
            fav.Save();
    }

    // ── 文件操作 ──

    public async Task DeleteSelectedAsync()
    {
        var entries = SelectedEntries;
        if (entries.Count == 0) return;

        var names = string.Join(", ", entries.Take(5).Select(e => e.Name));
        if (entries.Count > 5) names += Loc.F(" …等 {0} 项", entries.Count);
        if (!Confirm(Loc.F("确定要删除设备上的以下文件/目录吗？\n{0}", names), "确认删除")) return;

        Pbar.Visible = true;
        try
        {
            foreach (var e in entries)
            {
                var inner = e.IsDir ? $"rm -rf '{e.Path}'" : $"rm -f '{e.Path}'";
                SetStatus(Loc.F("删除 {0}…", e.Name));
                await ShellOkAsync(inner, Loc.F("删除 {0} 失败", e.Name), 20, NeedsElevation(e.Path));
            }
            SetStatus(Loc.F("已删除 {0} 项", entries.Count));
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("删除失败：{0}", ex.Message));
        }
        finally { Pbar.Visible = false; }
    }

    // ── 重命名（设备端走 shell mv）──

    protected override async Task RenameAsync(FileEntry e, string newName)
    {
        var parent = GetParentPath(e.Path) ?? "/";
        var newPath = parent is "" or "/" ? "/" + newName : parent + "/" + newName;
        // 同目录内移动即重命名；提权判定以源路径为准（目标与源同目录）
        await ShellOkAsync($"mv -f '{e.Path}' '{newPath}'", Loc.F("重命名 {0} 失败", e.Name), 30, NeedsElevation(e.Path));
    }

    /// <summary>判断设备端路径是否为目录。</summary>
    public async Task<bool> IsDirAsync(string remotePath)
    {
        try
        {
            var outText = await ShellAsync($"test -d '{remotePath}' && echo DIR", 10, NeedsElevation(remotePath));
            return outText.Contains("DIR");
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 把设备端路径递归展开为文件列表。
    /// 文件原样返回；目录用 find 展开，若设备不支持 find 则跳过并通过 onSkip 回报。
    /// </summary>
    public async Task<List<string>> ExpandFilesAsync(IEnumerable<string> paths, Action<string>? onSkip = null)
    {
        var result = new List<string>();
        foreach (var p in paths)
        {
            if (!await IsDirAsync(p))
            {
                result.Add(p);
                continue;
            }

            string output = "";
            try
            {
                output = await ShellAsync($"find '{p}' -type f 2>/dev/null", 60, NeedsElevation(p));
            }
            catch { }

            var found = output.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith('/'))
                .ToList();

            if (found.Count > 0) result.AddRange(found);
            else onSkip?.Invoke(p);   // 目录但无法展开（设备缺少 find 或目录为空/不可读）
        }
        return result;
    }

    public async Task MkdirPAsync(string remoteDir)
    {
        if (string.IsNullOrEmpty(remoteDir) || remoteDir == "/") return;
        await ShellOkAsync($"mkdir -p '{remoteDir}'", Loc.F("无法创建 {0}", remoteDir), 15, NeedsElevation(remoteDir));
    }

    // ── 传输通道 ──

    /// <summary>su 型 root 的中转目录：shell 用户必定可读写。</summary>
    const string RootRelayDir = "/data/local/tmp";

    /// <summary>
    /// 当前身份：决定受限路径的可用通道。
    /// su 型 root 优先于 run-as（与 <see cref="ShellCmd"/> 的提权包裹顺序一致：
    /// 两者的命令都经同一条 shell 通道，先到先得）。
    /// </summary>
    TransferIdentity CurrentIdentity =>
        _rootMode == RootMode.Su ? TransferIdentity.Su :
        _rootMode == RootMode.Adbd ? TransferIdentity.Adbd :
        RunAsPackage != null ? TransferIdentity.RunAs :
        TransferIdentity.None;

    /// <summary>
    /// sync 通道（push/pull）能直接收发的路径前缀。
    /// 其他位置（/data/data、/system 等）shell 连目录遍历权限都没有，
    /// 必须先由 su / run-as 复制到中转目录，否则必然报 Permission denied。
    /// 判定口径统一在 <see cref="TransferChannelPolicy"/>。
    /// </summary>
    static bool IsSyncDirect(string remotePath) => TransferChannelPolicy.IsSyncDirect(remotePath);

    int _relaySeq;

    /// <summary>设备端中转文件名（同一目录内唯一）。</summary>
    string NextRelayPath(string remotePath, string relayDir)
    {
        var name = remotePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (string.IsNullOrEmpty(name)) name = "file";
        return $"{relayDir}/_adb_{Interlocked.Increment(ref _relaySeq)}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{name}";
    }

    /// <summary>
    /// 上传目标目录链上最近一个已存在祖先的 uid:gid，用于把新建的目录/文件改回应用身份。
    /// stat 失败（目录不存在）时返回 null，逐级向上查找。
    /// </summary>
    async Task<string?> NearestOwnerAsync(string remoteDir)
    {
        var dir = remoteDir;
        while (dir.Length > 1)
        {
            try
            {
                var outText = await ShellAsync($"stat -c '%u:%g' '{dir}'", 10, NeedsElevation(dir));
                var line = outText.Split('\n')
                    .Select(l => l.Trim())
                    .FirstOrDefault(l => OwnerRegex.IsMatch(l));
                if (line != null) return line;
            }
            catch { }
            int i = dir.LastIndexOf('/');
            dir = i <= 0 ? "/" : dir[..i];
            if (dir == "/") break;
        }
        return null;
    }

    static readonly Regex OwnerRegex = new(@"^\d+:\d+$", RegexOptions.Compiled);

    /// <summary>
    /// 打开下载落地的本地文件：File.Create 默认 FileShare.None，外部进程正在读该文件时会报占用，
    /// 这里放开共享读（FileShare.Read），写入仍独占。
    /// </summary>
    static FileStream OpenDownloadTarget(string localFile) =>
        new(localFile, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);

    /// <summary>下载设备文件到本机指定文件。</summary>
    public async Task PullFileAsync(string remotePath, string localFile, IProgress<(double pct, string msg)>? progress = null)
    {
        var dir = Path.GetDirectoryName(localFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var channel = await ResolveChannelAsync(TransferDirection.Read, remotePath);
        switch (channel)
        {
            case TransferChannel.SyncDirect:
            case TransferChannel.SyncAdbdDirect:
                // adbd 型 root 的 sync 本身就是 root，受限路径可直接拉取，无需设备端中转
                using (var fs = OpenDownloadTarget(localFile))
                    await _manager.PullAsync(_serial, remotePath, fs, progress);
                return;

            case TransferChannel.SyncRootRelay:
                await PullViaRelayAsync(remotePath, localFile, RootRelayDir, progress);
                return;

            case TransferChannel.Stream:
                await PullViaStreamAsync(remotePath, localFile, progress);
                return;

            case TransferChannel.RelayFallback:
                await PullViaFallbackRelayAsync(remotePath, localFile, progress);
                return;

            default:
                throw new PermissionException(Loc.F("读取 {0} 需要 root 权限或进入 run-as 模式", remotePath));
        }
    }

    /// <summary>
    /// 在设备上执行 sync，把页缓存里的数据刷写到存储。
    /// push 完成只代表数据到达设备内核，掉电/重启/拔线前未必已落盘。
    /// 全局刷写无需提权；失败仅忽略（部分设备 shell 无 sync 或超时），由调用方决定是否提示。
    /// </summary>
    public Task SyncAsync() => ShellBestEffortAsync("sync", 120);

    /// <summary>上传本机文件到设备指定路径。</summary>
    public async Task PushFileAsync(string localFile, string remotePath, IProgress<(double pct, string msg)>? progress = null)
    {
        int cut = remotePath.LastIndexOf('/');
        if (cut <= 0)
        {
            await _manager.PushAsync(_serial, localFile, remotePath, progress);
            return;
        }
        var dir = remotePath[..cut];

        var channel = await ResolveChannelAsync(TransferDirection.Write, remotePath);
        switch (channel)
        {
            case TransferChannel.SyncDirect:
                await PushViaSyncDirectAsync(localFile, remotePath, dir, progress, chownBack: false);
                return;

            case TransferChannel.SyncAdbdDirect:
                // adbd 型 root：sync 本身就是 root，直连写入即可；但落点属主仍需改回目标目录属主，
                // 与既有中转路径的落点结果保持一致。
                await PushViaSyncDirectAsync(localFile, remotePath, dir, progress, chownBack: true);
                return;

            case TransferChannel.SyncRootRelay:
                await PushViaRelayAsync(localFile, remotePath, dir, RootRelayDir, progress);
                return;

            case TransferChannel.Stream:
                await PushViaStreamAsync(localFile, remotePath, dir, progress);
                return;

            case TransferChannel.RelayFallback:
                await PushViaFallbackRelayAsync(localFile, remotePath, dir, progress);
                return;

            default:
                throw new PermissionException(Loc.F("写入 {0} 需要 root 权限或进入 run-as 模式", remotePath));
        }
    }

    // ── 通道分流与各通道实现 ──

    /// <summary>
    /// 按当前身份与流式通道可用性选择传输通道。
    /// 流式可用性只影响非 root 路径（root 路径不依赖流式通道），故仅在 run-as 身份下探测。
    /// </summary>
    async Task<TransferChannel> ResolveChannelAsync(TransferDirection direction, string remotePath)
    {
        var identity = CurrentIdentity;
        var streamAvailable = identity == TransferIdentity.RunAs
            && await _manager.SupportsExecStreamAsync(_serial);
        return TransferChannelPolicy.Decide(direction, remotePath, identity, streamAvailable);
    }

    /// <summary>
    /// 设备端中转 + 同步通道拉取（su 型 root 与兜底路径共用）。
    /// 中转文件沿用源权限（常为 0600），故需放开读权限，否则 sync 取不到。
    /// </summary>
    async Task PullViaRelayAsync(string remotePath, string localFile, string relayDir, IProgress<(double pct, string msg)>? progress)
    {
        var tmp = NextRelayPath(remotePath, relayDir);
        try
        {
            await RunPullStagesAsync(progress,
                prepare: async () =>
                {
                    await ShellOkAsync($"cp '{remotePath}' '{tmp}'", Loc.F("无法读取 {0}", remotePath), elevated: true);
                    await ShellBestEffortAsync($"chmod a+r '{tmp}'", elevated: true);
                },
                bytes: async () =>
                {
                    using var fs = OpenDownloadTarget(localFile);
                    await _manager.PullAsync(_serial, tmp, fs, progress);
                });
        }
        finally
        {
            // 收尾动作不产生字节回调，报不确定态说明后清理中转文件（异常路径同样执行）
            progress?.Report((double.NaN, Loc.T("正在收尾传输：清理中转文件…")));
            await ShellBestEffortAsync($"rm -f '{tmp}'", elevated: true);
        }
    }

    /// <summary>
    /// 流式拉取（run-as 身份，不经设备端中转目录）。
    /// 预检取预期字节数 → 流式搬字节 → 按字节数校验；不符即失败并删除本机半成品。
    /// </summary>
    async Task PullViaStreamAsync(string remotePath, string localFile, IProgress<(double pct, string msg)>? progress)
    {
        var package = RunAsPackage;
        if (package == null)
            throw new PermissionException(Loc.F("读取 {0} 需要 root 权限或进入 run-as 模式", remotePath));

        var known = TryGetRemoteSize(remotePath);
        long expected = 0;
        long bytes = 0;
        try
        {
            await RunStreamStagesAsync(progress, Loc.T("正在准备传输：正在经流式通道读取…"),
                prepare: async () => { expected = await ProbeRemoteSizeAsync(remotePath, package); },
                bytes: async () =>
                {
                    using var fs = OpenDownloadTarget(localFile);
                    (bytes, _, _) = await AdbManager.ExecOutToStreamAsync(
                        _serial, BuildStreamReadCommand(package, remotePath), fs,
                        b => ReportStreamBytes(progress, b, known), CancellationToken.None);
                });
        }
        catch
        {
            DeletePartialLocal(localFile);
            throw;
        }

        if (bytes != expected)
        {
            DeletePartialLocal(localFile);
            throw new IOException(Loc.F("传输未完成：预期 {0} 字节，实际 {1} 字节，半成品已删除", expected, bytes));
        }
    }

    /// <summary>
    /// 兜底中转拉取：流式不可用时按固定候选目录依次尝试；
    /// 候选目录对当前身份不可写则跳过，全部不可行时明确失败。
    /// </summary>
    async Task PullViaFallbackRelayAsync(string remotePath, string localFile, IProgress<(double pct, string msg)>? progress)
    {
        foreach (var relayDir in TransferChannelPolicy.FallbackRelayDirs)
        {
            if (!await IsRelayDirUsableAsync(relayDir, needWrite: true)) continue;
            await PullViaRelayAsync(remotePath, localFile, relayDir, progress);
            return;
        }
        throw new PermissionException(Loc.F("读取 {0} 需要 root 权限或进入 run-as 模式", remotePath));
    }

    /// <summary>同步通道直传（sync 直达路径；adbd 型 root 的受限路径同样适用）。</summary>
    async Task PushViaSyncDirectAsync(string localFile, string remotePath, string dir, IProgress<(double pct, string msg)>? progress, bool chownBack)
    {
        string? owner = null;
        await RunPushStagesAsync(false, progress,
            prepare: async () =>
            {
                // 属主必须在 mkdir 之前取：目录是新建的话它自己就是 root:root，没有参考价值
                if (chownBack) owner = await NearestOwnerAsync(dir);
                await MkdirPAsync(dir);
            },
            bytes: async () => await _manager.PushAsync(_serial, localFile, remotePath, progress));

        // 直连写入的文件属主是 adbd（adbd 型 root 即 root），需按目标目录属主改回，
        // 使落点结果与既有中转路径一致。直连路径不经中转编排的收尾阶段，故在此单独执行。
        if (chownBack && owner != null)
        {
            progress?.Report((double.NaN, Loc.T("正在收尾传输：设备端拷贝与权限设置…")));
            await ShellBestEffortAsync($"chown '{owner}' '{dir}'", elevated: true);
            await ShellBestEffortAsync($"chown '{owner}' '{remotePath}'", elevated: true);
        }
    }

    /// <summary>设备端中转 + 同步通道上传（su 型 root 与兜底路径共用）。</summary>
    async Task PushViaRelayAsync(string localFile, string remotePath, string dir, string relayDir, IProgress<(double pct, string msg)>? progress)
    {
        var tmp = NextRelayPath(remotePath, relayDir);
        string? owner = null;
        try
        {
            await RunPushStagesAsync(true, progress,
                prepare: async () =>
                {
                    owner = await NearestOwnerAsync(dir);
                    await MkdirPAsync(dir);
                },
                bytes: async () => await _manager.PushAsync(_serial, localFile, tmp, progress),
                finalize: async () =>
                {
                    await ShellOkAsync($"cp '{tmp}' '{remotePath}'", Loc.F("无法写入 {0}", remotePath), elevated: true);
                    // push 落地的文件属主是 shell，直接落到应用数据目录会让应用自身无法读写，
                    // 所以再按目标目录链上最近的已有属主改回去（顺带处理本次新建的目录）。
                    if (_rootMode != RootMode.None && owner != null)
                    {
                        await ShellBestEffortAsync($"chown '{owner}' '{dir}'", elevated: true);
                        await ShellBestEffortAsync($"chown '{owner}' '{remotePath}'", elevated: true);
                    }
                });
        }
        finally
        {
            // push 落地的中转文件属主是 shell，普通 shell 即可清理，不必提权
            await ShellBestEffortAsync($"rm -f '{tmp}'");
        }
    }

    /// <summary>
    /// 流式上传（run-as 身份，不经设备端中转目录）。
    /// 预检目标可写性 → 流式写入同目录临时名 → 校验落盘大小 → 原子替换到目标路径。
    /// </summary>
    async Task PushViaStreamAsync(string localFile, string remotePath, string dir, IProgress<(double pct, string msg)>? progress)
    {
        var package = RunAsPackage;
        if (package == null)
            throw new PermissionException(Loc.F("写入 {0} 需要 root 权限或进入 run-as 模式", remotePath));

        var tmp = remotePath + ".lcpart";
        long expected;
        using (var probe = File.OpenRead(localFile)) expected = probe.Length;

        try
        {
            await RunStreamStagesAsync(progress, Loc.T("正在准备传输：正在经流式通道写入…"),
                prepare: async () =>
                {
                    // 预检：目标目录对应用身份是否可写（不可写时后续 tee 会直接失败）
                    var (probeExit, probeText) = await AdbManager.RunAdbTextAsync(
                        _serial, ["shell", $"run-as {package} test -w {AdbManager.ShellQuote(dir)}"]);
                    if (probeExit != 0) throw BuildFailure(probeText, remotePath, isWrite: true);
                },
                bytes: async () =>
                {
                    using var src = File.OpenRead(localFile);
                    var stderr = await AdbManager.ExecInFromStreamAsync(
                        _serial, BuildStreamWriteCommand(package, tmp), src, CancellationToken.None);
                    if (!string.IsNullOrWhiteSpace(stderr)) throw BuildFailure(stderr, remotePath, isWrite: true);
                });

            var actual = await ProbeRemoteSizeAsync(tmp, package);
            if (actual != expected)
            {
                await CleanupRemotePartialAsync(package, tmp);
                throw new IOException(Loc.F("传输未完成：预期 {0} 字节，实际 {1} 字节，半成品已删除", expected, actual));
            }

            // 原子替换：先写同目录临时名，再 mv 覆盖目标（同一身份、同一目录，mv 是原子操作）
            var (mvExit, mvText) = await AdbManager.ExecOutTextAsync(
                _serial, ["run-as", package, "mv", tmp, remotePath]);
            if (mvExit != 0 || ContainsDeviceError(mvText))
            {
                await CleanupRemotePartialAsync(package, tmp);
                throw BuildFailure(mvText, remotePath, isWrite: true);
            }

            // 替换后复核目标大小，确认落点确为新内容
            var final = await ProbeRemoteSizeAsync(remotePath, package);
            if (final != expected)
                throw new IOException(Loc.F("传输未完成：预期 {0} 字节，实际 {1} 字节", expected, final));
        }
        catch
        {
            await CleanupRemotePartialAsync(package, tmp);
            throw;
        }
    }

    /// <summary>
    /// 兜底中转上传：流式不可用时按固定候选目录依次尝试；
    /// 候选目录对当前身份不可读则跳过（应用身份读不到中转文件，收尾拷贝必然失败）。
    /// </summary>
    async Task PushViaFallbackRelayAsync(string localFile, string remotePath, string dir, IProgress<(double pct, string msg)>? progress)
    {
        foreach (var relayDir in TransferChannelPolicy.FallbackRelayDirs)
        {
            if (!await IsRelayDirUsableAsync(relayDir, needWrite: false)) continue;
            await PushViaRelayAsync(localFile, remotePath, dir, relayDir, progress);
            return;
        }
        throw new PermissionException(Loc.F("写入 {0} 需要 root 权限或进入 run-as 模式", remotePath));
    }

    /// <summary>
    /// 候选中转目录对当前身份是否可用。
    /// 读方向需由提权身份把文件复制进去 → 目录对该身份可写；
    /// 写方向需由提权身份读回中转文件 → 目录对该身份可读。
    /// </summary>
    async Task<bool> IsRelayDirUsableAsync(string relayDir, bool needWrite)
    {
        var package = RunAsPackage;
        if (package == null) return false;
        var flag = needWrite ? "-w" : "-r";
        var (exit, _) = await AdbManager.RunAdbTextAsync(
            _serial, ["shell", $"run-as {package} test {flag} {AdbManager.ShellQuote(relayDir)}"]);
        return exit == 0;
    }

    /// <summary>
    /// 预检：取设备端文件的字节数。
    /// 走 shell 通道（其退出码可靠），失败时按设备端输出文本分类。
    /// </summary>
    async Task<long> ProbeRemoteSizeAsync(string remotePath, string package)
    {
        var cmd = $"run-as {package} stat -c %s {AdbManager.ShellQuote(remotePath)}";
        var (exit, text) = await AdbManager.RunAdbTextAsync(_serial, ["shell", cmd]);
        if (exit == 0)
        {
            var line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            if (line != null && long.TryParse(line, out var size)) return size;
        }
        throw BuildFailure(text, remotePath, isWrite: false);
    }

    /// <summary>删除设备端半成品（异常路径清理）。</summary>
    async Task CleanupRemotePartialAsync(string package, string remotePath)
    {
        try
        {
            await AdbManager.RunAdbTextAsync(
                _serial, ["shell", $"run-as {package} rm -f {AdbManager.ShellQuote(remotePath)}"]);
        }
        catch { }
    }

    /// <summary>
    /// 构造流式读命令（逐参数）：run-as 直接 exec，不经 shell 解析重定向；
    /// 路径作为独立参数交给 adb，由 adb 自行转义。
    /// </summary>
    internal static string[] BuildStreamReadCommand(string package, string remotePath) =>
        ["run-as", package, "cat", remotePath];

    /// <summary>构造流式写命令（逐参数）：tee 写入目标路径并从 stdin 读字节。</summary>
    internal static string[] BuildStreamWriteCommand(string package, string remotePath) =>
        ["run-as", package, "tee", remotePath];

    /// <summary>
    /// 把已传输字节数换算成该文件的百分比上报。
    /// 分母取列表已知文件大小（与本次传输的整体折算同源）；不可知时按不确定态上报，不冒充百分比。
    /// </summary>
    internal static void ReportStreamBytes(IProgress<(double pct, string msg)>? progress, long bytes, long? knownSize)
    {
        if (progress == null) return;
        if (knownSize is null or <= 0) { progress.Report((double.NaN, "")); return; }
        progress.Report((Math.Min(100.0, bytes * 100.0 / knownSize.Value), ""));
    }

    /// <summary>删除本机半成品文件（传输不完整时）。</summary>
    static void DeletePartialLocal(string localFile)
    {
        try { if (File.Exists(localFile)) File.Delete(localFile); } catch { }
    }

    /// <summary>设备端输出文本里是否含失败特征。</summary>
    internal static bool ContainsDeviceError(string text) =>
        text.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("No such file", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("not debuggable", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Read-only", StringComparison.OrdinalIgnoreCase);

    /// <summary>按设备端输出文本分类，给出可行动的失败说明。</summary>
    internal static Exception BuildFailure(string deviceText, string remotePath, bool isWrite)
    {
        var failure = TransferFailureClassifier.Classify(deviceText);
        return failure switch
        {
            TransferFailure.PackageNotDebuggable => new PermissionException(isWrite
                ? Loc.F("该应用不可调试，run-as 不可用，需要 root 权限才能写入 {0}", remotePath)
                : Loc.F("该应用不可调试，run-as 不可用，需要 root 权限才能读取 {0}", remotePath)),
            TransferFailure.NotFound => new FileNotFoundException(
                Loc.F("设备端文件不存在：{0}", remotePath)),
            TransferFailure.PermissionDenied => new PermissionException(isWrite
                ? Loc.F("写入 {0} 需要 root 权限或进入 run-as 模式", remotePath)
                : Loc.F("读取 {0} 需要 root 权限或进入 run-as 模式", remotePath)),
            _ => isWrite
                ? new IOException(Loc.F("设备端写入失败：{0}{1}", remotePath,
                    string.IsNullOrWhiteSpace(deviceText) ? "" : "：" + deviceText.Trim()))
                : new IOException(Loc.F("设备端读取失败：{0}{1}", remotePath,
                    string.IsNullOrWhiteSpace(deviceText) ? "" : "：" + deviceText.Trim())),
        };
    }

    // ── 阶段编排（design D4/D6）──

    /// <summary>传输流水线里的一步。</summary>
    internal delegate Task TransferStepAsync();

    /// <summary>
    /// 按中转与否编排上传阶段：中转路径 = 准备（查属主、建目录）→ 字节（推中转文件）→ 收尾（设备端拷贝、改属主）；
    /// 直连路径执行准备与字节但不产生阶段上报（全程百分比）。阶段上报 pct=NaN 表示非字节阶段（不确定态），
    /// msg 为动作说明；字节阶段原样透传每文件百分比。抽成纯编排便于单测（design D6）。
    /// </summary>
    internal static async Task RunPushStagesAsync(bool relay, IProgress<(double pct, string msg)>? progress,
        TransferStepAsync prepare, TransferStepAsync bytes, TransferStepAsync? finalize = null)
    {
        if (!relay)
        {
            await prepare();
            await bytes();
            return;
        }
        progress?.Report((double.NaN, Loc.T("正在准备传输：查询属主、创建目录…")));
        await prepare();
        await bytes();
        progress?.Report((double.NaN, Loc.T("正在收尾传输：设备端拷贝与权限设置…")));
        if (finalize != null) await finalize();
    }

    /// <summary>
    /// 中转下载阶段：准备（设备端复制中转文件、放开读权限）→ 字节（拉中转文件）。
    /// 中转文件清理必须随异常路径执行，留在调用方 finally（含收尾阶段上报）。
    /// </summary>
    internal static async Task RunPullStagesAsync(IProgress<(double pct, string msg)>? progress,
        TransferStepAsync prepare, TransferStepAsync bytes)
    {
        progress?.Report((double.NaN, Loc.T("正在准备传输：设备端复制中转文件…")));
        await prepare();
        await bytes();
    }

    /// <summary>
    /// 流式通道阶段编排：准备（预检 / 能力判定）→ 字节（流式搬运）。
    /// 与中转路径的差别在于没有"设备端复制中转文件"这一步——设备端不产生中转副本。
    /// 阶段上报 pct=NaN 表示非字节阶段（不确定态）。
    /// </summary>
    internal static async Task RunStreamStagesAsync(IProgress<(double pct, string msg)>? progress,
        string prepareMessage, TransferStepAsync prepare, TransferStepAsync bytes)
    {
        progress?.Report((double.NaN, prepareMessage));
        await prepare();
        await bytes();
    }

    /// <summary>
    /// 取当前列表中某设备文件的已知大小（字节）；不在当前视图里（如 find 展开出的子目录文件）返回 null。
    /// 供传输编排计算多文件总字节（design D2）。
    /// </summary>
    public long? TryGetRemoteSize(string devicePath)
    {
        foreach (var item in List.Items.Cast<ListViewItem>())
            if (item.Tag is FileEntry e && !e.IsDir && e.Path == devicePath)
                return e.Size;
        return null;
    }
}

/// <summary>权限不足异常。</summary>
public class PermissionException : Exception
{
    public PermissionException(string message) : base(message) { }
}
