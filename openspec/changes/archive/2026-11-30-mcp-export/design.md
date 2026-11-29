# Design

## Context

logcore 的查询导出已落地（`logcore/export` 主 spec + `logcore_query_export` / `logcore_export_poll_events` / `logcore_export_cancel` / `logcore_export_free` 四个 FFI 导出），MCP 侧零绑定。MCP 引擎层现状：FFI 全收敛在专用 worker 单线程（TLS 错误 + 槽位表），manager 主线程以「轮询 + sleep」观察异步过程（open 的 `awaitLoaded`，25ms tick），客户端取消经 AbortSignal 传播。引擎侧关键事实：

- 事件 JSON：`progress {writtenRows,totalRows}` / `warning {kind:"sizeThreshold", params:{bytes,thresholdBytes}}` / `done {rows,bytes}` / `cancelled {writtenRows}` / `error {code,params}`；终态恰为最后一条（队列终态后丢弃）。
- 受理守卫（相对路径 / 父目录缺失 / 已存在未覆盖 / 指向源文件 / 非普通文件）一律报 `invalid_arg("path")`，params **不区分具体原因**。
- 空 filter 查询为恒等查询（`query_open_empty_filter_is_identity`），即全量导出无需造条件。
- 查询句柄在作业受理后即可释放；作业持快照，源/查询关闭不影响导出（引擎 spec 明文）。

## Goals / Non-Goals

**Goals:**
- 新工具 `export`：filter（可省，省略即全量）+ 目标绝对路径 + 覆盖声明，同步等待终态一次返回。
- 客户端取消传播到作业取消；警示摘要随终态结果回显。
- 作业句柄生命周期收敛在单次工具调用内，不跨调用驻留。

**Non-Goals:**
- 不做异步作业工具面（`export_status` 类轮询工具、作业跨调用驻留）。
- 不做导出格式选择（CSV/JSON 列式导出）——引擎契约就是原文行 + 换行。
- 不改 log-access 任何需求；不改引擎。

## Decisions

**D1 同步等待终态，不做异步作业工具面**。对齐 open 的装载观察模式（manager 轮询事件 + 终态判定 + AbortSignal 取消）。备选「受理即返 + status 工具」被否：v0 无跨调用驻留先例（文档是唯一驻留资源，语义是会话状态；作业是一次性动作），作业槽位泄漏面大，且导出为顺序写盘、秒级完成，同步等待的客户端超时风险可控。大结果集（数十万行）如超客户端超时，属调用方超时配置问题，与 open 44 秒装载同一口径。

**D2 作业句柄经槽位表管理但生命周期收敛单次调用**。binding 槽位表新增 kind `'export'`；正常路径：受理 → 立即释放查询槽位 → 轮询至终态 → 释放作业槽位；异常路径 finally 兜底释放。`disposeAll` 与会话收尾增加 export 槽位清理（释放即取消等待，引擎契约）。不提供跨调用的作业句柄。

**D3 filter 缺省 = 全量导出，不套 search 的空条件拒绝口径**。filter 省略或 `{}` 时 `open_query` 传 `{}`（引擎恒等查询）。理由：导出全量文档是 agent 的真实需求，引擎语义天然支持；search/rows 拒绝空条件是「查询工具防误用」口径，导出「不带条件」是明确意图而非误用。工具描述写明两者口径差异。filter 的有效性校验（正则语法等）仍沿用条件计数查询同一口径。

**D4 受理守卫不在宿主预校验，错误统一映射**。引擎守卫不分原因（统一 `invalid_arg(field="path")`），宿主若预校验会出现两套口径分叉 + TOCTOU 重复检查。映射：`InvalidArg(6)` 且 field=path → `TOOL_FAILED`，消息格式 `Export target rejected: <path> (field: path)`，指明字段并回显路径（spec 要求）；具体拒绝原因由调用方自查参数（未带覆盖、路径写错等）。运行期失败终态事件 → `TOOL_FAILED`，IO 类消息携带失败路径与系统错误。取消终态 → `TOOL_CANCELLED`。

**D5 警示摘要随终态结果回显**。轮询循环收集 `warning` 事件（kind=sizeThreshold），完成时以 `warnings: [{bytes, thresholdBytes}]` 附在成功结果；失败/取消路径的已收警示一并丢弃（终态错误已承载结论）。阈值数值不进契约（core 固定，事件回显）。

