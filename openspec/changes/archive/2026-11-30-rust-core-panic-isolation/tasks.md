# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/rust-core-panic-isolation`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支、主工作树 `git status` 保持干净
- [x] 1.2 复核评审结论与本文一致（design Q1 取甲：只作废装载/消化线程；D2 码值 19/20；D1 九态矩阵）；验证：`openspec validate rust-core-panic-isolation --strict` 为 0 告警，design 无未拍项

## 2. 错误码 19/20（red-first）

- [x] 2.1 `crates/core/src/error.rs` 新增 `PANIC = 19`、`HANDLE_INVALID = 20`、`code_name` 分支、`param_keys` 均为 `[]`；先改既有断言使实现前必红：`error_code_table_values_are_stable` 中 `code_name(19) == "UNKNOWN"` 改为 `"PANIC"`、补 `code_name(20) == "HANDLE_INVALID"`、段注释改为 10–20，`error_params_schema_is_stable` 补两条 `[]`；验证：先红后绿，`cargo test -p logcore_core --lib error::` 通过

## 3. 状态机与操作矩阵（red-first）

- [x] 3.1 `crates/core/src/state.rs` 增 `State::Poisoned`，矩阵按 D1 落地：`Close` 任意态、`PollEvents` 作废态放行、`FreeHandle` 仅 `Closed`、其余作废态返回 `HANDLE_INVALID`；验证：`STATES` 扩为九项、`state_matrix_matches_d23` 扩九列（作废列逐格写死），加枚举后穷尽 match 编译必红再补齐
- [x] 3.2 作废态读面口径在 core 方法层生效（`row_count` / `page` / `open_query` / 七种标记 / 描述 / 进度 / 推入 / 停止 / 取消 / commit 均经矩阵拒绝）；验证：`poisoned_handle_rejects_read_and_mutation_ops`（逐操作断言码 20，状态不变）

## 4. 关键线程 panic 隔离

- [x] 4.1 装载线程与采集消化线程各包 `catch_unwind`：捕获后仅当状态属于关键运行态（装载中 / 采集中 / 排空中）才 CAS 转入作废、推 `Event::Error(PANIC)`、先状态后事件再唤醒 `consumer_finished`；装载路径在恢复中做 best-effort 资源清理；`cfg(test)` 注入开关 `panic_in_loader` / `panic_in_consume` 照 `fail_writes` 先例；验证：`panic_in_loader_poisons_and_reports_panic`、`panic_in_consumer_poisons_and_stop_returns_handle_invalid`
- [x] 4.2 单一终态与等待者不阻塞：`poison_emits_single_terminal_event`（双线程注入也只一条 `error`）、`close_on_poisoned_does_not_hang`
- [x] 4.3 `wait_stop` 传播任意非 `OK` 码（不再把 20 吞成成功）；`stop` 收尾 match 补作废分支返回 20 且不发 `stopped`；`current_state_error` 补作废分支；验证：`panic_in_consumer_poisons_and_stop_returns_handle_invalid` 断言停止码与事件序列
- [x] 4.4 join 兜底：`close` / `cancel` / `Drop` 不再 `let _ = join.join()`，`Err` 时补一次幂等作废判定（不重复事件）；验证：既有 close/cancel/Drop 用例不回归，走查三条路径均检查 join 结果

## 5. 恢复路径的中毒容忍

- [x] 5.1 `crates/core/src/events.rs` 的 `push` / `drain_all` / `clear` / `len` 改用中毒容忍取锁（`PoisonError::into_inner`）；验证：`event_queue_accepts_after_mutex_poisoned`（另一线程持锁 panic 后仍可 push/drain）
- [x] 5.2 `close` / `cancel` / `Drop` / `cleanup_resources` 触及的锁（`inner`、标记写线程信号与其句柄槽位）改中毒容忍取锁；panic 恢复中的清理再包一层 `catch_unwind`，主资源先释放、缓存注销等 best-effort；验证：`close_on_poisoned_does_not_hang` 通过，既有资源清理用例不回归

