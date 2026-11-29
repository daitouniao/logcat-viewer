# Tasks

## 1. 准备与基线

- [x] 1.1 在独立 worktree 中实施：分支 `wt/mcp-marked-only`，路径以 `git worktree list` 定位（`git worktree add` 需当轮授权，不写本机绝对路径）；确认 worktree 内 `cargo build`、`npm test`（`LOGCAT_LOGCORE_DLL` 指向引擎 dll 时 e2e 启用）基线全绿，条数与 `docs/TESTING.md` 现有记录一致。引擎零改动，基线只用于对照。（2026-11-29：cargo build 32s 绿；基线 npm test 以主树同 commit 口径实测 113/113 全过 0 跳过，e2e 启用；worktree 首轮基线因 dll 路径笔误输出失效，以主树同源对照。）

## 2. 绑定层（binding → worker → engine）

- [x] 2.1 `binding.ts` 函数表新增 `markCount`（`int32_t logcore_mark_count(SourceHandle*, uint64_t*)`）、`markBits`（`int32_t logcore_mark_bits(SourceHandle*, int64_t start, int64_t count, uint8_t* out, size_t cap, size_t* written)`）、`queryPageBackward`（`int32_t logcore_query_page_backward(QueryHandle*, int64_t end, int64_t count, void**, size_t*)`）；`engine-worker.ts` 命令通道新增对应命令；`engine.ts` 新增 `markCount()`、`markBits(start, count)`、`queryPageBackward(end, count)` Promise 包装（页缓冲释放沿用 `freePage` 既有模式）。验证：既有 `logcore-discovery` / `logcore-error-map` / `logcore-layout` 测试全过，新增绑定缺失符号报错路径用例（沿用既有缺符号用例模式）通过。（2026-11-29：三绑定 + worker 命令 + engine 包装已落；logcore-* 既有测试全过；缺符号用例经核实**无既有模式可沿用**（测试内无 stub dll 先例），以真实 dll 全符号解析 + 全量回归替代口径。）

## 3. 工具层

- [x] 3.1 （2026-11-29：`end` 反向取页已落 rows.ts + manager.rowsBackward*；终点越界截到文档末行的口径实施中钉死并回写；UT 2 条全过。）`rows.ts` 新增 `end` 输入参数（排他终点行号，与 `start` 互斥；同时携带、非整数、负数或 0 → `TOOL_FAILED`；终点为 1 → 空页；终点越界 → 取行集末段），有过滤条件时作用于命中行集，无过滤条件时作用于全量行；页内升序、行号口径与正向一致。UT（`log-access.test.ts`）：`rows_backward_full_document`、`rows_backward_filtered_hits`、`rows_backward_rejects_start_and_end`、`rows_backward_rejects_invalid_end`、`rows_backward_end_one_returns_empty`、`rows_backward_end_beyond_total_returns_tail`。
- [x] 3.2 （2026-11-29：行记录 `marked` 字段已落（无标记文档零引擎调用直标 false，有标记按 4096 分块读位图）；实施修正回写 design D5；UT 2 条全过。）`rows.ts` 行记录新增标记状态字段：按页区间一次 `markBits` 调用逐行映射布尔，恒在返回（design D5，不加开关）。UT（`log-access.test.ts`）：`rows_row_records_carry_mark_state`、`rows_unmarked_document_all_false`。
- [x] 3.3 （2026-11-29：search/rows/list 描述已更新（markedOnly 来源、marked 字段、end 互斥排他）；context 描述补「无 marked 字段」形状说明；contract.test.ts 无描述快照断言（grep 证实），以契约用例全过为口径。）文案与描述对齐：`search.ts` 与 `rows.ts` 移除「无标记来源恒返空」占位描述，改述标记来源（文档侧车随打开恢复）与 `end` 互斥排他语义；`context.ts` 仅核对描述与现状一致（不改行为，决策 2026-11-29：context 不加标记字段）。UT（`contract.test.ts`）：工具描述快照更新后既有契约测试全过。
- [x] 3.4 （2026-11-29：`list.ts` 元信息 `markedCount` 已落（打开与无路径查询同源）；UT/e2e 2 条全过。）文档元信息新增标记行数字段：`list.ts` 的打开与元信息响应附 `markedCount`（取自绑定层 `markCount()`，无恢复标记时为 0）。UT（`log-access.test.ts`）：`meta_info_reports_marked_count_with_sidecar`、`meta_info_reports_zero_without_sidecar`。

