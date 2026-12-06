# Design

## Context

采集态切换过滤的竞态与重试可行性已由双探针实证（探针记录见工作日志 2026-12-06）：

- **core 探针**（Rust，3 用例全绿）：引擎侧 tag 判定在采集初期语义正确——tag 字典晚到、零行开启、回填+锚点序列全部通过。core 无辜。
- **宿主探针**（`.tmp-test/ui-busy-probe/`，真实 dll，30 轮切换循环）：A 组按 `FilterController` 原样时序（`Task.Run` fire-and-forget 释放 → 立即开启）**2 次 BUSY**；B 组唯一差异为等待释放完成再开启，**0 失败**。两次复跑一致（≈7% 失败率）。

机理：`LogcoreQuery.Free()` 释放需过查询串行门（在途取页结束）+ 引擎登记锁（消费者每 150ms 发布批次持锁），fire-and-forget 使释放与开启无顺序协调，采集越活跃窗口越大。命中 BUSY 后 `Error.Filter.BUSY` 文案缺失，`MapErrorKey` 返回 null → 通用「过滤失败」。

现状代码（`FilterController.cs`）：

- `ApplyAsync` 采集态分支（L190-197）：`View = null` 后 `_ = Task.Run(() => retired.Dispose())`，随即 `await Task.Run(OpenQuery)`。
- `OpenQuery`（L352）：一次开启，失败即抛，无重试。
- `Clear`（L262，同步）/ `Reset`（L311）：同款 fire-and-forget 释放；`Clear` 返回同步 `FilterAction`。
- `MapErrorKey`（L422）：按 `Error.Filter.<CodeName>` 查文案表，无条目返回 null。
- version 守卫（`_version`）：装载新文件（`Reset`）顶替在途请求，晚到结果按代次丢弃（既有 change next-capture-live-filter 设计 D6 的口径，下称「晚到丢弃」）——重试循环必须继续尊重该守卫。

## Goals / Non-Goals

**Goals**

- 采集态切换过滤对用户「永不见失败」：瞬态冲突自愈，耗尽则静默回落。
- 保留既有防抖、version 守卫、补生效、错误提示（文件视图）等全部既有行为。

**Non-Goals**

- 不动引擎、ABI、MCP（探针已证明等待释放即可消除竞态，无需原子替换）。
- 不做「重试耗尽后在状态栏给非错误性质提示」——用户明确「不想显示失败」，静默即最终口径；将来要加可另立 change。

## Decisions

### D1. 释放顺序：等待完成后再开启（方案 Y：await + 重试兜底）

`ApplyAsync` 采集态分支把 `_ = Task.Run(() => retired.Dispose())` 改为在开启前 `await` 释放完成（释放本就在后台线程模型内，UI 不阻塞——`IsFiltering` 已置位，进行中反馈不变）。

- 备选「只加重试、保持 fire-and-forget」：能覆盖多数 BUSY，但本质是用概率手段修时序问题；探针证明 await 后零失败，重试退化为纯保险。取 await + 兜底重试，两者叠加。
- 备选「引擎原子替换」：动 ABI/状态矩阵/事件面，上轮引擎设计 D1 已否决，不做。

### D2. `Clear` / `Reset` 释放收口口径：pending-release

竞态的根源是「释放旧查询」与「开启新查询」两个独立调用无顺序协调；需要顺序保证的只有**开启前**这一个点（清除本身不开新查询，装载新文件与后续操作也无顺序依赖）。因此不在 `Clear` 上做等待，而是：

- **`Clear` 保持同步签名零改动**（UI 事件处理器、`MainViewModel.ClearFilter`、5 处测试调用全不动），内部释放保持 fire-and-forget，但把释放任务记为**待释放**（pending-release）。
- **`ApplyAsync` 开启新查询前先 `await` 待释放任务**（若存在），再进入重试循环。清除后立即套用的竞态在该处被确定性消除。
- **`Reset`（装载新文件）不收口**：清空待释放登记随装载语义处理，晚到旧查询释放按现行代次丢弃（D6），不改等待。

- 备选「`Clear` 改异步签名、全链路 await」：行为等价但连锁面大（`MainWindow` UI 处理器、`MainViewModel.ClearFilter`、`FilterStateTests` 等 5 处测试、`ApplyAsync` 内部嵌套 `Clear` 调用），收益相同，不取。

### D3. 重试参数与位置

重试放在 `ApplyAsync` 与开启路径之间（包住 `OpenQuery` 调用），仅采集态生效：

- 触发条件：`LogcoreException` 且码为 `BUSY`。
- 次数上限 **3 次尝试**（首次 + 2 次重试），间隔 **30 ms** 起步、可常数调整。窗口来源是旧查询释放完成（毫秒级）+ 消费者锁间隙（150ms 批间隔），30ms × 3 足够覆盖；探针口径下 await 后 B 组零失败，重试几乎一轮命中。
- 每次重试前检查 `_version` 守卫：被 `Reset` 顶替则立即放弃（晚到丢弃口径）。
- 重试期间 `IsFiltering` 保持 true、视图保持全量采集反馈——对 UI 与防抖机制完全透明。
- 文件视图不重试：文件源无单活动查询限制，无此竞态。

