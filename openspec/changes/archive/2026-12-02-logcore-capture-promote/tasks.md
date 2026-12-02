# Tasks

> 实施标识：分支 `wt/logcore-capture-promote`，worktree 路径以 `git worktree list` 定位（禁止写入本机绝对路径）。合入目标分支：`master`。
>
> 前置依赖：采集源读面（`logcore/capture-read`，已在 master）提供 `Running / Stopping / Stopped` 的行数与取页；正常排空末尾完成 `finish_pending + freeze + publish`。

## 1. 准备

- [x] 1.1 创建 worktree 与分支 `wt/logcore-capture-promote`（`git worktree add` 需当轮授权），验证 `git worktree list` 可见该分支与目录

## 2. 状态机与提升入口

- [x] 2.1 先写失败用例：`Promote` 仅 `Stopped` 放行，`Committing / Failed` 按 D23 返回（`Failed → 3`），其余 `5`，`Closed → 4`、`Poisoned → 20`（`state.rs` 测试先红）
- [x] 2.2 `state.rs` 增 `Op::Promote`：`name()` 返回 `"promote"`；`check` 增 `(Promote, Stopped) => Ok`、`(Promote, Failed) => FAILED`、其余落 `INVALID_STATE`（`Closed` / `Poisoned` 走既有通用臂）
- [x] 2.3 D23 逐格表增 `Promote` 行 `[5,5,5,5,5,None,3,4,20]`，验证 `state_matrix_matches_d23` 通过

## 3. 结算槽与提升实现

- [x] 3.1 复用既有 `Indexer::into_payload`（内部即 `Store::into_parts`）结算，无需新增转发；验证文件装载与提升共用同一结算原语（单测：提升后页与崩溃摘要与采集读面一致）
- [x] 3.2 `Shared` 增结算槽 `Mutex<Option<Indexer>>`；`consume` 正常排空分支末尾在 `finish_pending + freeze + publish` 后将 `Indexer` 移入结算槽（失败 / 丢弃分支不写），验证既有采集读面用例仍绿
- [x] 3.3 实现 `SourceHandle::promote()`：`lifecycle` 锁内先查 `shared.cancelled`（已置位返回 `CLOSED`，覆盖关闭竞态）→ `check(Op::Promote)` → 取结算槽 → `into_parts` → 设 `payload`、`source_file = capture_file.clone()`、`request.path = Some(capture_path)`（查询/取页的显示与错误路径来源）→ `set_state(Loaded)` → 清空实时段（`live.publish(空)`）；描述符路由与装载模式字段保持不变；槽已空 / 非采集源返回 `INVALID_STATE`
- [x] 3.4 提升后读面用例：行数与提升前一致、取页原文 / 列值 / 行号稳定、查询可用、标记初始为空、描述符路由与装载模式不变、再次提升返回非法状态、关闭竞态返回已关闭、`close` 后临时文件被删（`InTempFileDeleted`）

## 4. FFI 与 C# 绑定

- [x] 4.1 `crates/cabi` 增 `logcore_promote(handle) -> i32`，空句柄 / 错误码透传同 `logcore_stop`，验证 cabi 用例
- [x] 4.2 `LogcoreNative` 增 `LogcorePromote` 声明（绑定 `logcore_promote`）与托管包装 `Promote()`（错误码走既有 `LogcoreException`），验证 C# 绑定构造用例通过

## 5. 集成与文档

- [x] 5.1 core 全量测试通过（口径见 `docs/TESTING.md`），`bash scripts/run-tests-en-us.sh` 全绿
- [x] 5.2 `openspec validate logcore-capture-promote --strict` 通过
- [x] 5.3 按测试数字联动更新 `docs/TESTING.md`（用例数与覆盖说明），两份 README 徽章如有联动一并更新

## 6. 合入

- [x] 6.1 将 `wt/logcore-capture-promote` 合入 `master`，合入后主仓全量测试无新增失败

## Workflow follow-up

- 本 change 合入后，另行 `opsx:update` 修订 `next-adb-capture` 的 5.1 / 5.2 / 5.3，把「后台复制到临时目录 → 打开副本」改为原位提升。
- 由用户完成验收，验收通过后再指示归档。
- 归档时同步清除该 change 的 worktree。
