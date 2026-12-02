# Design

## Context

见 `proposal.md` 的 Why。现状（L1 落地后，见 `openspec/specs/logcore/capture-read`）：

- 采集源在 `Running / Stopping / Stopped` 可读行数与取页；`state::check` 的 D23 矩阵对这三态放行 `RowCount / Page`，`OpenQuery` 与标记类仍只在 `Loaded` 放行。
- 采集文件写句柄 `Inner.capture_file: Option<Arc<File>>`、临时路径 `Inner.capture_path` 由受理时建立；消费者 `consume` 每批 `freeze + live.publish`，正常排空末尾 `finish_pending + freeze + publish`，随后 `Indexer`（内含 `Store`）被丢弃。
- 文件源（`Loaded`）读面走 `Inner.payload: Arc<Payload>` + `Inner.source_file: Arc<File>` + `Inner.encoding` + 会话标记集合；`Store::into_parts()` 已能把 `Store` 结算为 `Payload + 段`。
- `close` → `cleanup_resources` 删除 `capture_path` 与 `.lock`、丢弃 `capture_file`。

约束：不重开路径、不重解析；提升后不落 sidecar / 不持久化标记；`close` 删临时文件；「下一次采集顶掉」由宿主关旧句柄完成，core 不扫描删除。

## Goals / Non-Goals

**Goals:**
- 仅 `Stopped` 可提升为 `Loaded`，复用同一采集句柄与已结算段 / `Payload`，结算成本只在提升时付一次。
- 提升后查询 / 标记 / 导出 / 行数 / 取页与文件源完全同构。
- FFI 与 C# 绑定 additive 接入，采集读面与既有 D23 行为不回退。

**Non-Goals:**
- 不改 `next-adb-capture` 的 UI 任务文本（其 5.1/5.2/5.3 的「复制到临时目录」模型另行 `opsx:update` 改原位提升）。
- 不做「下一次采集自动顶掉旧源」的 core 侧扫描删除（归宿主关旧句柄）。
- 不为提升后的临时源做 sidecar 缓存或标记持久化。

## Decisions

### D1：状态表达复用 `Loaded`，新增 `Op::Promote` 矩阵行

- 提升成功后句柄直接进入既有 `Loaded`；查询 / 标记 / 导出等只认 `Loaded` 的入口零改动。
- `state.rs`：`Op` 增 `Promote`；`check` 增 `(Promote, Stopped) => Ok`、`(Promote, Failed) => FAILED`、`(Promote, _) => INVALID_STATE`（`Closed → CLOSED`、`Poisoned → HANDLE_INVALID` 由既有通用臂覆盖）。`state_from` 不变。
- D23 逐格表增 `Promote` 行（9 列，PlanReady..Poisoned）：`[5,5,5,5,5,None,3,4,20]`（5=INVALID_STATE、3=FAILED、4=CLOSED、20=HANDLE_INVALID；仅 `Stopped` 放行）。
- 备选：新增「已定格」状态——语义更准，但所有只认 `Loaded` 的入口都要加分支，回归面大，弃。

### D2：结算槽惰性保留 `Store`，提升时 `into_parts` 一次结算

- `Shared` 增结算槽 `settle: Mutex<Option<Indexer>>`。`consume` 在**正常排空**分支（`!failed && !discard`）末尾，`finish_pending + freeze + publish` 之后把该 `Indexer` 移入 `settle`（替换为 `None` 后再写入）；失败 / 丢弃路径不写，槽保持空。
- `promote`：在 `lifecycle` 锁内、`state::check(Op::Promote)` 通过后，`settle.take()`；取到则 `Indexer::into_parts()`（转发 `Store::into_parts`）得 `Payload + 段`；`Inner.payload = Some(Arc::new(payload))`、`Inner.source_file = Inner.capture_file.clone()`、**`Inner.request.path = Some(capture_path 字符串)`**（`query_snapshot` 与装载态取页的显示 / 错误路径都取 `request.path`，采集请求该字段为 `None`，必须在此补上）、`set_state(Loaded)`；取不到（非采集源 / 已提升 / 正常排空未产生）→ `INVALID_STATE`。
- 选惰性（保留 `Store`、提升时结算）而非即时（排空时先 `into_parts` 留 `Payload`）：符合「显式提升才付一次结算成本」；不想继续用的采集零额外 CPU / 内存。
- 复用生产原语 `into_parts` 而非在 `promote` 里手写列拼接：结算口径与文件装载完全一致，避免两套列装配。
- 备选：由 `consume` 直接 `into_parts` 后保留 `Payload`——每次停止都付结算成本且对不提升的采集浪费内存，弃。