### D4. 失败分流（错误通道口径）：白名单提示

采集态开启最终失败时，按「宿主能否给出可理解原因」分流：

| 类别 | 码（引擎实证全集见下） | 处理 |
|---|---|---|
| **瞬态** | `BUSY`（重试预算内） | 后台重试，无感 |
| **无本地化原因** | 重试耗尽的 `BUSY`、`STOPPED`、`CLOSED`、`FAILED`、`HANDLE_INVALID`、`INVALID_STATE`、其他未识别码 | 静默回落全量采集视图：`View=null`、计数清零，消息区恢复采集状态，`HasError` 不置位，输入保留 |
| **有本地化原因** | 文案表条目内：`INVALID_ARG`、`INTERNAL`、`IO_ERROR` | 维持现行提示路径：回落全量 + `SetError(MapErrorKey(...))` |

引擎采集态 `open_live_query` 实际可能返回的失败码全集（`source.rs` 状态矩阵与 `current_state_error` 实证）：`BUSY`（登记槽被占）、`STOPPED`/`CLOSED`/`FAILED`/`HANDLE_INVALID`/`INVALID_STATE`（源状态类）、`INVALID_ARG`/`REGEX_INVALID`/`SUBSTR_INVALID`（参数类）、`INTERNAL`/`IO_ERROR`（数据类）。其中 `REGEX_INVALID`/`SUBSTR_INVALID` 不会从宿主 payload 产生（正文为关键词切词非正则、长度上限本地校验先行拦截）。

- **静默判定实现口径**：采集态 `error is LogcoreException && MapErrorKey(error) is null`（引擎码无文案条目）即静默，其余提示——判定与文案表单一来源，不维护平行码集合。**宿主侧意外异常（非 `LogcoreException`）MUST NOT 静默**：走通用「过滤失败」提示，避免吞掉宿主层真实缺陷（red-first 阶段 `FailureFallsBackToFull` 用实证把该边界钉进实现）。
- 不新增 `Error.Filter.BUSY` / `CLOSED` 等生命周期码文案条目：静默后不会浮出，加了反而是死文案。
- `MapErrorKey` 与文案表本身不动。
- 既有 spec 场景「未识别错误码回退通用文案」随之**限定到文件视图**（采集态未识别码静默）。
- 未来引擎新增生命周期类码默认落入静默侧——与「不想显示失败」的产品口径同向；若出现确实需要提示的新码，届时补文案即自动转入提示侧。

### D7. 真引擎竞态探针不收编为回归测试

`.tmp-test/ui-busy-probe`（真引擎循环切换，实证 7% BUSY 率）保留为工作区可复跑探针，不入库为 CI 用例：tasks 2.1–2.3 的假源注入已覆盖行为契约（重试、耗尽静默、生命周期码），真竞态依赖线程调度，作 CI 断言天然 flaky。

### D5. 静默回落后的补生效语义

spec 既有条款「本轮查询结束后若当前输入与已生效条件不同，自动补生效一次」**保持不变**，静默回落同样触发补生效。含义：BUSY 耗尽静默回落全量后，若用户输入仍是新条件，会再自动尝试一次（从零开始的完整重试预算）——这是可接受的：连续 BUSY 意味着环境异常（如源已死），此时下一次尝试大概率返回 CLOSED 走静默路径，不会形成错误风暴；且防抖机制保证不会高频重试。

## Risks / Trade-offs

- [静默回落让「过滤没生效」无任何提示，用户可能困惑为何回到全量] → 视图变化本身可观察（命中数消失、回到全量）；接受此代价是产品决策（「不想显示失败」）。若后续需要，可在状态栏加非错误性质短提示，另立 change。
- [`Clear` 改异步的签名波及面] → tasks 中列全调用点清单逐一核对；`FilterAction` 返回值语义不变，仅同步→异步。
- [重试预算 × 补生效组合在极端情况下形成慢循环] → 每轮补生效受防抖与单次查询门控（`IsFiltering` 互斥），无并发堆积；BUSY→CLOSED 转化路径保证最多两轮即静默稳定。
- [探针结论基于 debug dll 口径，release 时序可能有差异] → 重试预算为兜底设计，不依赖精确时序；await 释放是确定性收口，与 dll profile 无关。

## Migration Plan

单次合入，无数据迁移、无配置变更、无部署面（纯 Next.App 代码）。回滚 = revert 提交。

## Open Questions

（无——释放顺序、静默范围两个决策项已由用户在探索阶段拍板方向：不做原子替换、不显示失败、可重试；本文档按该口径固化。）