**D6 查询句柄受理后立即释放**。引擎契约保证作业持快照独立于查询与源；先 freeQuery 再进入等待循环，缩短句柄存活窗口。备选「等待结束后释放」被否：无收益，多占窗口。

**D7 filter schema 复用 search 的定义**。实施时将 search.ts 的 filter schema 抽为共享定义（或直接 import），避免两处形状漂移；工具描述互链（export 提到 search 的条件口径）。

**D8 npm 版本不动**（沿用 `mcp-filter-surface` 决策 6 惯例）：无新依赖，包版本随既有节奏。

**D9 并发同路径导出不做宿主防护**（2026-11-29 用户拍板）：引擎 spec 明文「同一目标路径被多个作业并发写入的结果未定义」，MCP stdio 并发处理请求下 agent 可同时发起两个导出。宿主防同路径互斥需引入驻留互斥状态，为调用方可自查的参数错误不值；引擎原子写保证目标不损坏（最坏后写者覆盖）。工具描述披露该边界。备选「宿主同路径互斥」被否。

**D10 契约版本不动**（2026-11-29 用户拍板）：新增第 6 个工具但非破坏性变更，`CONTRACT_VERSION` 保持既有值，沿用 context 工具上线时（`mcp-context-window` D6）的先例。

**D11 e2e 独立测试文件**（2026-11-29 用户拍板）：`log-access.test.ts` 已 125+ 用例，export 为独立 capability，e2e 新建独立测试文件，共享 helper 从既有 helpers 取。

**D12 警示回显的验证口径**：警示阈值由 core 固定为 1GB 级，e2e 触发需导出 1GB+ 产物，实测不可行。警示事件收集逻辑以契约层单测覆盖（mock warning 事件喂入编排层），e2e 不做真阈值实测。

**D13 目标路径任意，不做目录白名单**（2026-11-29 用户拍板）：与读侧（open 任意路径）对称；MCP 威胁模型里 client 是本机受信 agent，白名单挡不住能跑任意工具的 agent，只增使用摩擦（排障导出到工作目录是刚需）。spec 冻结「SHALL NOT 施加位置限制」，工具描述披露「导出会写目标文件」。

**D14 进度通知透传 + 成功结果回显目标路径**（2026-11-29 用户拍板）：对齐 open 的进度回调模式——编排层轮询循环已收到引擎 `progress {writtenRows, totalRows}` 事件，转发成本极小；通知不改变「阻塞至终态一次返回」语义。成功结果补目标路径回显，方便调用方确认写入位置。

**实施批注（2026-11-29，取消观察的实现陷阱）**：`addEventListener('abort')` 对注册前已中止的信号**不会触发**（abort 事件只在 abort() 时刻派发一次）。取消落在受理窗口（监听注册前）时必须显式补查 `signal.aborted` 初值，否则作业一路写完进完成终态、目标产物照常生成——e2e 实测复现（4M 行取消后目标文件存在），已修：`cancelRequested` 以 `signal.aborted` 初始化。另：e2e 取消夹具用 4M 行（~320MB）——1M 行在 NVMe 上写盘 <20ms，抢在取消往返之前完成（引擎 cancel 对 done 终态幂等不改终态，spec「写完后的取消不改变完成终态」）。

## Risks / Trade-offs

- [同步等待超客户端默认超时] → 与 open 同口径；e2e 测试沿用 `timeoutMs` 可放宽的测试基建；工具描述披露「阻塞至终态」。
- [受理拒绝消息不带具体原因，agent 需自查参数] → 换取单一守卫口径无分叉；消息含路径回显，agent 可自行 stat 目标后修正参数重试。
- [作业运行期 worker 意外退出] → 引擎 worker exit 处理已把未决请求以 `TOOL_ENGINE_UNAVAILABLE` 收场；作业槽位随进程终止由 OS 兜底（临时文件残留属极端路径，引擎原子写保证目标不损坏）。
- [e2e 依赖 debug dll] → 沿用 2026-11-29 教训：mcp e2e 一律 debug dll 口径（或先 cargo build），任务中写明。

## Open Questions

（无——落位、口径、映射均已钉死。）
