# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/rust-core-marks-persist`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支
- [x] 1.2 复核 `design.md` 与 specs delta 一致：已拍决策（首次一次性告警、后写覆盖不保全、无缓存目录不持久化、关闭时最后写入失败静默、清空保留合法空文件、高版本按不可读且后续写入覆盖、孤儿标记文件接受累积、头只存大小与头部指纹、恢复只读不重写、文件缩小按单条丢弃不整份拒绝）均落入设计与规范，无「待拍」标记；验证：通读 `design.md` 与 `specs/logcore/marks/spec.md`，确认无未决项

## 2. 标记持久化格式

- [x] 2.1 新增 `crates/core/src/marks_persist.rs` 并在 `lib.rs` 注册：`LCMM` v1 定长头 32 字节 + 16 字节条目（`row/offs/len`）的编码与结构校验；头只含魔数、版本、源大小、头部指纹、写入时行数、条目数，不存 mtime/尾部指纹；魔数、版本、总长、条目数、升序、行号与偏移长度越界一律判整份不可读；验证：`marks_persist_roundtrip`、`marks_persist_bytes_match_golden_dump`、`marks_persist_rejects_bad_magic`、`marks_persist_rejects_version`、`marks_persist_rejects_length`、`marks_persist_rejects_unsorted`、`marks_persist_rejects_oob_row`、`marks_persist_rejects_entry_count_gt_rows`、`marks_persist_rejects_negative_offs`、`marks_persist_rejects_negative_len`
- [x] 2.2 键派生与 `.lcs` 共用可读前缀 + 全路径 FNV-1a 十六进制，仅后缀改 `.lcm`；不改变现有 `.lcs` 派生与字节格式；验证：新增 `.lcm` 键派生用例与既有 `sidecar_key_matches_golden_vectors`、`sidecar_bytes_match_golden_dump` 全绿

## 3. 装载恢复

- [x] 3.1 `Marks` 增加整体替换入口；`marks_persist::load_into` 实现存活规则乙：头部指纹相同且文件未变短才读取；逐条要求 `row < 当前行数` 且 `(offs, len)` 与当前索引一致，否则单条丢弃；文件缩小但未变短时也按单条丢弃，不整份拒绝；结构损坏整份按空集合；加载只读，不重写或删除 `.lcm`；验证：`marks_persist_restore_valid`、`marks_persist_head_changed_miss`、`marks_persist_shorter_miss`、`marks_persist_grown_restore`、`marks_persist_entry_mismatch_dropped`、`marks_persist_row_oob_dropped`、`marks_persist_corrupt_empty`、`marks_persist_missing_empty`、`marks_persist_high_version_empty`、`marks_persist_restore_does_not_rewrite`（测试专用写次数为 0）
- [x] 3.2 在 `load_local` 的 `store_result` 之后、`run_loader` 置 `Loaded` 之前接入恢复；缓存命中与完整解析两条路径都恢复；代理暂存与采集路径不恢复；验证：`marks_restored_by_done`、`marks_restored_on_cache_hit`、`marks_restored_after_full_parse`；代理侧由写入用例 `proxy_source_no_marks_file` 覆盖

## 4. 写入、防抖与告警

- [x] 4.1 实现每源写线程（在发布 `Loaded` 之前安装）：装载线程接收 `Arc<Marks>`，写线程句柄存入 `Inner`；仅成员实际变化时通知、约 500 ms 防抖合并、写前创建缓存目录、取集合快照并复位脏位（写期间的新变更重新置脏）、按当前索引组装条目、临时文件 `.lcm.tmp-*` + `sync_all` + 改名原子替换；关闭时若脏先同步写一次再退出；空集合写合法空文件；验证：`marks_persist_debounce_coalesces`（`set_marks_debounce_ms` 测试钩子）、`marks_persist_close_flushes`、`marks_persist_clear_writes_empty`、`marks_persist_atomic_no_temp_left`、`marks_persist_creates_cache_dir`、`marks_persist_unknown_version_overwritten`
- [x] 4.2 事件枚举新增非终态告警：`type="warning"`、`kind="marksPersistFailed"`、`params` 携带标记文件路径与系统错误号；同一源首次失败经 `AtomicBool` 只发一次；告警不计终态、不改状态；同步更新 `events.rs` 的 `to_json`、`kind`（穷尽匹配）与 `is_terminal`；cabi `poll_events` 原样透传；验证：`marks_persist_failure_warns_once`、`marks_persist_state_stays_loaded_after_failure`、`warning_event_is_not_terminal`、`warning_event_json_shape`
- [x] 4.3 `mark` / `unmark` / `clear_marks` 成功后通知写线程；锁顺序保持「先 `inner` 读行数与写线程句柄、释放后再取 `Marks` 锁」；未传缓存目录、代理暂存与采集源不创建写线程；验证：`marks_persist_mark_triggers_write`、`marks_persist_no_cache_dir_no_file`、`proxy_source_no_marks_file`、`capture_source_no_marks_file`

