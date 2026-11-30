# Design

- 状态：已归档
- 日期：2026-11-30
- 关联提交：8db080b
- 验收结论：用户指示归档（2026-11-30）

## Context

现行事实（代码为据）：

- 同步边界：`crates/cabi/src/lib.rs` 每个导出经 `guard`（`catch_unwind`）把 panic 转 `INTERNAL`，覆盖 `extern "C"` 调用本身；`logcore_test_panic` 钉住该行为。
- 后台边界：`crates/core/src/source.rs` 的装载线程（`accept_file` 内 `thread::spawn` 调 `run_loader`）与采集消化线程（`spawn_consumer` → `consume`）没有 `catch_unwind`；`crates/core` 内唯一的后台捕获在 `export.rs` 的导出作业（自带终态，另有专门设计）。
- 收尾：`close` / `cancel` / `Drop` 对线程 join 结果一律 `let _ = join.join()`；`stop` 等待 `wait_consumer` 无超时。
- 状态：`state.rs` 为八态 × 19 操作的 D23 矩阵，`INVALID_STATE` / `CLOSED` 兜底；错误码表 `error.rs` 为状态类 0–7、失败类 10–18。
- 事件：`events.rs` 六型事件，`Event::Error` 为终态；事件队列 `EventQueue` 全部取锁 `.lock().unwrap()`。
- 码表镜像：C# 两处与 `mcp/src/logcore/codes.ts` 各存一份 0–18；MCP 已把 `INVALID_STATE` / `CLOSED` / `INTERNAL` 归为 `TOOL_ENGINE_HANDLE_INVALID`，但引擎侧没有专用于「不可恢复句柄」的码。

C4 原始定案（`openspec/notes/archive/2026-11-20-RUST-CORE-REWRITE-SLICING.md` §3.3）：导出包装与后台 `run_loader` / `consume` / 异步落盘各自 `catch_unwind`；任一线程 panic 即置句柄 poisoned、推一条 panic 事件（独立错误码），此后调用返回句柄作废专用码；收尾 join 不再丢弃返回值；只保证进程不死，不保证数据没坏。本卡按该定案落地，并对其后新增的线程与契约做一处收敛（见 Q1）。

## Decisions

### D1 状态模型：新增「已作废」状态，不复用「失败」

`State` 增 `Poisoned`（规范用语：已作废），D23 矩阵扩为九态。

- 理由：`Failed` 已有明确语义——推入/停止返回 `FAILED`、描述可读、事件轮询正常，表示「运行期失败但句柄仍可读最后快照」；panic 后的句柄是「不可再信任、提示重开」，复用 `Failed` 会让宿主无法区分两类。C4 定案要求专用作废码，状态必须能承载。
- 矩阵：`Close` 任意态合法；`PollEvents` 在作废态合法（否则 panic 事件无法送达宿主）；`FreeHandle` 仍仅 `Closed` 合法；其余操作在作废态一律返回 `HANDLE_INVALID`(20)，`GetDescriptor` 与 `GetProgress` 也不再给快照（句柄不可信）。
- 部署形态：作废只改变 `shared.state`，不暴露新导出；宿主经返回码感知。
- 备选：复用 `Failed` + 独立 poisoned 标志。否决——对外仍报 `FAILED`，与「句柄作废专用码」冲突，且矩阵测试看不出新列。

### D2 错误码：`PANIC` = 19、`HANDLE_INVALID` = 20

- `PANIC`(19)：后台线程 panic 的终态错误事件码，`params` 为空（文案归宿主）。
- `HANDLE_INVALID`(20)：作废句柄上被拒操作的同步返回码，`params` 为空。
- 追加在失败段尾部（10–20），不改已发布码值；`error.rs` 现有 `code_name(19) == "UNKNOWN"` 与「失败类 10–18」断言是本卡的 red-first 落点。
- 备选：panic 事件复用 `INTERNAL`(7)、只新增一个作废码。否决——7 的已发布语义是「panic 或内部错误」且被同步边界继续使用；后台 panic 需要与同步边界可区分（前者意味着句柄不可恢复，后者不必然），C4 定案也明确独立码。

