# Tasks

> 实施标识：分支 `wt/logcore-aggregate`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 范围硬约束：只改 `crates/core` 与 `crates/cabi`；**不改 `mcp/`、不改 next、不夹带在途 change `mcp-crash-stats` 的实现改动**。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/logcore-aggregate`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`cargo build` + Rust UT 全量通过并记录口径数字（参照 `docs/TESTING.md` 基线）；确认 `mcp/` 与 next 工作区无改动

## 2. core 聚合逻辑（design D3 / D4 / D5 / D6）

- [x] 2.1 新增四维分布计数：在查询结果集上按级别 / 标签 / 进程标识 / 分钟内做计数，返回取值 + 计数项、截断前去重有效项数与截断标记；缺失元数据独立成项并置于末尾；验证用例 `aggregate_level_distribution`、`aggregate_level_unknown_bucket`、`aggregate_pid_unknown_bucket`、`aggregate_tag_missing_bucket`、`aggregate_minute_unknown_bucket`、`aggregate_minute_is_hour_minute`、`aggregate_invalid_dimension_rejected`
- [x] 2.2 排序与截断：有效项按计数降序、取值升序（文本按 UTF-8 字节序）；Top N 缺省 / 0 表示全部、负值拒绝；超限置截断标记，缺失项不受 Top N 限制；无缺失行时不输出缺失项；验证用例 `aggregate_topn_truncated`、`aggregate_tie_order_stable`、`aggregate_missing_item_not_truncated`、`aggregate_missing_item_absent_when_none`、`aggregate_topn_negative_rejected`、`aggregate_tag_order_stable`
- [x] 2.3 计数不变量：同一维度各计数之和等于结果集行数；空结果集返回空项集且不报错；验证用例 `aggregate_counts_sum_to_result_rows`、`aggregate_empty_result_set`

## 3. core 崩溃清单（design D7）

- [x] 3.1 结果集内崩溃清单：遍历崩溃表，仅保留文档行属于结果集者，按文档行号升序输出文档行号 / 类别 / 异常类型 / 包名 / 进程号 / 线程号；异常、包名、进程号与线程号允许为空；集合外类别编码原样返回；验证用例 `crashes_only_within_result_set`、`crashes_empty_fields_allowed`、`crashes_ordered_by_doc_row`、`crashes_unknown_kind_passthrough`
- [x] 3.2 类别筛选与条数上限：类别集合与 `logcore/paging` 当前编码集合一致（0–3），越界按参数错误拒绝；空集合视为不筛；条数上限缺省 / 0 表示全部、负值拒绝；截断时置截断标记，崩溃总数取类别筛选后、截断前实际数；验证用例 `crashes_kind_filter`、`crashes_kind_out_of_range_rejected`、`crashes_limit_truncated_total_kept`、`crashes_limit_zero_all`、`crashes_limit_negative_rejected`、`crashes_total_after_kind_filter`

## 4. C ABI 导出（design D8 / D10）

- [x] 4.1 新增导出 `logcore_query_aggregate(query, request_json, out_json)` 与 `logcore_query_crashes(query, request_json, out_json)`：JSON 入参 / 出参、调用前清空 `out_json`、`logcore_free_string` 释放；错误走既有错误码通道；验证：端点测试覆盖正常、参数错误、空结果、JSON 字段名与缺失值表示
- [x] 4.2 确认新增为增量符号：既有导出签名与行为不变；空查询句柄与采集查询句柄均返回参数错误、不产出部分结果；导出注释写明串行调用口径；验证：既有 C ABI 端点测试全绿

## 5. 规范与文档

- [x] 5.1 核对 `openspec/specs/logcore/aggregation`（归档时由 delta 生成本条辅助核对，不在本任务手写主规范）；确认 delta 中分钟口径为「小时内分钟 0–59」
- [x] 5.2 核对 README 是否逐条列举引擎原语（当前未列举，记录「无需改动」）；补齐新增导出与相关字段注释；同步确认未夹带 `mcp-crash-stats` 的实现改动

## 6. 回归与收口

- [x] 6.1 `cargo build` + Rust UT 全量通过并报告口径数字（相对基线无新增失败）；确认 `git status` 显示 `mcp/` 与 next 无改动
- [x] 6.2 wt 合入目标分支：`git merge wt/logcore-aggregate` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`）；验证：master 上测试通过、合入提交在位

## Workflow follow-up

- 本 change 只出引擎原语。MCP `crashes` / `summarize` 与 next 崩溃面板接入时另立 change：需先落地可选符号策略（R18），并同步各自的对外描述与描述断言；届时本能力契约不变，仅实现替换或新增绑定。
- 在途 change `mcp-crash-stats` 的分钟口径误述（「当日分钟」）已通过一次独立 update 修正为小时内分钟；本 change 的实施范围仍不涉及它。