## 5. 生命周期与缓存治理

- [x] 5.1 关闭路径在释放源资源前完成写线程收尾（若脏先写一次，失败不单独告警）；`cleanup_resources` 统一取走 `Inner` 中的写线程，装载安装前检查取消，关闭 join 装载线程后再次取走写线程以覆盖装载期间安装的竞态；取消、失败与 `Drop` / 未关闭释放取走写线程并停止：只阻止发起新写，已开始的原子写允许完成后再退出、不 join，不做最后一次写；关闭、取消、失败与释放均不删除 `.lcm`；关闭返回不受写入失败影响；验证：`marks_persist_close_keeps_file`、`marks_persist_close_failure_still_ok`、`marks_persist_close_failure_no_warning`（模块内直接检查 writer 的 `warned` 标志，关闭会清事件）、`marks_persist_cancel_stops_writer`、`marks_persist_drop_stops_writer`、`marks_persist_close_during_load_stops_writer`
- [x] 5.2 启动维护与容量回收只处理 `.lcs`：`.lcm` 原样保留、不计入缓存统计、不设容量上限；`logcat_*.lcm.tmp-*` 写入残留仍按临时文件清理；验证：`maintain_keeps_marks_file`、`maintain_keeps_orphan_marks_file`、`maintain_removes_marks_temp_residue`、`sidecar_eviction_keeps_marks_file`
- [x] 5.3 并发口径：两个写入者先后整体覆写同一标记文件，后完成者生效、文件结构有效、不合并；验证：`marks_persist_last_writer_wins`

## 6. C# 事件模型

- [x] 6.1 旧查看器 `logcat-viewer/Services/Logcore/LogcoreContracts.cs` 的 `LogcoreEvent` 增加 `Kind`，`warning` 复用现有 `Params` 解析；扩展现有 `All_five_event_types_parse` 为六类并新增专用 `WarningEventParsesKindAndParams`；不新增标记方法、不接 UI；验证：`WarningEventParsesKindAndParams`、更新后的六类解析用例
- [x] 6.2 Next 互操作 `logcat-next/Next.Interop/LogcoreModels.cs` 的 `LogcoreEvent` 新增 `Kind` 与 `Params`（当前无参数字段），error 与 warning 均解析；`Next.Tests` 新增 `WarningEventParsesKindAndParams`；验证：该用例全绿

## 7. 集成验证与合入

- [x] 7.1 Rust 全量：`cargo build` + `cargo test --workspace -- --test-threads=1`，相对基线 522 条无新增失败；新增用例数同步 `docs/TESTING.md` §6；验证：构建与串行测试输出全绿，文档数字与实测一致
- [x] 7.2 C# 全量：`dotnet test` 与 `bash scripts/run-tests-en-us.sh` 双语各跑一遍，相对基线 C# 930 / Next 146 无新增失败；测试数字变化时同批更新 `docs/TESTING.md` §0/§8 与 README 数字/徽章；验证：两次输出全绿，文档数字与实测一致
- [x] 7.3 wt 合入目标分支：把 `wt/rust-core-marks-persist` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交

## Workflow follow-up

- 合入后不单独发版：等 UI 标记面板 / 告警展示一起进入下一稳定版；发版时按版本双轨流程执行，不在本 change 内触发。
- 用户验收通过并明确指示归档后，执行 `openspec archive rust-core-marks-persist`，同批清除该 change 的 worktree。
- 归档时同步更新 `openspec/specs/logcore/marks/spec.md` 的 Purpose：删除「不含持久化」表述（OpenSpec 对既有 capability 的 Purpose 不走 delta 合并，须直接改主规范）。此步在归档批次内执行，不单独提 change。
