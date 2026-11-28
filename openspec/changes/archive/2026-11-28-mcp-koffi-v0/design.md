# Design: mcp-koffi-v0

## Context

- Rust 引擎已交付刀0–刀3：cabi（cdylib `logcore.dll`，产物固定 `logcore/target/<配置>/`）提供 plan / commit / get_descriptor / row_count / open_query / query_row_count / page / query_page / cancel / close / free 系列（`logcore_page` 按文档行号翻页、`logcore_query_page` 对命中行集翻页，均支持负起始行）；描述符 JSON 含 channel / format / encoding / columns / identity。
- `mcp/` 服务端壳已落地 `mcp/server-shell` 契约（stdio、信封、stdout 纪律、退出行为），工具面仅 `info`。
- C# 侧装载先例：`logcat-next/Next.Interop` 的 dll 探测顺序为「显式路径 → 应用目录 → 开发树回退」，错误即明确报错；过滤契约 JSON 形状定义在 viewer 的 interop 契约层。
- 架构定案见 `openspec/notes/archive/2026-11-20-RUST-CORE-REWRITE-SLICING.md`（D3 共用 dll、D4 koffi、C12 win-x64）；工具面口径见 `openspec/notes/MCP-FUNCTIONALITY.md` §5。

## Goals / Non-Goals

**Goals**

- Node 侧以 async 形态绑定 `logcore.dll`，事件循环不被原生阻塞调用卡住。
- 打通「打开文档 → 元信息 → 子串计数 → 分页读行」端到端链路，交付 `list`、`search`、`rows` 三工具。
- dll 交付链对开发、CI、测试三方可用且可发现。

**Non-Goals**

- 不做多文档 LRU、正则入参、context 锚点精读（锚点 + 半径形态）、crashes、export（后续切片）。
- 不做 HTTP 传输、proxy 聚合集成、发布打包（npm 包发布另行立项）。
- 不改 Rust 侧任何代码与 cabi 导出表。

## Decisions

### D1 绑定库 = koffi（async 调用），沿用切片笔记 D4

koffi 对 C ABI dll 提供免手写 napi 的绑定，async 形态把阻塞调用放入 libuv 线程池，事件循环保持可响应（stdio 壳需要继续处理协议消息与退出信号）。备选：napi-rs（需要 Rust 侧再包一层与构建矩阵，切片笔记已否决）；ffi-napi（已停止维护）。koffi 版本在 `package.json` 锁定精确版本。

### D2 dll 发现顺序镜像 C# 先例

Node 侧探测顺序：显式路径（测试接线用）→ 环境变量 `LOGCAT_LOGCORE_DLL` → `mcp/vendor/`（未来发布形态预留）→ 开发树回退（自工程目录向上查找 `logcore/target/release/` 与 `logcore/target/debug/` 下的 `logcore.dll`）。全部落空即明确报错并使数据工具降级（spec 的 `TOOL_ENGINE_UNAVAILABLE` 路径）。理由：与 `Next.Interop` 的既有口径一致，克隆仓库后一条 `cargo build` 即可让数据工具可用；不发明新的发现机制。

### D3 会话文档模型 = v0 单文档

会话内最多驻留一个文档：打开新路径时**先建后切**——新文档完整建立才释放旧文档，失败时旧文档保留（spec 的原子切换语义）；文档标识由服务端生成（稳定自增，`doc-<n>`），不用路径做标识（路径可含任意字符且会回显）；源文件变化触发的重建保留原文档标识。`search` / `rows` 的 `doc` 可缺省，缺省取当前驻留文档（单文档模型下无歧义，省 AI 客户端一次 `list` 往返）。元信息查询不带路径时返回当前驻留文档（无则空结果）。多文档 LRU 属后续切片；v0 的查询吞吐由「打开即驻留 + sidecar 重开加速」承担。备选「v0 即多文档 LRU」：绑定层收益为零、徒增状态面，否决。

### D4 生命周期映射与 panic 处置

