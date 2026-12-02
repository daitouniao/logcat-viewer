# Tasks

> 实施标识：分支 `wt/rust-core-live-filter`，worktree 路径以 `git worktree list` 定位（禁止写入本机绝对路径）。合入目标分支：`master`。

## 1. 准备

- [x] 1.1 创建 worktree 与分支 `wt/rust-core-live-filter`（`git worktree add` 需当轮授权），验证 `git worktree list` 可见该分支与目录
- [x] 1.2 在 worktree 内跑一次 Rust 串行基线（`cargo test --workspace -- --test-threads=1`），与 `docs/TESTING.md` §6 的基线条数一致后再动手

## 2. 状态门禁与活动查询登记

- [x] 2.1 red-first：状态矩阵测试补 `Running/Stopping/Stopped` 上 `OpenQuery` 放行、`PlanReady/Loaded/Failed` 拒绝、`Closed` 与作废返回对应码，并同步矩阵副本表；先确认新断言必红（`state_open_query_capture_states`、`state_open_query_file_source_unchanged`）
- [x] 2.2 修改状态矩阵放行三个采集态的 `OpenQuery`，更新 `state.rs` 注释与 `source.rs` 中「采集不开放查询」类注释，验证 `cargo test -p logcore_core state` 全绿
- [x] 2.3 red-first：活动查询登记三态（空 / 初始化中 / 活动）用例——占用时返回 `BUSY`、释放后可重新开启；先确认必红（`live_query_second_open_busy`、`live_query_reopen_after_free`）
- [x] 2.4 实现源共享状态内的活动查询登记与占用判定，验证 `cargo test -p logcore_core source::tests::live_query` 全绿

## 3. 段判定入口

- [x] 3.1 red-first：实时判定与文件源判定等价用例——类别组合、大小写、排除、tag、子串与正则档在同一内容上结果一致；先确认必红（`live_filter_matches_file_scan_categories`、`live_filter_matches_file_scan_case_exclude`、`live_filter_matches_file_scan_msg_regex`）
- [x] 3.2 实现按「段 + 字典/崩溃快照 + 文件文本回读」的判定入口，复用既有匹配原语，不改文件源扫描路径；验证第 3.1 组与既有 `filter` 用例全绿
- [x] 3.3 red-first + 实现：`markedOnly:true` 在采集实时判定中被参数错误拒绝、字段指向 `markedOnly`；`markedOnly:false` 视同未携带并正常开启（`live_filter_rejects_marked_only`、`live_filter_marked_only_false_absent`）
- [x] 3.4 red-first + 实现：子串/正则档规模上限在实时判定中同样生效且不降级（`live_filter_substr_limit_applies`、`live_filter_regex_invalid_applies`）

## 4. 开启回填

- [x] 4.1 red-first：开启回填用例——已发布行判定、空条件回填全部记录行、未发布行不可见；先确认必红（`live_query_backfill_published_rows`、`live_query_backfill_identity`、`live_query_ignores_unpublished_rows`）
- [x] 4.2 实现采集查询数据面（分块只追加结果 + 自持段快照 + 文件句柄）与开启回填；回填期间消费者阻塞等待、不跳过批次，验证第 4.1 组通过
- [x] 4.3 red-first + 实现：非法条件、非法正则、超限子串开启时不产生查询且源状态不变（`live_query_invalid_filter_no_query`、`live_query_regex_invalid_no_query`、`live_query_substr_invalid_no_query`）
- [x] 4.4 red-first + 实现：初始化中/活动状态下的并发开启只允许一个成功，其余返回 `BUSY`（`live_query_concurrent_open_single_winner`）
- [x] 4.5 red-first + 实现：回填期间推入的批次不丢失、不重复，回填完成后按文档顺序判定（`live_query_backfill_blocks_consumer_without_loss`）
- [x] 4.6 red-first + 实现：回填中源被关闭时，开启调用返回 `CLOSED` 且不产生查询（`live_query_open_close_race_returns_closed`）

## 5. 增量追加与事件

