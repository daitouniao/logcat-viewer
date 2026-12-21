# Tasks —— dir-timeline

- [ ] 0.0 建立 apply 专用 worktree：分支 `wt/dir-timeline`，目录按 §2.3 约定置于仓库同级 `logcat-wt/dir-timeline/`；worktree 标识以 `git worktree list` 输出为准（本任务仅登记标识，创建需当轮 git 写授权）

## 1. core 目录扫描（Rust）

- [ ] 1.1 新建 `crates/core/src/dir_scan.rs`：目录递归枚举（符号链接/连接点不跟随、循环不死循环）+ 分类判定链（压缩魔数 > DLT 魔数 > 文本嗅探，扩展名不参与）+ 分卷压缩识别（独立错误码上报拒收）；UT `DirScanTests::classify_prefers_magic_over_extension`、`DirScanTests::unsupported_file_does_not_abort`、`DirScanTests::recursive_descends_subdirs`、`DirScanTests::symlink_not_followed`、`DirScanTests::split_archive_rejected_with_dedicated_code`
- [ ] 1.2 散装文件时间探针：文本行首时间、DLT 存储头时间（复用 `DltDecoder` 探针先例）、单文件 gzip 前向解压；无时间上报不可用；UT `DirScanTests::text_file_first_last`、`DirScanTests::dlt_storage_header_range`、`DirScanTests::gz_file_range`、`DirScanTests::timeless_reports_unavailable`
- [ ] 1.3 容器 entry 展开：zip/7z 目录列举直读、tar.gz 扫描内前向解压，逐 entry 时间范围 + core 端聚合范围；加密/不支持压缩方法 entry 报时间不可用；容器损坏报错误不中断目录扫描；UT `DirScanTests::zip_entry_ranges_and_aggregate`、`DirScanTests::targz_progressive_entries`、`DirScanTests::encrypted_entry_unavailable`、`DirScanTests::corrupt_container_isolated_error`
- [ ] 1.4 事件通道与取消：沿用 `ScanEventQueue` 轮询先例（渐进上报、终态恰为末条、异步取消后不再上报）、枚举后按大小升序顺序执行、不写盘不建缓存；根目录不可读报错终结、子目录不可读上报错误项不中断；UT `DirScanTests::progressive_order_and_terminal_last`、`DirScanTests::cancel_stops_reports`、`DirScanTests::scan_writes_nothing`、`DirScanTests::unreadable_subdir_reports_error_item`
- [ ] 1.5 cabi 导出三件（begin_dir_scan / poll_dir_scan_events / cancel_dir_scan）与 ABI 描述；UT `cabi::DirScanApiTests::begin_poll_cancel_roundtrip`

## 2. next 互操作

- [ ] 2.1 `Next.Interop` 绑定三个新导出（`TryBind` 缺失报 `NotSupportedException` 先例）+ 目录扫描结果模型；测试 `LogcoreLibraryBindingTests::DirScanExportsBound`

## 3. next 目录时间轴面板

- [ ] 3.1 新菜单项 + 非模态弹窗（`Window.Show()` 先例），`Closed` 取消扫描释放任务；测试 `DirTimelineWindowTests::OpenDoesNotBlockMain`、`DirTimelineWindowTests::CloseCancelsScan`
- [ ] 3.2 目录列表面板：文件清单先呈现、时间范围渐进补齐、递归结果平铺呈现（相对路径列）并全局按起始时间排序（不可用置尾按相对路径）、容器展开至 entry 级显示范围与聚合、不可读子目录错误项可辨识标注；测试 `DirTimelinePanelTests::ListFirstThenRangesFill`、`DirTimelinePanelTests::SortByStartPutUnavailableLast`、`DirTimelinePanelTests::FlatListShowsRelativePath`、`DirTimelinePanelTests::ContainerExpandShowsEntries`、`DirTimelinePanelTests::UnreadableSubdirAnnotated`
- [ ] 3.3 面板文案接入 `Loc.*` 并双语生成断言（`LangScope.InZh` / `InEn` 各一遍）；测试 `DirTimelineLocalizationTests::PanelStrings_Zh`、`DirTimelineLocalizationTests::PanelStrings_En`

## 4. 快速切换与状态持久化

- [ ] 4.1 `DirWorkspaceStore`（FavoritesStore 立即落盘模式，键 = 目录 + 相对文件名，原子写、损坏重建）：过滤条件、标记、滚动位置变更即落盘；测试 `DirWorkspaceStoreTests::PersistsOnChange`、`DirWorkspaceStoreTests::AtomicWriteSurvivesCorruptFile`
- [ ] 4.2 目录内 LRU 快速切换器（快捷键 + 面板入口），切换 = 先落盘再关旧文档后开新文档，无双文档并存；实现时核对主界面快捷键表避免冲突；测试 `DirWorkspaceSwitcherTests::SwitchClosesOldOpensNew`、`DirWorkspaceSwitcherTests::LruOrder`、`DirWorkspaceSwitcherTests::StateRestoredOnReturn`
- [ ] 4.3 跨会话恢复：重启后打开同目录同文件恢复过滤、标记、滚动位置；测试 `DirWorkspaceRestoreTests::RestoreAfterRestart`

## 5. 跳转到时间

- [ ] 5.1 跳转到时间 + 直接打开入口：复用 jump-to-hit 分页定位链路，定位首个 ≥ 时刻的行，两行之间取后一行，超范围钳制首/末行，不改变装载与过滤状态；时间不可用仅打开；直接打开与按时刻打开行为一致但不跳转；测试 `JumpToTimeTests::LocatesSelectedMoment`、`JumpToTimeTests::ClampsBeyondRange`、`JumpToTimeTests::BetweenRowsPicksLater`、`JumpToTimeTests::UnavailableTimeOpensOnly`、`JumpToTimeTests::DirectOpenNoJump`

## 6. 对外描述面与收口

- [ ] 6.1 README.md 与 README.zh-CN.md 功能清单同步新增目录时间轴说明，两 README 措辞一致；验证：逐字比对两文件新增段落
- [ ] 6.2 逐项核对新增 interop 导出与面板入参/描述文案与实际功能一致（schema 与说明匹配门禁）；验证：核对清单逐项打勾并附在汇报
- [ ] 6.3 全量测试收口（AI 工具按面手工跑齐并如实报口径；一键 ci-check.sh 须用户普通终端执行）：rust core UT（含 dir_scan 新增）+ cabi + Next.Tests（Release，沙箱跑用 `.tmp-test` TMP 绕法，对照 docs/TESTING.md §3.7 已知伪失败类别）；验证：无新增失败

## Workflow follow-up

- 用户评审通过后按 AGENTS.md §2.3 在独立 worktree apply；apply 完成跑测试（§一.4 口径），交用户验收。
- 验收通过后（用户明确指示）：wt 合入主分支 → openspec archive → worktree 清除，同批归档探索笔记（本 change 无独立探索笔记，B2 卡保留在 notes/）。