## 6. 非关键写线程 fail-soft

- [x] 6.1 sidecar 落盘线程与标记写线程各包 `catch_unwind`；panic 只结束该线程，不改句柄状态、不发 panic 终态事件；`cfg(test)` 注入开关 `panic_in_pending_save` / `panic_in_marks_writer`；验证：`sidecar_write_panic_keeps_handle_loaded`、`marks_writer_panic_keeps_handle_loaded`（句柄保持已装载，读取/标记正常，无 19 事件）

## 7. 宿主码表同步

- [x] 7.1 `logcat-viewer/Services/Logcore/LogcoreContracts.cs` 与 `logcat-next/Next.Interop/LogcoreErrorCodes.cs` 各加 `Panic = 19`、`HandleInvalid = 20` 与码名映射；`tests/logcat.Tests/LogcoreBindingTests.cs` 的 `Code_names_match_d15_table` 对称扩两条断言；验证：`dotnet test --filter Code_names_match_d15_table` 通过（`TEMP`/`TMP` 指到工作区内）
- [x] 7.2 `mcp/src/logcore/codes.ts` 加 `Panic: 19`、`HandleInvalid: 20`，`engineCodeName` 覆盖新码，`mapEngineError` 将两者与既有句柄类码同归 `TOOL_ENGINE_HANDLE_INVALID`；验证：`mcp/test/logcore-error-map.test.ts` 补两条映射用例，`npm test` 契约口径通过
- [x] 7.3 cabi 走查零改动：确认 `crates/cabi` 不硬编码码表、六处前置 `state::check` 自动继承新列；验证：`cargo test -p logcore_cabi` 全过，无新断言因 19/20 必红（若发现硬编码则同批对齐并说明）

## 8. 全量验证与文档联动

- [x] 8.1 Rust 全量串行口径 `cargo test --workspace -- --test-threads=1`；验证：基线 650（core 606 + cabi 44）无新增失败，报告串行口径 N 条与新增明细；并行口径不可用于判定（既有 `proxy` / `source` 全局登记争用）
- [x] 8.2 C# / Next / MCP 全量：`dotnet test` 基线 C# 931、Next 264；MCP 基线 125（契约口径）；验证：均无新增失败，报告口径数字
- [x] 8.3 `docs/TESTING.md` 按实测更新 Rust 与 MCP 用例数（C# 用例数不变，仅断言扩充）；README×2 不改（只挂 C# 口径）
- [x] 8.4 `openspec validate rust-core-panic-isolation --strict` 复跑 0 告警；验证：与 1.2 一致

## 9. 收口

- [x] 9.1 wt 合入目标分支：`git merge wt/rust-core-panic-isolation` 合入 **`master`**；验证：`git log master` 出现该合并、`git status` 干净；worktree 清除随归档执行（本任务只记合入完成）
- [x] 9.2 交付验收材料（本卡无 UI 面，不做 GUI 手测）：汇总 8.1/8.2 口径数字与新增用例清单，交用户验收；验证：AI 不自行判定「验收通过」，等用户明示

## Workflow follow-up

- 本 change 目录为未跟踪文件，需用户当轮授权后才 `git add` + commit；归档那批默认要求已在 `master` 上。
- 用户明确「验收通过」后追问是否归档；仅在用户明示「可以归档 rust-core-panic-isolation」时执行 `openspec archive`。
- 归档同批：`git worktree remove` 清除 `wt/rust-core-panic-isolation`（本卡无关联探索笔记，不移动 notes）。
- 归档门禁：9.1 已关闭且 `wt/rust-core-panic-isolation` 已合入 `master`；tasks 存在未关闭项时不得归档。
- 与在途 change 的顺序：本卡先归档后，`next-adb-capture` 的 `logcore/paging` delta 在 apply 前须并入作废口径（design 风险项）；若顺序颠倒，本卡 delta 需按其新文本重写该条。
- 本 change 不含发版动作（版本号 5 处同步与打 tag 需另行当轮授权）。
