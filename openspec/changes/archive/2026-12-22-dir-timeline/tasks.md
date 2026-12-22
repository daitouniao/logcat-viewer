# Tasks —— dir-timeline

- [x] 0.0 建立 apply 专用 worktree：分支 `wt/dir-timeline`，目录按 §2.3 约定置于仓库同级 `logcat-wt/dir-timeline/`；worktree 标识以 `git worktree list` 输出为准（本任务仅登记标识，创建需当轮 git 写授权）

## 1. core 目录扫描（Rust）

- [x] 1.1 新建 `crates/core/src/dir_scan.rs`：目录递归枚举（符号链接/连接点不跟随、循环不死循环）+ 分类判定链（压缩魔数 > DLT 魔数 > 文本嗅探，扩展名不参与）+ 分卷压缩识别（独立错误码上报拒收）；UT `DirScanTests::classify_prefers_magic_over_extension`、`DirScanTests::unsupported_file_does_not_abort`、`DirScanTests::recursive_descends_subdirs`、`DirScanTests::symlink_not_followed`、`DirScanTests::split_archive_rejected_with_dedicated_code`
- [x] 1.2 散装文件时间探针：文本行首时间、DLT 存储头时间（复用 `DltDecoder` 探针先例）、单文件 gzip 前向解压；无时间上报不可用；UT `DirScanTests::text_file_first_last`、`DirScanTests::dlt_storage_header_range`、`DirScanTests::gz_file_range`、`DirScanTests::timeless_reports_unavailable`
- [x] 1.3 容器 entry 展开：zip/7z 目录列举直读、tar.gz 扫描内前向解压，逐 entry 时间范围 + core 端聚合范围；加密/不支持压缩方法 entry 报时间不可用；容器损坏报错误不中断目录扫描；UT `DirScanTests::zip_entry_ranges_and_aggregate`、`DirScanTests::targz_progressive_entries`、`DirScanTests::encrypted_entry_unavailable`、`DirScanTests::corrupt_container_isolated_error`
- [x] 1.4 事件通道与取消：沿用 `ScanEventQueue` 轮询先例（渐进上报、终态恰为末条、异步取消后不再上报）、枚举后按大小升序顺序执行、不写盘不建缓存；根目录不可读报错终结、子目录不可读上报错误项不中断；UT `DirScanTests::progressive_order_and_terminal_last`、`DirScanTests::cancel_stops_reports`、`DirScanTests::scan_writes_nothing`、`DirScanTests::unreadable_subdir_reports_error_item`
- [x] 1.5 cabi 导出三件（begin_dir_scan / poll_dir_scan_events / cancel_dir_scan）与 ABI 描述；UT `cabi::DirScanApiTests::begin_poll_cancel_roundtrip`
  - 实现增补：另加 `logcore_free_dir_scan` 释放作业句柄（无释放导出会泄漏作业与线程），ABI 能力集增 `directoryScan`，并补 `abi_info_reports_directory_scan_capability` 断言。

## 2. next 互操作

- [x] 2.1 `Next.Interop` 绑定四个新导出（begin / poll / cancel / free；`TryBind` 缺失报 `NotSupportedException` 先例）+ 目录扫描事件模型；测试 `DirScanInteropTests::DirScanExportsBound`、`DirScanInteropTests::CollectsFilesAndRanges`、`DirScanInteropTests::CancelStopsWithTerminal`
  - 落地：`Exports` 增 `BeginDirScan` / `PollDirScanEvents` / `CancelDirScan` / `FreeDirScan` 与 `SupportsDirScan` 能力判定；`LogcoreDirScan`（发起即返、轮询、异步取消、幂等释放）对齐 `LogcoreExportJob` 范式；`LogcoreDirEvent` 覆盖 file / range / itemError / done / cancelled / error 与 `HasRange` / `IsTerminal`。

## 3. next 目录时间轴面板