打开 = plan → commit（koffi async，单次阻塞调用；进度与取消见 D9 的事件泵）；关闭 = close + free；会话退出沿用壳层既有清理路径先关文档再退出。引擎报告句柄不可恢复错误（poisoned）时：丢弃该文档、返回 `TOOL_ENGINE_HANDLE_INVALID`，后续引用该文档标识一律同码拒绝直至重新打开；进程不崩溃。理由：poisoned 语义在切片笔记 C4 已定案（句柄作废、提示重开），Node 侧照搬语义不发明恢复路径。

### D5 错误码映射 = cabi 错误码族 → `TOOL_` 前缀对外码

映射在绑定层一处判定：文件系统类（缺失 / 不可读）、格式类（非文本拒绝）、路径缺失参数类、引擎类（缺失 / 句柄作废）各映射到 spec 冻结的码值；未收录的引擎错误码与 Node 侧参数校验类失败（空条件计数、页大小超上限）一律归 `TOOL_FAILED`（沿用壳层错误族的泛失败语义，不为未知错误扩码）。引擎返回的错误原文（`take_last_error`）拼入错误描述保留线索，码归一原文保留——沿用 proxy change 的既定口径。协议层失败仍走 server-shell 既定通道，不在本层造第二套错误通道。

### D6 工具面拍板 = 六工具命名框架，本切片实现 `list` / `search` / `rows`

在 `MCP-FUNCTIONALITY.md` §5 五工具口径（list / search / context / summarize / crashes）基础上增补 `rows`（分页读行）构成长期命名框架，共六工具；本切片实现 `list`（打开与元信息）、`search`（仅 `mode=count`）与 `rows`（双模式分页读行：无过滤条件对文档行号翻页——直映 `logcore_page`；携带过滤条件对命中行集翻页——直映 `logcore_query_page`）。`context`（锚点 + 半径的精读形态）仍留 4b+。命名空间一旦被客户端提示词引用就难改，框架先定、实现渐进，后续加工具不改名。备选「按原框架拉 `context` 进 v0」：形状更复杂（锚点 + 半径）且覆盖不了任意翻页场景，否决。

### D7 工具入参与出参字段清单

`search` 的条件入参与 `rows` 的过滤条件入参完整镜像引擎既有过滤 JSON 形状（多值 `values`、逻辑组合 `op`、排除 `exclude`、大小写 `case`），Node 侧原样透传、不另发明第二套形状——多收字段实现成本≈0，避免 4b 扩条件时改入参契约。

| 工具 | 入参 | 出参（成功） |
| --- | --- | --- |
| `list` | `path`（可选，显式绝对路径） | `docs[]`（无驻留为空数组）；每项含 `docId`（`doc-<n>`，会话内自增）、`path`、`rowCount`、`encoding`（透传引擎身份摘要原值，v0 实际恒为 `Utf8`）、`identity`（文件大小等引擎身份摘要）、`elapsedMs` |
| `search` | `doc`（可选，缺省当前驻留文档；无驻留或引用不存在 → `TOOL_DOC_NOT_FOUND`）、`mode: "count"`、`query`（引擎过滤 JSON 原形，空条件拒绝） | `count`、`scannedRows`、`elapsedMs` |
| `rows` | `doc`（可选，缺省语义同 `search`）、`start`（可选，缺省自首行；负数自尾部倒数，`0` 视为参数错误）、`count`（可选，缺省 500，上限 2000，超限拒绝不静默截断）、`filter`（可选，引擎过滤 JSON 原形；缺省对全文档行分页，携带时对命中行集分页） | `rows[]`：结构化行记录，字段镜像引擎行结构——`line`（取引擎 `doc_row` 原值）、`level`、`pid`、`tid`、`tag`、`text`（消息文本，截断时带 `truncated` / `originalLength`）、崩溃标记等引擎字段如实透传；外层 `start`（本次实际起始，含负数换算结果）、`returned`、`hitCount`（仅 filter 模式，命中总数）、`elapsedMs` |