### D3 事件形态：复用 `error` 事件，码 19，不发新事件类型

- 终态语义「同一源至多一个终态事件」可复用；Node/C# 均按 `code` 分派，无需扩事件 schema。
- 顺序固定：先原子转入作废 → 推 `error(19)` → 再唤醒等待者（采集侧 `consumer_finished`）。若先唤醒，排空中的 `stop` 可能抢先发布 `stopped`，造成双终态。
- 作废事件恰一条：以状态从「关键运行态」原子 CAS 到 `Poisoned` 的胜者决定是否发布；多线程同时 panic 也只有一个胜者。

### D4 作废可达状态：仅关键线程的运行中状态

- 装载线程 panic 只可能在 `Committing`；采集消化线程 panic 只可能在 `Running` / `Stopping`。
- 其余状态（`Loaded` / `Stopped` / `Failed` / `Closed`）捕获到 panic 时只吞掉，不作废、不发事件——避免装载已完成后的收尾代码 panic 反向作废一个已可用文档（例如 `Done` 之后的后台派发路径）。
- `Closed` 上的 panic 属关闭丢弃路径，同样只保证进程存活。

### D5 join 兜底：不再丢弃线程返回值

- 线程内部已捕获 panic，正常 join 返回；若线程仍以 panic 结束（恢复代码自身二次 panic、非本卡可控的 unwind 路径），`close` / `cancel` / `Drop` 的 join 结果按 `Err` 处理：补一次作废判定（幂等，不重复发事件）。
- `abort` 类崩溃（分配失败等）不可拦截，超出范围；设计上仍坚持 `catch_unwind` 而非 `panic="abort"`（D5 既有定案）。

### D6 恢复路径的中毒容忍

panic 可能发生在持锁期间，互斥量随之中毒；恢复代码若继续 `lock().unwrap()` 会二次 panic，事件送不出、句柄关不掉，等于没有隔离。

- `EventQueue` 的 `push` / `drain_all` / `clear` / `len` 改为中毒容忍取锁（`PoisonError::into_inner`）。这是作废事件能送达、宿主能轮询的前提。
- `close` / `cancel` / `Drop` / `cleanup_resources` 触及的锁（`inner`、标记写线程的 `WriterSignal` 与其句柄槽位）同样改用中毒容忍取锁。
- panic 处理中的资源清理再包一层 `catch_unwind`，best-effort：主资源（源文件句柄、代理租约、暂存/采集产物）按现行顺序先释放，缓存在用登记注销等收尾失败可留待启动维护。
- 不做全局锁策略重构：只改作废与收尾路径触达的锁，控制回归面。

### D7 停止与关闭的协作

- 采集侧作废处理方保证调用 `consumer_finished`，因此 `stop` 的 `wait_consumer` 不会永久阻塞；`close` 的等待同理。
- `wait_stop` 当前只认 `FAILED` / `CLOSED`，其余代码一律返回 `Ok`——作废码会被吞成成功。改为：`OK` 才成功，其余原样返回。
- `stop` 的收尾 match 增加作废分支：返回 `HANDLE_INVALID`，不发布 `stopped`；终态已由 panic 事件承担。
- `close` 在作废态照常清理并转 `Closed`、清空事件；`cancel` 在作废态按矩阵返回 20（恢复走关闭）。
- 采集推入在作废态按矩阵返回 20；`current_state_error` 的竞争兜底同步补作废分支。

### D8 宿主码表：C# 两处 + MCP

- C# 两处镜像表各加 `Panic = 19`、`HandleInvalid = 20` 与码名映射；`LogcoreBindingTests` 在既有码名断言旁对称扩两条。
- MCP `codes.ts` 加 `Panic: 19`、`HandleInvalid: 20`，并把两者与既有 `InvalidState` / `Closed` / `Internal` 同归 `TOOL_ENGINE_HANDLE_INVALID`——`mcp/log-access` 已定义「引擎报告句柄不可恢复错误」的语义，本卡是首次真正产生该错误。
- 不改 FFI 签名、不加导出；`cabi` 不硬编码码表（已核实），六处前置 `state::check` 自动继承新列。

