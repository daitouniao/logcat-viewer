# Tasks

> 实施标识：分支 `wt/rust-core-capture-read`，worktree 路径以 `git worktree list` 定位（禁止写入本机绝对路径）。合入目标分支：`master`。

## 1. 准备

- [x] 1.1 创建 worktree 与分支 `wt/rust-core-capture-read`（`git worktree add` 需当轮授权），验证 `git worktree list` 可见该分支与目录
- [x] 1.2 在 worktree 内跑一次 Rust 串行基线（`cargo test --workspace -- --test-threads=1`），与 `docs/TESTING.md` §6 的基线条数一致后再动手

## 2. 状态门禁

- [x] 2.1 red-first：状态矩阵测试补 `Running/Stopping/Stopped` 上 `RowCount/Page` 放行、`OpenQuery` 与标记类仍拒，并同步 `state_matrix_matches_d23` 逐格表；先确认新断言必红
- [x] 2.2 修改状态矩阵放行三个采集态的 `RowCount/Page`，验证 `cargo test -p logcore_core state` 全绿且 `state_open_query_only_loaded` 行为不变；同步更新 `row_count` 注释（不再限定仅 `Loaded`）

## 3. 快照发布（段 + 字典/崩溃表）

- [x] 3.1 red-first：为 `LiveIndex` 增补快照一致性用例（快照同时携带段与字典/崩溃、行数不超前于快照覆盖行），先确认必红
- [x] 3.2 实现 `LiveMeta` / `LiveSnapshot` 与字典/崩溃的按需重建快照，`Indexer` 暴露字典快照与末尾定稿入口；文件装载路径发布空元数据；同步改 `LiveIndex` 既有调用点（`segment.rs` 的 `publish_never_reports_rows_beyond_visible_segments`、`source_tests.rs` 的 `consumer_publishes_segments_per_batch`，以及 `stream_load` 的两处发布闭包），验证 `cargo test -p logcore_core segment` 与既有装载用例全绿
- [x] 3.3 消费者每批发布带字典/崩溃的快照；仅正常排空（未写失败、未被丢弃）时定稿末尾崩溃头、冻结并发布最终快照与行数，写失败与关闭路径跳过，验证 `consume_publishes_meta_per_batch`、`consume_finalizes_trailing_crash_on_stream_end`、`consume_write_failure_keeps_failure_snapshot` 通过

## 4. 采集读面

- [x] 4.1 red-first：采集句柄读取用例——运行中行数与取页、已发布行边界返回空页、追加后历史行不变，先确认必红
- [x] 4.2 采集受理时把采集文件交给消费者与句柄共享，采集态行数取实时已发布值，验证 `capture_running_row_count_and_page`、`capture_row_count_matches_descriptor`、`capture_page_beyond_published_rows_is_empty`、`capture_history_rows_stable_after_more_batches` 通过
- [x] 4.3 实现采集页装配（段定位、定位读文本、tag 与崩溃摘要取自快照、标记恒未标记、复用 v1 编码），验证 `capture_page_text_matches_feed_without_crlf`、`capture_page_slices_match_file_source`、`capture_page_rows_unmarked` 通过
- [x] 4.4 采集页读取错误口径：截断与读取失败整页报错并携带采集文件路径、状态不变；改名后仍读绑定内容，验证 `capture_page_truncated_returns_io_error`、`capture_page_after_rename_reads_bound_content` 通过
- [x] 4.5 崩溃摘要定稿：窗口未定稿无摘要、补足前瞻后带上、停止后末尾定稿、停止返回后行数与摘要为终值、非崩溃行无摘要，验证 `capture_crash_summary_pending_then_ready`、`capture_crash_summary_finalized_on_stop`、`capture_stop_returns_final_rows_and_summary`、`capture_non_crash_rows_have_no_summary` 通过
- [x] 4.6 并发与只读：慢消化期间推送与取页并发返回当前快照、取页不推进进度、排空期间取页可见，验证 `capture_page_during_feed_returns_snapshot`、`capture_page_does_not_advance_progress`、`capture_page_during_drain_visible` 通过
- [x] 4.7 作废与关闭边界：消费线程 panic 后取页返回句柄作废码、关闭后返回已关闭（含取页已过入口门禁后资源在并发关闭中消失时按状态复查返回已关闭）、查询与标记仍被拒，验证 `capture_page_poisoned_returns_20`、`capture_page_closed_returns_closed`、`capture_query_and_marks_still_rejected` 通过

## 5. 回归与文档

- [x] 5.1 跑全量 Rust 串行测试与 en-US 口径回归（`cargo test --workspace -- --test-threads=1` 加 `bash scripts/run-tests-en-us.sh`），与 1.2 基线对比确认无新增失败
- [x] 5.2 同批更新 `docs/TESTING.md` 的用例数与覆盖率（本 change 改动用例即更新），核对数字与实跑一致
- [x] 5.3 按 CI 四作业同口径验证宿主层零改动无回归：`cargo build` 后跑既有 C# 绑定集成测试（随 5.1 的 en-US 全量）、`dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release`、MCP 侧 `npm ci && npm run build && npm test` 全绿
- [x] 5.4 运行 `openspec validate rust-core-capture-read --strict` 通过
- [x] 5.5 对字典/崩溃快照重建做一次轻量探针（临时 ignored 用例，仅记录每批重建耗时与字典规模，不设阈值、不提交探针代码）；若显示热点，记录到验收说明，分块字典另立 change

## 6. 合入

- [ ] 6.1 将 `wt/rust-core-capture-read` 合入 `master`，合入后在主树重跑全量测试确认无新增失败

## Workflow follow-up

- 验收与归档口径：用户已授权「UT/IT 完成即可归档」；归档仍须 tasks 全部关闭、wt 已合入 `master`，并同批将关联探索笔记移入 `openspec/notes/archive/`、清除该 change 的 worktree。
- 本 change 落地后解除 `next-adb-capture` 实时查看的外部阻塞，该 change 在本 change 合入 `master` 后继续。
- UI 侧（`next-adb-capture`）需在停止排空后刷新末尾页，才能取得定稿的崩溃摘要；不新增摘要待定标志。
- 增量过滤与通知（L2/L3）在本 change 验收后另立 change。
