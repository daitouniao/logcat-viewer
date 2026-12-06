# Tasks：采集期崩溃条件下推（延迟判定 + 定稿回补）

## 0. worktree

- [x] 0.1 记录本次 apply 的 worktree 标识：分支 `wt/logcore-collect-crash-filter`，wt 目录标识 `logcat-wt/logcore-collect-crash-filter`（相对仓库同级，`git worktree list` 可定位），基线提交 `64c6ebe`

## 1. 放开采集查询的崩溃条件

- [x] 1.1 移除采集查询对非空 `crashKinds` 的拒绝，保留空集合视同未携带、集合外取值按参数错误拒绝；删除旧断言用例 `live_filter_rejects_crash_condition`（由新用例覆盖语义反转），验证用例：`live_query_crash_kinds_accepted`、`live_query_crash_kinds_empty_identity`、`live_query_crash_kinds_out_of_range_rejected`

## 2. 实时扫描的崩溃预筛

- [x] 2.1 实时扫描按快照崩溃表构建类别命中行集合并接入既有预筛，验证用例：`scan_live_crash_prescreen_hits`、`scan_live_crash_prescreen_all_kinds_not_identity`、`scan_live_crash_prescreen_combines_with_level_and_msg`

## 3. 判定水位与增量判定

- [x] 3.1 仅对携带非空 `crashKinds` 的查询维护「已判定到的文档行」，按「已发布行数 − 前瞻窗口」推进增量判定（扫描增加判定上界，行数不足窗口时饱和为 0）；未携带崩溃条件的查询保持现有增量起点与全量判定，验证用例：`live_query_crash_tail_deferred`、`live_query_crash_tail_advances_after_window`、`live_query_without_crash_kinds_has_no_delay`
- [x] 3.2 携带非空 `crashKinds` 时开启回填按水位截断；源已排空定稿（含排空已完成、状态尚未切换为已停止的窗口）时回填全量判定、不截断；未携带时回填全部已发布行，验证用例：`live_query_crash_backfill_truncates_tail`、`live_query_crash_backfill_finds_settled_crashes`、`live_query_crash_open_after_stop_full_backfill`、`live_query_crash_open_after_finalize_race_full`

## 4. 定稿补判

- [x] 4.1 排空定稿路径向活动查询发出定稿信号并补判剩余尾部行；定稿标记随定稿快照在发布锁内原子发布（不依赖释放锁后才写入的 `settle` 或源状态），验证用例：`live_query_crash_tail_finalized_on_stop`、`live_query_crash_final_rows_terminal`、`live_query_crash_finalize_no_duplicates`
- [x] 4.2 失败、丢弃、关闭路径不定稿、不补判，验证用例：`live_query_crash_write_failure_no_finalize`、`live_query_crash_closed_no_finalize`

## 5. 结果集、事件与一致性

- [x] 5.1 结果集只追加且严格升序（含延迟与补判混合），验证用例：`live_query_crash_results_ascending_only_append`、`live_query_crash_non_crash_tail_not_included`
- [x] 5.2 补判命中计入所在批次事件、未命中不产生事件；停止定稿补判命中产生一条 `filter_appended`、未命中不产生，且该事件先于 stopped 事件，验证用例：`live_query_crash_appended_event_counts_backfill`、`live_query_crash_no_event_when_tail_misses`、`live_query_crash_finalize_emits_event`、`live_query_crash_no_event_when_finalize_misses`、`live_query_crash_finalize_event_before_stopped`
- [x] 5.3 采集与文件源同口径，验证用例：`live_query_crash_matches_file_query_same_rows`、`live_query_crash_matches_file_query_with_other_conditions`

## 6. 对外描述面核查

- [x] 6.1 核查并清理 `crates/core` 内「采集查询拒绝崩溃条件」的注释与测试残留（README 与 MCP 工具描述已核查无该声明，MCP 只查询文件源）；验证方式：grep 复核无残留错误声明
- [x] 6.2 复核 `crates/cabi/` 导出与请求校验无 ABI 形状变化，验证方式：对比导出符号清单与现有 C# / Node 绑定调用（本次未改 cabi，导出符号与请求校验均未变）

## 7. 全量验证

- [x] 7.1 运行 `cargo test`（`crates/core` 及其依赖）并记录通过数；相对改动前基线无新增失败（串行 `--workspace`：core 890 通过 / 2 ignored，cabi 58 通过；并行跑出现 5 条 proxy 环境抖动，单跑全过）
- [x] 7.2 重建 `logcore.dll` 后运行 `logcat-next/Next.Tests` 中的引擎互操作用例，确认既有采集查询与文件查询行为未回归（debug 档重建；Next.Tests 574 条，573 通过 + `ViewportTests.JumpToTailRendersTailRows` 并行抖动，单跑通过）
- [x] 7.3 更新 `docs/TESTING.md` 的用例数（如数字变化）与相关口径说明

## 8. 部署与冒烟

- [x] 8.1 从 wt 构建 Rust 引擎产物（release 档），备份部署目标既有 dll（`logcore.dll.bak-20261206-125151`）后同步 `logcore.dll` 到部署目标 `vendor/`，未修改部署目标的 MCP `dist`
- [x] 8.2 冒烟验证：部署目标引擎 `logcore_abi_info` 能力集完整且既有能力标识未丢失（六项能力未变）；既有文件源查询行为未回归（部署副本上 `abi-info.e2e` / `e2e` / `engine-parity` 8/8 通过，含真实文件访问）。注：部署副本全量跑存在与本次无关的布局类失败（源码扫描找不到仓库、`analysis` 工具不在该 dist、discovery 用例按部署布局断言 devtree）

## 9. 收口

- [x] 9.1 wt 合入目标分支：`wt/logcore-collect-crash-filter` 已合入 `master`（合入提交 `ad6a598`，归档前置已满足）

## Workflow follow-up

- 用户验收通过并明确指示后执行 `openspec archive logcore-collect-crash-filter`，同批清除该 change 的 worktree。