行号口径：对外行号一律 1 起始（与日志工具惯例及 `rowCount` 口径一致）；行号直接取引擎行记录自带的 `doc_row`（不靠 start + 序号推导，基准换算在绑定层一处收口，引擎侧 0/1 基实施核对）。尾读语义：`start=-N` 表示自倒数第 N 行起读取至多 `count` 行，不足取到文档尾；**引擎原生拒绝负 start**（cabi 有 `INVALID_ARG` 断言），Node 层以 rowCount（文档模式）/ hitCount（命中模式）换算为正 start 后调引擎——契约不变，换算只此一处。单行截断口径：上限实施定（基准 2000 字符），固定值、不设入参；截断只作用于 `text` 字段，行号与页内行数不受影响；`truncated` / `originalLength` 字段冻结进 spec——截断必须显式可观察，防止 AI 把截断文本当完整内容引用。

编码口径：v0 仅 UTF-8、不做编码判定与转换（沿用 `MCP-FUNCTIONALITY.md` Q3 定案）；GBK 等非 UTF-8 文本日志会打开成功但正文乱码且不报错，此已知行为写入工具描述如实披露。元信息透传引擎身份摘要中的 `encoding` 字段供调用方核对。

### D8 并发调用策略 = 直接并发，依赖引擎内部锁，探针验证

koffi async 把调用放进线程池，同一文档句柄上的并发调用不设 Node 层队列：引擎句柄内部为互斥锁保护（`Arc<Mutex<Inner>>` + 独立生命周期锁），并发调用在引擎侧串行化、无数据竞争。打开操作在 Node 文档管理器内互斥——收掉「两个并发请求同时打开/重建」的竞态窗口，与查询直连并发不冲突（互斥只针对改变驻留状态的操作）；查询触发的源文件失效重建视同打开，复用 D9 的进度与取消语义（取消卡在重建上的查询返回 `TOOL_CANCELLED`）。探针（走 mcp 侧 Node 脚本，见 tasks 1.4）验证两项：① 打开（commit）期间并发发起查询是否安全排队、无锁序死锁；② 与 GUI 等其他进程并发打开同文件时，引擎对 sidecar 产物独占标记的失败路径行为（读已有产物或重建，不崩溃）。探针发现引擎缺陷则登记后端需求；极端情况下回退 Node 层同文档串行队列（保守方案，零死锁面）。

> **实施批注（2026-11-28，探针实测后修订）**：koffi async 形态被**错误 TLS 硬约束**推翻——引擎的最近失败记录是线程本地存储（`logcore_take_last_error`），koffi async 跑在 libuv 线程池上，失败调用与错误查询不同线程，错误必取空。实施收敛为**专用 worker 线程 + 同步 FFI**（即本节预留的保守方案）：全部 FFI 调用在单线程串行执行，错误查询与失败调用天然同线程；句柄槽位表驻留 worker 内（不透明指针不能跨 worker 边界），宿主侧以槽位号引用。并发探针实测：装载期间并发查询/进度轮询无死锁（worker 队列天然串行）；第二引擎实例并发打开同文件正常重建、不崩溃，收尾干净。**另登记一个实施层发现**：dll 全局收尾 `logcore_shutdown` 进程内只能调用一次（双实例各收一次会崩），facade 以进程级标志收口。

### D9 打开过程可干预 = 进度通知 + 取消传播，不设大小硬限

不设文件大小硬限；打开的代价与干预走协议面。**core 协议已具备所需能力（2026-11-28 实查）**：进度为拉模式的 `get_progress`（返回 `{stage, value, total}`，阶段 Opening/Spooling/Indexing/Capturing/Draining，本地文件装载循环真实推进）——Node 侧事件泵即定时轮询 + 节流归并（间隔实施定）；取消导出已实现「commit 阶段中止装载并转已关闭」的语义（cancelled 标志 + loader join + 资源清理 + 转 Closed）。

对接口径：客户端请求携带进度令牌时才发进度通知（协议要求，未带令牌 SHALL NOT 发）；客户端取消（`notifications/cancelled`）→ 调引擎取消 → 打开以 `TOOL_CANCELLED` 错误结果收场、资源释放、无文档驻留。服务端不设调用时限——取消通道即干预路径。探针（tasks 1.4，走 mcp 侧）降级为**验证性**：实测取消中途语义（join 是否及时、内存是否释放）与并发安全（含打开期间轮询 `get_progress`）；若实测暴露引擎缺陷，登记需求交后端（Rust 侧）修复，不在本 change 内改 crates。硬限兜底（1 GiB `TOOL_FILE_TOO_LARGE`）仅在验证性探针发现取消不可用时启用。客户端侧呈现不在本切片验收范围（WorkBuddy 是否渲染进度随客户端，协议层正确即可）。

