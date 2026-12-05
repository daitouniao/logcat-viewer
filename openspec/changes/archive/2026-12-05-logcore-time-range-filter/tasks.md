# Tasks

> 实施标识：分支 `wt/logcore-time-range-filter`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 范围硬约束：v1 只覆盖已装载文件源查询；**不改 `.lcs` 侧车格式、不改 `mcp/` 与 next、不实现采集查询时间区间**。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/logcore-time-range-filter`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`cargo build` + Rust UT 全量通过并记录口径数字（参照 `docs/TESTING.md` 基线）；确认 `mcp/` 与 next 工作区无改动

## 2. 条件模型与校验（design D1 / D7）

- [x] 2.1 过滤条件模型新增 `timeRange` 字段（`from` / `to` 可选字符串）：端点按 `MM-DD HH:MM:SS` 解析并编码为可比较值；`timeRange` 为 `null` / 缺省视同未启用，两端皆缺按参数错误拒绝；对象内额外字段（含 `exclude`）按未知字段拒绝；验证用例 `time_range_filter_parse_bounds`、`time_range_filter_unknown_field_rejected`、`time_range_filter_exclude_rejected`
- [x] 2.2 校验：端点格式非法（一位数、带年、带小数秒、首尾空白、字段越界）、起点晚于终点（含跨年形态）、无任何端点均按参数错误拒绝并标明无效项，不产出结果集；验证用例 `time_range_filter_malformed_rejected`、`time_range_filter_from_after_to_rejected`、`time_range_filter_cross_year_rejected`、`time_range_filter_no_bounds_rejected`
- [x] 2.3 条件组合：时间区间与其他类别按「全部满足」组合；验证用例 `time_range_filter_and_metadata_condition`

## 3. 时间列派生与扫描（design D2 / D3 / D4 / D5 / D6 / D10）

- [x] 3.1 派生取值：扫描时对每行行首调用解析层时间戳区间识别，从区间取出月日时分秒并编码，每行只解析一次、不持久化缓存；验证用例 `time_range_derivation_values`、`time_range_filter_year_ignored`
- [x] 3.2 扫描判定：闭区间含端点（下界含、上界含）、相等端点、单边端点只约束一侧；小数秒忽略；无时间戳记录不命中；DLT 带年形态只取月日时分秒；行首回读失败按读取错误返回；验证用例 `time_range_filter_inclusive_bounds`、`time_range_filter_lower_only`、`time_range_filter_upper_only`、`time_range_filter_same_second_bound`、`time_range_filter_subsecond_ignored`、`time_range_filter_missing_timestamp_skipped`、`time_range_filter_dlt_year_ignored`、`time_range_filter_truncated_source_error`
- [x] 3.3 采集查询拒绝：采集源查询携带时间区间条件时按参数错误拒绝、不产生查询、源状态不变；验证用例 `time_range_filter_live_query_rejected`
- [x] 3.4 求值顺序与并行：时间区间判定放在元数据 precheck 之后、正文判定之前；并行门控的触发条件由「存在正文条件」扩展为「存在正文条件或时间区间条件」；验证用例 `time_range_filter_parallel_scan`

## 4. 规范与文档

- [x] 4.1 实现与 delta 对齐：`logcore/filter`（条件模型第九类、`timeRange` 形状与端点口径、区间与校验需求、拒绝条款更新、行首回读错误）、`logcore/live-filter`（开启回填拒绝时间区间、判定语义排除时间区间）；确认未改动 `.lcs` 侧车格式
- [x] 4.2 记录消费方窗口期：MCP 过滤 JSON 原样透传但有效条件判定不含 `timeRange`（仅含时间区间会被拒，与其他有效条件组合时透传生效），工具描述未覆盖；next 界面未暴露。本 change 不改消费方，须在报告中标明该窗口期并登记后续 change；如 README 涉时间过滤表述，同步核查并记录结论

## 5. 回归与收口

- [x] 5.1 `cargo build` + Rust UT 全量通过并报告口径数字（相对基线无新增失败）；确认 `git status` 显示 `mcp/` 与 next 无改动
- [x] 5.2 wt 合入目标分支：`git merge wt/logcore-time-range-filter` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`）；验证：master 上测试通过、合入提交在位

## Workflow follow-up

- 采集查询的时间区间支持需按行解析秒级时间并与实时追加协同，属独立 change；届时改 `logcore/live-filter` 与实现路径。
- 自然年 / 跨年 / 时区语义若确有需要，另立 change 定义带年端点与时区换算。
- MCP 与 next 接入时间区间时，须各自在过滤模式与描述中暴露该条件，并补描述断言，防止描述与引擎能力漂移。
