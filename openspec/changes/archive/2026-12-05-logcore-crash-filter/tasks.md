# Tasks

> 实施标识：worktree 分支 `wt/logcore-crash-filter`，路径以 `git worktree list` 定位（禁写本机绝对路径）。
> 范围硬约束：不改 C ABI 导出面、不改页布局与错误码、不改 `next` 与旧 WinForms UI、不动 `crates/` 之外的 Rust 构建配置。
> 测试口径见 `docs/TESTING.md`；涉及过滤扫描的任务必须附用例名，且用例必须在「有崩溃类别 / 无崩溃类别 / 空集合」三种输入下各断言一次。

## 1. 实施准备

- [x] 1.1 在独立 worktree 中实施，分支 `wt/logcore-crash-filter`（`git worktree add` 需当轮授权）；先跑一次基线：`cargo test -p logcore_core` 与 `Next.Tests` 全量，记录用例数与既有失败
- [x] 1.2 复核边界：确认 `FilterExpr` 的 serde 为 `deny_unknown_fields`，新增字段必须显式声明；确认 `open_live_query` 的 `markedOnly` 拒绝位置与错误键风格（`CoreError::invalid_arg`）

## 2. 条件模型与校验

- [x] 2.1 `FilterExpr` 新增 `crashKinds: Option<Vec<i32>>`；`validate` 拒绝不在 `0..=3` 的取值（键 `crashKinds`）；`normalized_is_empty` 把空集合视为未启用；`compile` 生成 `[bool; 4]`（四类全选不折叠）；`is_identity` 增加崩溃条件不存在
  - 用例：`filter_expr_parses_crash_condition`、`filter_expr_crash_out_of_range_rejected`、`filter_expr_empty_crash_disabled`、`filter_expr_all_crash_kinds_not_identity`
- [x] 2.2 全量扫描接入：`scan_inner` 从 `payload.crashes` 一次性构建所选类别的命中行集合，经 `precheck` 做成员判定（与标记条件的冻结模式一致）
  - 用例：`crash_filter_only_selected_kind`、`crash_filter_multiple_kinds`、`crash_filter_all_kinds_only_crash_rows`、`crash_filter_and_with_pid`、`crash_filter_empty_set_identity`、`crash_filter_no_crash_rows_empty`
- [x] 2.3 分块与编码路径回归：同一份含崩溃头的文档在分块扫描（`scan_with_chunk`）与 GBK 归一后，崩溃条件结论与整份扫描一致
  - 用例：`crash_filter_matches_across_chunks`、`crash_filter_gbk_normalized_rows`
- [x] 2.4 查询级集成：经 `query::open` 的公开路径验证文件源命中，以及采集停止并原位提升后仍可用崩溃条件（提升产物含崩溃表）
  - 用例：`query_crash_condition_hits`、`query_crash_condition_after_promote`

## 3. 采集源拒绝

- [x] 3.1 `open_live_query` 在 `markedOnly` 拒绝之后，对非空 `crashKinds` 返回参数错误并指明 `crashKinds`，不产生查询；空集合等同未启用、不拒绝
  - 用例：`live_filter_rejects_crash_condition`、`live_filter_empty_crash_absent`

## 4. MCP 对外描述同步

- [x] 4.1 `mcp/src/tools/search.ts` 与 `mcp/src/tools/export.ts` 的过滤条件说明补崩溃条件（`crashKinds`，取值 `0`–`3`、只对已打开文件文档可用）；同步 `hasValidCondition` 注释里的数组列清单，不新增工具参数、不改透传逻辑
- [x] 4.2 描述断言测试同步：在 `mcp/test/marks.test.ts` 的 search 描述断言补「过滤条件含崩溃类别」；`export` 目前没有描述断言，在 `mcp/test/export.test.ts` 新增一条，防止描述与行为漂移
- [x] 4.3 能力端到端：沿用 `mcp/test/log-access.test.ts` 的 `dllGate` 门控，用含 Java 崩溃头的临时文档断言 `search` 带 `{"crashKinds":[0]}` 的命中口径
  - 用例：`e2e_crash_kinds_search_count`、`e2e_crash_kinds_search_only_head_rows`

## 5. 验证与收口

- [x] 5.1 跑 `cargo test -p logcore_core` 全量；跑 `Next.Tests` 与主仓全量测试，确认相对 1.1 基线无新增失败；在本机按 CI 口径补跑 `bash scripts/run-tests-en-us.sh`
  - 已实测：Rust `cargo test --workspace -- --test-threads=1` **789/789**、MCP `npm test` **180/180**、主仓 en-US **932/932**、Next.Tests **410/410**（均含本 change 新增用例，无跳过）
- [x] 5.2 依测试数字变化同批更新 `docs/TESTING.md`（用例数与覆盖率口径）
- [x] 5.3 运行 `openspec validate logcore-crash-filter --strict`，验证通过
- [x] 5.4 将 `wt/logcore-crash-filter` 合入目标分支 `master`

## Workflow follow-up

- 用户明确指示「可以归档」后执行 `openspec archive logcore-crash-filter`，两个 delta 并入对应主规范，并同批清除该 change 的 worktree。
- 在途 change `mcp-crash-stats` 的「非目标 / 已知代价」写着「引擎 filter 无 crash 列、无法下推崩溃过滤」，本 change 落地后该表述过期；需在该 change 的 update 中修订措辞（不在本 change 内修改其产物）。
- 采集源崩溃条件（延迟判定与回补）另立议题，本 change 不做。