> **实施批注（2026-11-28，探针实测后修订，含一项对外契约修正）**：
> ① **取消语义实测通过**：5M 行（~410 MB）冷建装载中途取消，`cancel` 返回 33 ms（loader join 及时）、资源释放、无文档驻留、同路径重开正常（3.3 s 走满全程）；进度事件（Opening/Indexing，含 total）实测可用，事件泵 + 150 ms 节流转发正常。硬限兜底不启用。
> ② **对外契约修正（本批注为准，spec 场景措辞随批注调整）**：SDK 2.4 依 MCP 规范对已取消请求**不发送任何响应**（成功与错误载体一律省略，`if (abortController.signal.aborted) return`）——因此 `TOOL_CANCELLED` 是壳层内部收场码（工具层状态收口、资源释放、无驻留的可验证锚点），协议面的可观察行为是「取消后无该请求的响应 + 会话存活 + 同路径重开正常」。端到端用例按此口径断言。
> ③ **登记引擎缺陷（交后端，不在本 change 修 crates）**：在装载最早段（Opening）取消的会话，之后走完 dispose（含 `logcore_shutdown`）后**进程自然退出仍段错误**；Indexing 阶段取消或未取消的会话干净退出。壳层以服务器同款显式 `process.exit` 规避（Node 拆卸阶段跳过），不影响线上行为；根因（早取消路径的资源拆卸）待后端定位。探针脚本：`mcp/dev/probe-cancel.mjs` / `mcp/dev/probe-concurrency.mjs`。

### D10 测试策略 = 无 dll 跳过并显式计数，有 dll 端到端

绑定层不做 FFI mock（mock 不到 ABI 真实语义）。用例分两层：纯契约层（工具入参校验、错误码映射表、信封形状）不依赖 dll 必跑；数据层端到端用例在 dll 可发现时才跑，缺失时跳过并在测试输出显式报告跳过数（沿用仓库「跳过类别显式声明」口径）。端到端样本用仓库内小样本日志（`testdata/` 既有文件，不入新大样本）。CI 的 mcp 作业（node 26/22 矩阵）在 Install 前增加 `cargo build` 步骤并经环境变量指向产物——与 CI 现有 dotnet 作业「cargo build 后复用 dll」的做法同构；作业超时预算需同步上调。

## Risks / Trade-offs

- [大文件冷建索引的资源占用] → 无硬限，兜底是可干预面：进度通知让调用方知情，取消传播（D9）让调用方中止；探针验证引擎取消语义，不通过则回退 1 GiB 硬限；文档驻留 + sidecar 使二次打开近零成本。
- [单文档驻留的内存峰值] → v0 明确单文档模型并写进工具描述；多文档 LRU 后置；引擎侧已有句柄关闭即释放的既定语义。
- [koffi 版本演进 / 平台矩阵] → 锁定精确版本；v0 仅 win-x64（C12），绑定层导出表集中一处便于换绑。
- [CI mcp 作业新增 Rust 构建拉长时长] → 仅构建 cdylib 一个 crate（`cargo build -p logcore`），不上测试；超时预算同步上调；若仍超预算再改工件传递（后置，不做预判性优化）。
- [同一文件被 GUI 与 MCP 并发打开] → 读路径只读共享安全（引擎既有语义）；写侧 spool/sidecar 由独占锁标记防护；MCP 读路径不触碰采集链，本切片不引入新冲突面。

## Migration Plan

无存量数据与 API 迁移：新增工具对现有客户端纯增量，`info` 与壳层行为不变。回滚 = 停用新工具（壳层可零工具运行），无残留状态。

## Open Questions

- koffi 的精确版本号：实施首日以 npm 实测锁版（该库小版本偶有 ABI 行为微调，propose 阶段不预判）。
- ~~文档标识具体格式~~：已定 `doc-<n>`（会话内自增，可读、无碰撞），见 D7 字段清单。
