# Design

## Context

动机见 proposal.md — Why。现状事实（以 `crates/core/src` 为准，行号仅当前锚点）：

- 事件队列 `EventQueue`（互斥保护，`push` / `drain_all` / `clear`）；`poll_events()` 先 `state::check(PollEvents)` 再 `drain_all()`。
- 终态迁移位点（`source.rs`）：
  - 失败五处：`commit` 的暂存预留失败（~1111）、采集临时文件建失败（~1201）、`promote` 行数超限（~1326）、装载线程 `Err(e)`（~2098）、消化线程落盘失败（~3638）——都是「先 `state.store(Failed)` 后 `events.push(Error)`」。
  - 装载完成：`state.store(Loaded)` 后 `push(Done)`（~2087）。
  - 停止完成：`set_state(Stopped)` 后 `push(Stopped)`（~1282）。
  - 作废：`poison_if_active`（~776）先 `Atomic CAS` 到 `Poisoned`（仅从 `Committing | Running | Stopping`），胜者再 `push(Error(PANIC))`。
  - 关闭（`Closed`）不发终态事件，且 `poll_events` 在 `Closed` 上返回 `CLOSED`，不在本契约范围。
  - `promote`（采集→文件源）`set_state(Loaded)` 不发终态事件：同步转换，规范未定义其终态事件口径，保持现状。
- `state` 为 `AtomicU8`（SeqCst 存取）；观察者两条路——宿主 `state()` 轮询与 `stop()` 入口 `state::check(Stop)` 在 `Failed` 上同步返回 `FAILED`——都能落在「存态→入队」两条语句之间，随后 `poll_events()` 取到空。
- 测试支持现例：`Shared` 上有注入位（`fail_writes`、`slow_consume` 等）与闸门现例 `finalize_gate` / `loader_gate`（互斥 + 条件变量）。

## Goals / Non-Goals

**Goals:**

- 任一终态迁移后，观察者一看到终态，紧接的第一次轮询就带该终态的终态事件，无需重试。
- 保持「同一源至多一个终态事件」的排它性。

**Non-Goals:**

- 不改关闭清空事件语义与 `Closed` 上的返回码。
- 不改 `promote` 行为（不发 `Done`）。
- 不给轮询加阻塞等待或补发机制（轮询保持非阻塞、消费型清空）。

## Decisions

### D1：所有终态位点改「事件入队先于终态状态存储」

- 写方顺序统一为：`events.push(终态事件)` → `state.store(终态, SeqCst)`。正确性靠 SeqCst 全序：读方 `load` 到终态即处于全序后于该 `store` 的位置，其后的 `drain_all()` 必看到此前已完成的入队。
- 位点：失败五处（1111 / 1201 / 1326 / 2098 / 3638）、装载完成（2087）、停止完成（1282）、作废（776）。
- 备选：
  - 断言侧加轮询重试：只遮住用例抖动，缺陷仍在，弃。
  - `poll_events` 遇终态未入队则自旋等待：破坏轮询非阻塞契约，且需额外的「是否已入队」原子，弃。

### D2：作废路径经共享终态门锁定胜者，终态写统一走一个汇口

- 原因：作废靠 `CAS` 判胜者；按 D1 把入队挪到存态之前后，胜者不再由 `CAS` 确定，可能与其他终态写者并存两条终态事件。故引入一个 `Mutex<()>` 终态门锁（`terminal_gate`）：作废在锁内读状态、不在 `Committing | Running | Stopping` 即返回 false，否则 `push(PANIC)` → `store(Poisoned)`；其余终态（单写者）经同一汇口辅助（如 `emit_terminal(shared, 终态, 事件)`：取门锁 → `push` → `store`），使排它性与「先事件后状态」在一个汇口上同时成立。
- 锁内取互斥沿 `tolerant_lock` 现例（作废路径不得因中毒互斥二次 panic）；临界区仅入队与一次原子存储。
- 备选：
  - 保留 `CAS` 不动、只改其他位点：作废仍留同型窗口（panic 类用例同理可抖，只是尚未被抓到），弃。
  - 新增瞬态（如 `Poisoning`）再转 `Poisoned`：要动状态枚举、`状态 × 操作` 矩阵全格与对外状态集合，波及面大，弃。
- 边界：非终态迁移（`Stopping`、`Loaded` 的前序、`Closed`）不进汇口；关闭/取消覆写 `Poisoned` 与清空事件维持现状。

### D3：确定性顺序回归用测试闸门（沿 `finalize_gate` 现例）

- 在 `test-support` 注入面加一个闸门（互斥 + 条件变量 + 设值入口），挂在 D2 的终态汇口辅助内：`events.push` 之后、`state.store` 之前（汇口门锁持有期间静候，测试放行后继续）；闸门缺省不拦，仅设值后生效。
- 用例流程：置 `fail_writes` 与闸门 → 推入触发落盘失败 → 等终态事件出现（轮询可见，此刻状态尚未 `Failed`）→ 断言此刻 `state()` 未到终态 → 放行 → 断言状态到 `Failed` → 再轮询无第二个终态事件。这条形成「状态可见即事件已可轮询」的直接见证。
- 既有两条 disk-failure 用例与 panic 用例不改断言；修后以压测循环（多轮）确认稳绿。

## Risks / Trade-offs

- 「事件先于状态」引入反向窗口：短暂期内事件已可取而句柄状态仍为活动态。→ 窗口仅一条存储语句；规范不承诺「事件先于状态」，只承诺「终态可见即终态事件已可轮询」；队列消费型清空保证事件不重发。
- 门锁中毒/重入风险。→ 锁内只做入队与存储、不留回调；入口用 `tolerant_lock`。
- `promote` 的 `Loaded` 不发 `Done` 维持现状。→ 若后续要给 `promote` 定终态事件口径，另开 change。
- 作废由 `CAS` 改门锁判定，活动态判定集合不变（`Committing | Running | Stopping`）。

## Migration Plan

无数据迁移；纯内部时序调整。随下一次预发布包重编 `logcore.dll` 生效，无回滚特设。

## Open Questions

无。
