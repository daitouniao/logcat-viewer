# Design

## Context

当前 core 的源句柄与查询句柄分工是：源持有装载快照（`Arc<Payload>`、`Arc<File>`），查询开启时克隆快照并独立持有，源关闭不影响已开启查询（见 `crates/core/src/source.rs`、`crates/core/src/query.rs`）。页读取走 LPAG v1：36 字节头 + 52 字节定宽行记录，行记录第 5 字节是 flags，bit 0 已被崩溃行占用（见 `crates/core/src/page.rs`）。过滤表达式 `FilterExpr` 目前六类条件，`markedOnly` 被明确列为未支持字段；状态矩阵只有取页 / 查询相关操作，没有标记行。

C# 侧 `LogcoreSource` 用一把 `_gate` 串行化所有源调用，页请求在后台线程发起但解码在持锁期间完成；`LogcorePageRow` 目前不读 flags 字节。Avalonia 新壳的页供给按视口取页并缓存，尚未接标记。

## Goals / Non-Goals

**Goals:**

- 标记集合归源句柄，同源查询共享实时集合；查询页与未过滤页同构携带标记位。
- `markedOnly` 进入过滤条件，成员在查询开启时冻结；标记变更不使查询失效。
- 标记操作可在 UI 线程高频调用，不与取页/解码排队。
- cabi 与 C# 绑定一次交齐，但不动任何 UI 代码。

**Non-Goals:**

- 不实现 `.lcm` 持久化、采集源标记、批量标记、全量标记列表、导出原语、MCP 暴露。
- 不给查询句柄增加作用域内导航；本代导航只做源级。
- 不改变 LPAG 版本或行记录宽度；不改变旧查看器的标记行为。

## Decisions

### D1：markset 独立成 `Arc<Marks>`，归源句柄

`SourceHandle` 新增 `marks: Arc<Marks>`；`Marks` 内部是 `Mutex<BTreeSet<u32>>`（短临界区，与项目现有锁风格一致）。源关闭时只关闭装载资源，`Arc<Marks>` 仍被已开启查询持有；标记操作只走源句柄，源关闭后按状态矩阵返回 `CLOSED`。

备选：把 markset 放进源 `Inner` 或复用 `Shared`。否决原因是会与取页、装载共享同一把锁，且查询拿不到独立生命周期；独立 `Arc` 让“源关闭后查询页标记冻结”自然成立。

`query_snapshot` 的返回从 `(Payload, File, display)` 扩展为再带 `Arc<Marks>`；`QueryHandle` 持有它供页读取使用。

### D2：页标记位复用 LPAG flags 的 bit 1

`PageRow` 增加 `marked: bool`；编码时 flags 字节写 `崩溃位 | (标记位 << 1)`，布局仍 52 字节、版本仍 1。旧解码器忽略 bit 1 即按未标记处理，新解码器读 bit 1；崩溃与标记可同时置位。

备选：升 LPAG v2 或加独立标记表。否决原因是版本升版要同时改 C# 解码与兼容分支，而 bit 1 本来就是保留位，收益为零。

取页时先确定本页文档行号列表，`Marks::snapshot_rows(&[u32])` 在锁内一次取出逐行布尔值，释放锁后再回读原文、编码。快照时点定义为**页装配开始**；页读取期间发生的标记变更不回溯到该页，与“已返回页不回溯”一致；不在文件 IO 期间持标记锁。

### D3：`FilterExpr` 增加可选布尔 `markedOnly`

字段用 camelCase、缺省不启用；`Some(true)` 时只保留标记行，`Some(false)` 与缺省等价并在编译期归一为未启用。`CompiledFilter` 增加 `marked_only: bool`，`is_identity` 同步；`filter::scan` 增加 `marks: Option<&Marks>` 参数。

为了保证“开启时冻结”，启用 `markedOnly` 时 `filter::scan` 在扫描开始把 markset 克隆为 `HashSet<u32>`，扫描只读该快照、不持标记锁；未启用时忽略 `marks`。这样扫描期间 UI 打标不会造成结果集内部分行状态不一致。

备选：扫描时逐行读实时集合。否决原因是扫描耗时长，与 UI 打标并发时结果集成员会抖动，违反快照语义。

### D4：状态矩阵新增 7 个 Op，全部只在 Loaded 放行

`state.rs` 增加 `Mark` / `Unmark` / `ClearMarks` / `NextMark` / `PrevMark` / `MarkCount` / `MarkBits`；矩阵规则：`Loaded` → 允许，`Closed` → `CLOSED`，其余 → `INVALID_STATE`。状态门禁先于参数校验，与 `page` 一致。`mark` / `unmark` 的 cabi 行号用 `u32`（无负值，C# 用 `uint`），`row >= row_count` 返回 `INVALID_ARG("row")`；`mark_bits` 的 `start < 0`、`count < 0`、`count > MAX_PAGE_ROWS` 返回 `INVALID_ARG`，起点越界或 `count == 0` 返回 0 行。

矩阵测试沿用现有“逐格表”做法，新增 7 行，防止实现随手放宽。

### D5：导航用有序集合区间，锚点宽松

`next_mark` 取 `BTreeSet::range((Excluded(anchor), Unbounded))` 的首个，`prev_mark` 取反向区间的首个；锚点 `i64` 超出 `u32` 范围时按边界处理（负数对 next 取首、对 prev 无结果；超尾对 prev 取末、对 next 无结果）。无结果返回 `OK` + `-1`，对齐 `query_resolve` 的哨兵口径；不新增 `NOT_FOUND` 用法。

导航只读源级集合，查询结果集不参与；过滤视图的作用域内导航留到后续查询能力增量增加。

### D6：`mark_bits` 用调用方缓冲，不分配

cabi 形态：