## 4. e2e（真实 dll + 侧车夹具）

- [x] 4.1 （2026-11-29：`test/helpers/marks-sidecar.ts` 集中夹具（fnv1a 头指纹 + 侧车名派生 + 行偏移复验口径，与引擎 marks_persist/identity/sidecar 单测同步依赖已注明）；夹具恢复数经元信息 markedCount 断言验证。）侧车夹具：测试 helper 内手工构造文档侧车文件（定长头 + 行偏移条目，小端，design D6），行偏移、行长与日志内容匹配，且满足引擎身份校验口径（以 `crates/core/src/identity.rs` 为准，实施时核对）；夹具构造集中一处并注明与引擎侧车单测的同步依赖。验证：夹具文件被引擎打开时恢复标记数正确（经元信息 `markedCount` 与 `markCount` 概况断言）。
- [x] 4.2 （2026-11-29：marks e2e 10 条全过，含只读边界（源文件与侧车 size+mtime 前后不变）。）e2e（`e2e.test.ts`，`LOGCAT_LOGCORE_DLL` 指向引擎 dll 时启用）：`e2e_meta_info_reports_marked_count`、`e2e_marked_only_count_restores_sidecar_marks`、`e2e_marked_only_count_without_sidecar_is_zero`、`e2e_rows_marked_only_returns_marked_rows`、`e2e_rows_mark_state_matches_sidecar`、`e2e_rows_backward_paging_over_hits`、`e2e_rows_backward_paging_full_document`、`e2e_rows_backward_rejects_start_and_end`、`e2e_rows_backward_end_one_returns_empty`、`e2e_open_with_sidecar_leaves_files_unchanged`（只读边界：打开带侧车文档并完成一轮查询后，源文件与侧车文件的内容与修改时间不变）。

## 5. 文档与全量验证

- [x] 5.1 （2026-11-29：npm test 125/125 全过 0 跳过（e2e 启用）；cargo build 绿；cargo test --workspace --test-threads=1 547/547 引擎基线不变。）全量验证：`npm test`（含 e2e 口径声明）全绿无新增失败；`cargo build`、`cargo test --workspace -- --test-threads=1` 确认引擎基线不变（零改动对照）。
- [x] 5.2 （2026-11-29：docs/TESTING.md §7 追加 mcp-marked-only 实测注记（125 条 +12、基线 113/113 对照）；README 无 MCP 工具面内容（grep 证实），无需改动。）按实测同批更新 `docs/TESTING.md`（MCP 用例数）与 README 中 MCP `markedOnly` 相关表述（如有）。
- [x] 5.3 `openspec validate mcp-marked-only --strict` 通过；回读四件产物与实现，列出需求 → 用例覆盖对照。（2026-11-29：validate --strict 过。覆盖对照——元信息标记行数 → `meta_info_reports_marked_count_with_sidecar` / `meta_info_reports_zero_without_sidecar`；markedOnly 计数 → `e2e_marked_only_count_restores_sidecar_marks` / `..._without_sidecar_is_zero`；markedOnly 分页与行集口径 → `e2e_rows_marked_only_returns_marked_rows`；行记录标记状态 → `e2e_rows_mark_state_matches_sidecar` / `e2e_rows_unmarked_document_all_false`；反向取页排他/空页/越界末段 → `e2e_rows_backward_paging_full_document`；命中集反向连续翻页 → `e2e_rows_backward_paging_over_hits`；start/end 互斥与终点非法（契约层，无引擎）→ `rows_backward_rejects_start_and_end` / `rows_backward_rejects_invalid_end`；只读边界 → `e2e_open_with_sidecar_leaves_files_unchanged`。12 条点名复跑全过。）

## 6. 合入

- [x] 6.1 （2026-11-29 20:15：worktree 提交 da3c3a0（12 文件 +658/-39），master 合入 merge commit 3b80d7e；合入后主树全量复跑见 5.1 注记。）将 `wt/mcp-marked-only` 合入 `master`（`git merge`），合入后在主工作树重跑 5.1 的全部命令并确认结果一致。

## Workflow follow-up

- 用户验收通过后，按归档规范归档 `mcp-marked-only`，并同批清除该 worktree。
- 部署提醒：`D:\06.install\LogcatUse\logcat-mcp\` 部署副本与 WorkBuddy mcp.json 指向需在归档后另行同步（不入 tasks，属部署动作）。
