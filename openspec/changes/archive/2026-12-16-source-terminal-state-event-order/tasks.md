# Tasks

## 1. 终态顺序契约落地

- [x] 1.1 在独立 git worktree 中实施：分支 `wt/source-terminal-state-event-order`（worktree 目录以 `git worktree list` 定位），目标分支 `master`。验证：`git worktree list` 可见该 wt 且分支名一致，主工作树保持干净。
- [x] 1.2 在 `crates/core/src/source.rs` 引入共享终态门锁与终态汇口：`Shared` 增 `terminal_gate: Mutex<()>`；新增辅助（取门锁沿 `tolerant_lock` 现例 → `events.push` → `state.store(终态, SeqCst)`）。验证：`cargo build` 通过。
- [x] 1.3 改序：五处失败终态位点（commit 三处 ~1111 / ~1201 / ~1326、装载线程 Err ~2098、消化落盘失败 ~3638）改为先入队 `Error` 后存 `Failed`；装载完成（~2087）先 `push(Done)` 后存 `Loaded`；停止完成（~1282）先 `push(Stopped)` 后存 `Stopped`。验证：`cargo test -p logcore_core --lib -- disk_failure --test-threads=1` 全绿（用例 `disk_failure_clears_queue_and_keeps_committed_rows`、`disk_failure_during_drain_is_terminal_error`）。
- [x] 1.4 作废改走门锁：`poison_if_active` 在门锁内读状态（不在 `Committing | Running | Stopping` 即返回 false），`push(Error(PANIC))` 后存 `Poisoned`，去掉原 CAS。验证：`cargo test -p logcore_core --lib -- poison --test-threads=1` 全绿（覆盖 `panic_in_loader_poisons_and_reports_panic`、`panic_in_consumer_poisons_and_stop_returns_handle_invalid`、`poison_emits_single_terminal_event`、`poisoned_handle_allows_poll_and_close`、`poisoned_handle_rejects_read_and_mutation_ops`、`close_on_poisoned_does_not_hang`）。

## 2. 确定性顺序回归与压测

- [x] 2.1 在 `test-support` 注入面加终态闸门（互斥 + 条件变量 + 句柄设值入口，沿 `finalize_gate` 现例），挂在终态汇口辅助内：`events.push` 之后、`state.store` 之前（经消化落盘失败路径触发）。验证：`cargo build` 通过，既有用例不受闸门缺省值影响（`cargo test -p logcore_core --lib -- disk_failure --test-threads=1` 仍绿）。
- [x] 2.2 新增顺序见证用例 `disk_failure_event_precedes_terminal_state`（`crates/core/src/source_tests.rs`）：置 `fail_writes` 与闸门 → 推入触发落盘失败 → 闸门拦住时轮询已见 `Error` 且 `state()` 仍非 `Failed` → 放行 → 状态到 `Failed`、再轮询无第二个终态事件。验证：该用例通过。
- [x] 2.3 压测：`cargo test -p logcore_core --lib -- disk_failure --test-threads=1` 与 `cargo test -p logcore_core --lib -- poison --test-threads=1`（后者覆盖 panic/作废一族）各连跑 ≥30 轮无挂无抖，记录轮次与结果。

## 3. 合入与收口

- [x] 3.1 `wt/source-terminal-state-event-order` 合入目标分支 `master`（归档前置条件；合入前本机普通终端 `bash scripts/ci-check.sh` 四面全绿，且 `cargo test --workspace -- --test-threads=1` 全绿）。

## Workflow follow-up

- 用户明确指示归档后执行 `openspec archive source-terminal-state-event-order`，同批以 `git worktree remove` 清除该 change 的 worktree。