- [x] 3.1 新菜单项 + 非模态弹窗（沿 `StatsPanelWindow` 的 `Show(this)` 非模态先例），`Closed` 取消扫描并释放作业；测试 `DirTimelineWindowTests::OpenDoesNotBlockMain`、`DirTimelineWindowTests::CloseCancelsScan`、`DirTimelineWindowTests::TerminalReportStopsScanning`、`DirTimelineWindowTests::UnsupportedEngineShowsHint`
  - 落地：File 菜单新增 `Menu.DirTimeline` → 目录选择（`OpenFolderPickerAsync`）→ `DirTimelineWindow.Show(this)`（已开则前置）；`DirTimelineViewModel` 承载扫描作业（`Opened` 发起 / `Tick` 轮询 / `Close` 取消并释放），窗口以 120ms `DispatcherTimer` 驱动轮询、`Closed` 停表并关作业；新增 `IDirScanSession` seam 供寿命测试注入假扫描；旧引擎缺导出 / 原生库缺失时置 `Unavailable` 并呈 `DirTimeline.Unsupported` 文案（不抛给窗口）。弹窗行为在 ViewModel 层验证（仓库无法 headless 构造窗口，沿 `FilterFocusGuardTests` 先例）。
- [x] 3.2 目录列表面板：文件清单先呈现、时间范围渐进补齐、递归结果平铺呈现（相对路径列）并全局按起始时间排序（不可用置尾按相对路径）、容器展开至 entry 级显示范围与聚合、不可读子目录错误项可辨识标注；测试 `DirTimelinePanelTests::ListFirstThenRangesFill`、`DirTimelinePanelTests::SortByStartPutUnavailableLast`、`DirTimelinePanelTests::FlatListShowsRelativePath`、`DirTimelinePanelTests::ContainerExpandShowsEntries`、`DirTimelinePanelTests::UnreadableSubdirAnnotated`
  - 落地：`DirTimelineRow`（路径 / 大小 / 容器展开 / entry 行 / 文件级范围）与 `DirTimelineEntryRow`、`DirTimelineErrorRow`；VM 按事件增量入列（`Compare` 定位插入）与范围到达后就地 `Items.Move` 重排（不清空重建，界面平滑）；错误原因按错误码取 `DirTimeline.ErrorUnreadable` / `DirTimeline.ErrorSplitArchive`；互操作错误码表同步补 `SplitArchive = 27`（`SPLIT_ARCHIVE`）。
- [x] 3.3 面板文案接入 `Loc.*` 并双语生成断言（`LangScope.InZh` / `InEn` 各一遍）；测试 `DirTimelineLocalizationTests::PanelStrings_Zh`、`DirTimelineLocalizationTests::PanelStrings_En`
  - 落地：面板全部文案（标题 / 目录标注 / 扫描中 / 时间不可用 / 两类错误原因 / 菜单项）均取 `Loc.*`，测试用真实语言目录在两种语言下各生成一遍并断言，含错误区原因按错误码分流。

## 4. 快速切换与状态持久化

- [x] 4.1 `DirWorkspaceStore`（FavoritesStore 立即落盘模式，键 = 目录 + 相对文件名，原子写、损坏重建）：过滤条件、标记、滚动位置变更即落盘；测试 `DirWorkspaceStoreTests::PersistsOnChange`、`DirWorkspaceStoreTests::AtomicWriteSurvivesCorruptFile`
  - 落地：`Next.App/Storage/DirWorkspaceStore.cs`（唯一临时文件 + Move 覆盖原子写、损坏重建、目录/文件双上限防膨胀）；过滤快照复用 `FilterSnapshotSettings`（`MainViewModel.CaptureDirWorkspaceSnapshotAsync` / `RestoreDirWorkspaceSnapshotAsync`）；滚动行由窗口防抖落盘、过滤生效信号即时落盘；标记由引擎按文档路径自持久化（core `marks_path` 缓存先例），宿主不重复落盘。