- [x] 5.1 red-first：增量用例——新批命中追加且保序、无命中不变、停止排空后终值；先确认必红（`live_query_appends_batch_hits`、`live_query_no_match_keeps_result`、`live_query_stop_final_rows`）
- [x] 5.2 在消费者线程发布新快照后接入增量判定与结果追加，验证第 5.1 组通过；写失败/关闭路径不追加（`live_query_write_failure_stops_appending`）
- [x] 5.3 red-first + 实现：`filter_appended` 事件仅在有新增命中时发布，字段 `matchedRows` / `matchedTotalRows` / `docTotalRows` 正确且不含行内容（`live_filter_event_fields`、`live_filter_event_absent_without_matches`、`live_filter_event_no_content`）
- [x] 5.4 同批事件顺序：增量事件先于过滤视图变更事件进入事件流（`live_filter_event_after_appended`），并更新 `events.rs` 的事件枚举、JSON、`kind` 用例与注释
- [x] 5.5 red-first + 实现：开启回填不发布过滤视图变更事件（`live_filter_event_absent_on_backfill`）

## 6. 查询读取面与生命周期

- [x] 6.1 red-first：结果行数随追加增长、正向分页、反向分页、定位；先确认必红（`live_query_row_count_grows`、`live_query_page_forward`、`live_query_page_backward`、`live_query_resolve`）
- [x] 6.2 实现采集查询的行数/定位/分页读取（页装配复用采集页路径、标记恒未标记、参数校验同口径），验证第 6.1 组与 `live_query_page_marked_false` 通过
- [x] 6.3 red-first + 实现：源关闭/失败/作废后的读取返回对应码；读取期间源关闭按竞态复查返回 `CLOSED`（`live_query_closed_returns_closed`、`live_query_failed_returns_failed`、`live_query_poisoned_returns_20`、`live_query_read_close_race_returns_closed`）
- [x] 6.4 red-first + 实现：源原位提升后结果保持可读且不再增长（`live_query_survives_promote`）；释放查询恒成功并注销登记（`live_query_free_unregisters`）
- [x] 6.5 red-first + 实现：正常排空定稿快照同步到活动查询，停止后查询页崩溃摘要与采集页一致（`live_query_crash_summary_finalized_after_stop`）

## 7. 并发与探针

- [x] 7.1 red-first + 实现：慢消化期间追加与取页并发——取页无空洞、不返回未发布行，且取页不阻塞推入（`live_query_page_during_feed`、`live_query_feed_not_blocked_by_reads`）
- [x] 7.2 对开启回填与每批判定做一次轻量探针（临时 ignored 用例，记录回填耗时、每批判定耗时与命中规模，不设阈值、不提交探针代码）；热点结论写入验收说明

## 8. 回归与文档

- [x] 8.1 跑 Rust 串行全量（`cargo test --workspace -- --test-threads=1`）与 CI 四作业同口径回归：C# en-US（`bash scripts/run-tests-en-us.sh`）、`dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release`、MCP `npm ci && npm run build && npm test`，确认无新增失败
- [x] 8.2 同批更新 `docs/TESTING.md` 的用例数与覆盖率（本 change 改动用例即更新），核对数字与实跑一致
- [x] 8.3 核查 proposal 列出的对外描述面并同步：事件枚举/JSON 注释、`kind` 用例、状态矩阵注释、源注释；确认 query 三条限定与 capture-read 新要求由 delta 承载、既有 capability 的 Purpose 不改；确认 README 与 MCP 工具描述无需改动（无采集能力变化）
- [x] 8.4 运行 `openspec validate rust-core-live-filter --strict` 通过

## 9. 合入

- [x] 9.1 将 `wt/rust-core-live-filter` 合入 `master`，合入后在主树重跑全量测试确认无新增失败

## Workflow follow-up

- 归档须 tasks 全部关闭且 wt 已合入 `master`；归档同批将 `openspec/notes/BACKLOG-CAPTURE-LIVE-FILTER.md` 移入 `openspec/notes/archive/` 并清除 worktree。
- 既有 capability 的 Purpose 不改；`query` 的三条适用范围限定与 `capture-read` 的新要求均由 delta 承载。
- UI 接入（Next 采集视图启用过滤、消费 `filter_appended`、过滤视图取页）由后续宿主 change 承接；本 change 不接 UI。