### D3：提升后清空实时段快照，避免与 `Payload` 双份列存

- 提升成功、`Payload` 就位后，`live.publish(vec![], LiveMeta::default())` 释放段（`Loaded` 读面只走 `Payload`，不再需要实时段）。避免同一份列数据同时存在于段与 `Payload`。
- 句柄 `capture_file` 与 `source_file` 指向同一 `Arc<File>`，`capture_path` 仍保留供 `close` 删除。

### D4：`close` 与删除责任不变

- 提升不删除文件；`close → cleanup_resources` 仍删 `capture_path` 与 `.lock`、丢弃句柄。升后 `close` 与普通文件源关闭同路径。
- 「下一次采集顶掉旧源」由宿主 `close` 旧句柄 + 新建采集完成，core 不扫描目录。

### D5：不落 sidecar / 不持久化标记

- 提升不创建 `PendingSave`、不写 sidecar、不建标记写入器；会话标记集合天然为空且随句柄内存态存在，`close` 时不留 `.lcm`。导出沿用既有导出能力（读 `Payload` + `source_file`）。

### D6：FFI 与 C# 绑定 additive

- `crates/cabi`：新增 `pub extern "C" fn logcore_promote(handle: *mut SourceHandle) -> i32`，处置同 `logcore_stop` / `logcore_close`（空句柄 / 错误码透传）。命名沿用既有 `logcore_<动词>` 风格（现有导出无 `capture_` 前缀），语义由 spec 与 C# 侧 `Promote()` 承载。
- C#：`LogcoreNative` 增 `LogcorePromote` 声明（绑定 `"logcore_promote"`）；托管包装增 `Promote()`，错误码经既有 `LogcoreException` 映射。
- 不新增事件类型：提升是宿主显式发起的同步状态迁移，宿主自身即知结果；不改变事件流（对应 spec「提升不新增内容事件」）。

### D7：并发与串行

- `promote` 与 `stop` / `close` 共用 `lifecycle` 锁串行；`promote` 生效前复查状态（作废 → `HANDLE_INVALID`）。
- **必须复查 `shared.cancelled`**：`close` 在第一个 `lifecycle` 临界区就置位 `cancelled`，但 `state` 到收尾才变 `Closed`；中间窗口内 `promote` 若只看 `state == Stopped` 会成功，随后被关闭吞掉。与 `stop()` 的处理一致（[source.rs:744] 已按 `cancelled` 返回 `CLOSED`），`promote` 取槽前先查 `cancelled`，已置位返回 `CLOSED`。
- 仅 `Stopped` 放行，故「停止排空完成」由宿主先 `stop` 返回保证。

### D8：源描述（descriptor）路由与装载模式字段不因提升改变

- 提升只把 `row_count / doc_size` 随源更新（均由既有 `shared` 读取），`descriptor.route` 保持 `DeviceStream`、`load_mode` 保持 `Progressive`。
- 理由：C# `LogcoreSource` 构造时读 `route`，改路由可能牵动下游视图分支；宿主自己发起提升，本就知悉已转文件视图。若将来 UI 需要按描述符切视图，另立 change 评估。
- 契约落点：spec「提升后的文件源能力」写明路由与装载模式字段不因提升改变。

## Risks / Trade-offs

- **内存**：`Stopped` 后结算槽保留 `Indexer` 至 `promote` 或 `close`；段是 `Arc<Segment>` 且与实时快照共享，额外列存接近零，真正成本只在 `promote` 时 `into_parts` 拼接一次。已在 D3 用清空实时段回收双份引用。
- **`Store` 载入 `Shared`**：`Shared` 增 `Mutex<Option<Indexer>>`，需 `Indexer: Send`（`Store` 各列为 `Vec` / `Arc`，满足）；仅构造函数初始化，不影响热路径。
- **显示路径**：`query_snapshot` / 装载态取页的 display 都取 `inner.request.path`，采集请求为 `None`；D2 明确在提升时置为 `capture_path`，避免错误信息与导出路径丢失上下文。
- **状态口径边界**：提升前的「查询 / 标记被拒」仍归 `logcore/capture-read`；提升后归文件源口径。文档需点明边界，避免被读成 capture-read 放宽。
- **下游时序**：`next-adb-capture` 须先有本能力才能把 5.2 的「复制副本」改为原位提升；本 change 不改其任务，合入后另行 `opsx:update`。