### D9 red-first 与测试落点

- 现成必红：`error.rs` 的 `code_name(19) == "UNKNOWN"` 与段注释；`state.rs` 加枚举变体后，穷尽 match 编译失败、`STATES` 与 19×8 矩阵表必红。
- 注入钩子（`cfg(test)` 原子开关，照 `fail_writes` 先例）：`panic_in_loader`、`panic_in_consume`、`panic_in_pending_save`、`panic_in_marks_writer`。
- 核心用例（`source_tests.rs`）：
  - `panic_in_loader_poisons_and_reports_panic`
  - `panic_in_consumer_poisons_and_stop_returns_handle_invalid`
  - `poisoned_handle_rejects_read_and_mutation_ops`
  - `poisoned_handle_allows_poll_and_close`
  - `close_on_poisoned_does_not_hang`
  - `poison_emits_single_terminal_event`
  - `sidecar_write_panic_keeps_handle_loaded`
  - `marks_writer_panic_keeps_handle_loaded`
- 事件队列用例（`events.rs`）：`event_queue_accepts_after_mutex_poisoned`（另一线程持锁 panic 后仍可 push/drain）。
- 矩阵表：`state_matrix_matches_d23` 扩为九列并补作废列；`error_code_table_values_are_stable` / `error_params_schema_is_stable` 扩 19/20。
- MCP：`logcore-error-map.test.ts` 补 19/20 → `EngineHandleInvalid`；`engineCodeName` 覆盖新码。

## Risks / Trade-offs

- **数据完整性不承诺**：作废只保证进程与句柄生命周期安全；中途 panic 的索引/采集文件可能是半成品。sidecar 无 payload 校验、部分读取无 bounds-check 的既有缺口仍在，不在本卡范围。
- **与在途 change 的 delta 重叠**：`next-adb-capture` 的 `logcore/paging` MODIFIED 与本卡修改同一条需求。建议顺序：本卡先 apply/归档，该 change 在 apply 前把作废口径并入其 delta；若它先归档，本卡 delta 需按其新文本重写该条。
- **矩阵面扩大**：九态 × 19 操作使矩阵测试与穷尽 match 需要同步补齐；编译期强制，不会静默漏列。
- **非关键写线程 fail-soft 是对 C4 字面范围的收敛**：见 Q1，需评审确认。
- **性能**：不触碰热路径；仅状态读取与作废路径分支，无分配、无新锁。
- **无 UI 面**：验收以 Rust/C#/Next/MCP 全量测试数字为准，不做 GUI 手测。

## Open Questions

### Q1 非关键后台写线程（sidecar 落盘、标记写线程）是否也作废句柄

- **原因**：C4 原始记录把「异步落盘」列入作废线程；但其后归档的主规范要求「缓存写入失败 MUST NOT 使获取失败、MUST NOT 发布错误事件」，标记持久化也规定写失败只告警一次。严格按字面执行会让一个已装载成功的文档因缓存落盘线程 panic 而被作废，直接违反现行契约。
- **方案**：甲（建议）只作废装载线程与采集消化线程；sidecar/标记写线程 panic 仅捕获并终止该线程，句柄不受影响。乙 严格按 C4 字面，把两者也作废——需同批改 `logcore/source-acquire` 的缓存条款与 `logcore/marks` 的告警条款，并接受「装载完成后句柄仍可能作废」。
- **偏向**：甲。理由：作废要保护的不变量是「句柄状态与读面一致性」，两条写线程只读已发布载荷、不写句柄状态，panic 无法破坏该不变量；乙的代价是推翻两条已归档契约，换不到宿主可感知的额外安全。
- **结论**：甲（2026-11-30 评审确认）。