- [x] 4.2 目录内 LRU 快速切换器（快捷键 + 面板入口），切换 = 先落盘再关旧文档后开新文档，无双文档并存；实现时核对主界面快捷键表避免冲突；测试 `DirWorkspaceSwitcherTests::SwitchClosesOldOpensNew`、`DirWorkspaceSwitcherTests::LruOrder`、`DirWorkspaceSwitcherTests::StateRestoredOnReturn`
  - 落地：`DirWorkspaceController`（LRU 置前、切换前 `PersistCurrent`、环形 `NextInLru`）；面板行/entry 的「打开 / 起始 / 末尾」按钮即面板入口；快捷键 `Ctrl+Tab` / `Ctrl+Shift+Tab`（核对 OnKeyDown：M / F2 / F5 / Ctrl+C / Ctrl+End 无冲突）；切换本体 = `LoadFileAsync` 顶替旧源（单文档约束，测试断言 Provider 引用替换）。
- [x] 4.3 跨会话恢复：重启后打开同目录同文件恢复过滤、标记、滚动位置；测试 `DirWorkspaceRestoreTests::RestoreAfterRestart`
  - 落地：`dir-workspace.json` 随设置根持久化（`AppStorage.Roots.Root`，仅会话内为内存态）；重启 = 新 `LoadFrom` 实例读回过滤快照与滚动行，标记由引擎缓存按同路径恢复。

## 5. 跳转到时间

- [x] 5.1 跳转到时间 + 直接打开入口：复用 jump-to-hit 分页定位链路，定位首个 ≥ 时刻的行，两行之间取后一行，超范围钳制首/末行，不改变装载与过滤状态；时间不可用仅打开；直接打开与按时刻打开行为一致但不跳转；测试 `JumpToTimeTests::LocatesSelectedMoment`、`JumpToTimeTests::ClampsBeyondRange`、`JumpToTimeTests::BetweenRowsPicksLater`、`JumpToTimeTests::UnavailableTimeOpensOnly`、`JumpToTimeTests::DirectOpenNoJump`
  - 落地：`DirTimeLocator`（秒粒度前向取页换算，`IPageFetcher` seam）经 `MainViewModel.LocateDocRowForTime`（仅全量视图）进入 `OnScrollRequested` 既有链路；面板行 / entry 的「起始 / 末尾」时刻打开与「打开」直接入口由 `DirTimelineViewModel.OpenRequested` 携带（时刻不可用时恒 null）。

## 6. 对外描述面与收口

- [x] 6.1 README.md 与 README.zh-CN.md 功能清单同步新增目录时间轴说明，两 README 措辞一致；验证：逐字比对两文件新增段落
- [x] 6.2 逐项核对新增 interop 导出与面板入参/描述文案与实际功能一致（schema 与说明匹配门禁）；验证：核对清单逐项打勾并附在汇报
  - 补充（用户要求）：新增 `mcp/test/capability-coverage.test.ts`——把「引擎 ABI 能力 ↔ MCP 消费/豁免」钉成断言（解析 `crates/cabi/src/lib.rs` 的 `ABI_CAPABILITIES` 双向核对、门控型须有 `<名>Capability()` 实现、豁免型须附理由且不得反向存在门控、有 dll 时运行时能力集须全部登记）；本 change 新增的 `directoryScan` 即登记为 exempt（仅 next UI 消费）。负向验证：删掉 `directoryScan` 登记项后两条断言即失败。
- [x] 6.3 全量测试收口（AI 工具按面手工跑齐并如实报口径；一键 ci-check.sh 须用户普通终端执行）：rust core UT（含 dir_scan 新增）+ cabi + Next.Tests（Release，沙箱跑用 `.tmp-test` TMP 绕法，对照 docs/TESTING.md §3.7 已知伪失败类别）；验证：无新增失败

## Workflow follow-up

- [x] wt 合入目标分支 `master`（归档前置，合入后勾选）
- 用户评审通过后按 AGENTS.md §2.3 在独立 worktree apply；apply 完成跑测试（§一.4 口径），交用户验收。
- 验收通过后（用户明确指示）：wt 合入主分支 → openspec archive → worktree 清除，同批归档探索笔记（本 change 无独立探索笔记，B2 卡保留在 notes/）。