```
logcore_mark_bits(handle, start: i64, count: i64,
                  out: *mut u8, cap: usize, written: *mut usize) -> i32
```

一字节一行（0/1）；单次上限与分页一致（`MAX_PAGE_ROWS = 4096`，C# 用 `LogcoreErrorCodes.MaxPageRows`）。`out`、`written` 为空返回 `INVALID_ARG`（字段分别为 `out` / `written`）；应写行数大于 `cap` 返回 `INVALID_ARG("cap")` 并把 `written` 置 0；起点越界或 `count == 0` 返回 `written=0` 且 `OK`。C# 的 `GetMarkBits` 以 `destination.Length` 同时作为 `count` 与 `cap`；C 调用方可传更大的 `cap`。

备选：core 分配 + `free_page` 式释放（每帧分配/释放），或压缩位图（C# 解码复杂）。可见区最多几千行，一字节一行足够，调用方缓冲最省。

### D7：标记读写与取页不共用 C# `_gate`

C# `LogcoreSource` 的标记方法直接调 native，不进入 `_gate`；取页仍走 `_gate`。core 侧标记锁与源 `inner` 锁分离，页读取只在 `snapshot_rows` 短临界区内持标记锁。

锁顺序固定为「先 inner 后 marks」或两者不嵌套：`mark` / `mark_bits` 先短暂取 inner 得到 `row_count`，释放后再取 marks；取页先取 inner 克隆快照，再取 marks 做本页快照。任何路径都不在 marks 锁内取 inner 锁，避免反向死锁。

线程/生命周期契约：标记方法与 `Dispose` / `Free` 由宿主同一线程（UI）串行调用；本代不引入 `_lifetime` 锁，也不承诺标记方法与释放并发安全。若后续出现后台线程标记，再引入所有 native 调用持读锁、释放持写锁的生命周期锁。

备选：全部走 `_gate`。否决原因是页读取/解码慢路径会阻塞 UI 打标与重绘，违背“标记立刻可见”；2 GB 偏移读的慢页会把界面直接卡住。

### D8：C# API 挂源句柄，页行只加 `IsMarked`

`LogcoreSource` 新增：

- `void Mark(uint row)` / `void Unmark(uint row)` / `void ClearMarks()`
- `ulong MarkCount()`
- `bool TryNextMark(long anchor, out long row)` / `bool TryPrevMark(long anchor, out long row)`
- `int GetMarkBits(long start, Span<byte> destination)`（`count = destination.Length`，返回实际写入行数）

`GetMarkBits` 内部从 `ArrayPool<byte>` 租缓冲、`GCHandle` 固定后交 native 写入，再按返回行数拷回 `destination`；不引入 unsafe、不改 `Next.Interop.csproj`；任意 Span（含 `stackalloc`）均可（.NET 10 的 `MemoryMarshal.TryGetArray` 无 Span 重载，无法从 Span 反查数组，故不做数组支撑判定）；空 Span 用内部哨兵走 native 校验并返回 0。`Try*` 仅在 native 返回 `OK` + `-1` 时返回 `false`；`CLOSED` / `INVALID_STATE` / `INVALID_ARG` 仍抛 `LogcoreException`。`LogcorePageRow` 增加 `IsMarked`，解码 flags 字节 bit 1；不新增 `LogcoreMarks` 句柄，也不给查询包装加标记方法。标记方法直接调 native，不进入 `_gate`；与 `Dispose` / `Free` 的线程约定见 D7。

### D9：查询页复用同一页装配路径

`QueryHandle::page` / `page_backward` 把 `Arc<Marks>` 传给 `page::read_page_bytes`，与源分页共用同一套行装配与编码；查询页的标记位即页装配开始时的实时状态。`markedOnly` 的成员快照只影响结果集构建，不影响页标记位。

### D10：过滤条件兼容性

`FilterExpr` 保持 `deny_unknown_fields`；新增字段只接受布尔或 null，类型不符按现有参数错误口径拒绝并标明整个表达式无效。`markedOnly: false` 与缺省等价，在编译期归一为未启用，不改变恒等视图语义；`markedOnly: true` 且集合为空时查询成功、结果集为空。

## Risks / Trade-offs

- [扫描期打标导致结果集抖动] → 查询开启时先整体快照 markset，扫描只读快照；页标记位仍走实时集合。
- [标记锁与源锁互相等待] → 固定锁顺序，marks 锁内不取 inner 锁；取页只做短快照，不在锁内做 IO/编码。
- [C# 绕过 `_gate` 后的并发调用] → core 侧 marks 有独立锁，状态门禁为只读原子判断；标记方法不修改装载资源，不与取页共享可变状态。标记方法与 `Dispose` / `Free` 的同线程串行由宿主契约保证，本代不加生命周期锁。
- [每帧一次 FFI 批量读的开销] → 视口级一字节一行、单次调用；如后续 profiling 显示热点，再在 UI 加“按重绘周期缓存一次 bits”的派生缓存，不改契约。
- [标记集合无上限] → 单行标记由用户操作产生，本代不设上限；批量标记留待后续，若出现异常规模再评估上限与错误码。
- [bit 1 被旧解码器忽略] → 旧解码器按未标记显示，行为兼容；新解码器只读 bit 1，不影响崩溃位。
- [大 markset 克隆成本] → 只在查询开启且启用 `markedOnly` 时克隆一次；普通查询不克隆。

## Migration Plan

- 无数据迁移：标记仅会话内，`.lcm` 另立 change。
- ABI 为增量导出，不升库版本；旧 C# 绑定继续可用，新绑定才读 bit 1。
- 回滚按 change 粒度整体回退：删除新导出与 C# 方法、恢复 `FilterExpr` 未支持标记的校验、页 flags 不再写 bit 1；无持久化残留。
