# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/rust-core-marks`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支
- [x] 1.2 复核 design 与 specs delta 一致：D1–D10 无「待拍」标记，`logcore/marks` 与 `filter` / `paging` / `query` delta 无冲突；验证：通读 `design.md` 与四个 spec，确认无未决项

## 2. core 标记集合

- [x] 2.1 新增 `marks.rs`：`Marks` 内部 `Mutex<BTreeSet<u32>>`，提供 `mark` / `unmark` / `clear` / `count` / `next` / `prev` / `snapshot_rows` / `snapshot_all` / `bits`；`mark`/`unmark` 幂等，`next`/`prev` 严格排他且锚点宽松；验证：新增 `marks_mark_unmark_idempotent`、`marks_clear`、`marks_count`、`marks_next_prev_strict`、`marks_next_prev_lenient_anchor`、`marks_snapshot_rows`、`marks_bits_short_tail`
- [x] 2.2 状态矩阵增加 `Mark` / `Unmark` / `ClearMarks` / `NextMark` / `PrevMark` / `MarkCount` / `MarkBits` 七个 Op，仅 Loaded 放行，Closed → `CLOSED`，其余 → `INVALID_STATE`；验证：状态矩阵逐格测试新增 7 行且全格通过（`state_matrix_marks`）
- [x] 2.3 源句柄持有 `Arc<Marks>` 并实现 7 个标记方法：状态门禁先于参数校验；`mark`/`unmark` 的 cabi 行号用 `u32`，`row >= row_count` 返回 `INVALID_ARG("row")`；`mark_bits` 单次上限 `MAX_PAGE_ROWS = 4096`，参数校验与 `written` 口径按 design D6；不同源集合互不共享；源关闭后标记操作返回 `CLOSED`；验证：`mark_requires_loaded`、`mark_state_beats_arg_error`、`mark_ops_closed`、`mark_row_out_of_range`、`marks_isolated_per_source`、`mark_bits_argument_errors`

## 3. 页、查询与过滤

- [x] 3.1 页行携带标记位：`PageRow` 增加 `marked`，`encode_page` 写 flags bit 1（与崩溃位可同时置位），布局与版本不变；取页在标记锁内一次取本页快照（时点 = 页装配开始），释放后再回读原文与编码；验证：`page_flags_mark_bit`、`page_flags_crash_and_mark`、`page_flags_no_mark_unchanged`、`page_empty_header_unchanged`
- [x] 3.2 源分页与查询分页共用新装配路径：`read_page_bytes` 接收 `&Marks`；`QueryHandle` 持有 `Arc<Marks>`，查询页标记位为页装配开始时的实时状态；源关闭后查询页标记冻结为最后状态；验证：`query_page_marks_live`、`query_page_marks_frozen_after_source_close`、`query_page_content_isomorphic`
- [x] 3.3 过滤新增 `markedOnly`：`FilterExpr` 增加可选布尔字段（camelCase、`deny_unknown_fields`），`Some(false)` 编译期归一为未启用；`CompiledFilter` 增加 `marked_only` 并同步 `is_identity`；`filter::scan` 接收 `Option<&Marks>`，启用时在扫描开始克隆 `HashSet<u32>` 快照，扫描只读快照；空集合得空结果；验证：`marked_only_absent_and_false_equivalent`、`marked_only_true_filters`、`marked_only_combines_with_other_conditions`、`marked_only_membership_frozen`、`marked_only_empty_set`、`marked_only_non_bool_rejected`

## 4. cabi 与 C# 绑定

- [x] 4.1 cabi 新增 7 个导出：`logcore_mark`、`logcore_unmark`、`logcore_clear_marks`、`logcore_mark_count`、`logcore_next_mark`、`logcore_prev_mark`、`logcore_mark_bits`；`mark_bits` 用调用方缓冲、单次上限 4096，`out`/`written` 空指针、`start`/`count` 越界与容量不足（`cap`）按 design D6 返回 `INVALID_ARG` 并清空 `written`；验证：导出层单测覆盖成功、`CLOSED`、`INVALID_STATE`、越界、空指针、容量不足与 `count == 0`
- [x] 4.2 C# 绑定：`LogcoreLibrary` 增加 7 个委托；`LogcoreSource` 增加 `Mark`/`Unmark`/`ClearMarks`/`MarkCount`/`TryNextMark`/`TryPrevMark`/`GetMarkBits`，标记方法不进 `_gate`，并在注释中写明与 `Dispose`/`Free` 同线程串行；`GetMarkBits` 以 `destination.Length` 同时作为 `count` 与 `cap`，内部经 `ArrayPool` 缓冲 + `GCHandle` 固定后把结果拷回 Span（不改 csproj、不引 unsafe，任意 Span 可传）；`LogcorePageRow` 增加 `IsMarked`（flags bit 1）；验证：`LogcoreInteropTests.MarkRoundTrip`、`TryNextPrevMarkReturnsFalseAtEnds`、`MarkBitsWritesRequestedRange`、`MarkBitsAcceptsStackSpan`、`MarkBitsEmptyDestinationReturnsZero`、`PageDecoderReadsMarkFlag`、`MarkCallsDoNotBlockPageGate`（并发冒烟，断言不死锁）

## 5. 集成验证与合入

- [x] 5.1 Rust 全量：`cargo build` + `cargo test` 相对基线 490 条无新增失败；新增用例数同步 `docs/TESTING.md`；验证：构建与测试输出全绿，文档数字与实测一致
- [x] 5.2 C# 全量：`dotnet test` 与 `bash scripts/run-tests-en-us.sh` 双语各跑一遍，相对基线 923 条无新增失败；README 测试数字如变化同批更新；验证：两次输出全绿，文档数字与实测一致
- [ ] 5.3 wt 合入目标分支：把 `wt/rust-core-marks` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交

## Workflow follow-up

- 用户验收通过并明确指示归档后，执行 `openspec archive rust-core-marks`，同批清除该 change 的 worktree。
