# Design

## Context

rgsearch 链路为 mcp（TS，koffi FFI）→ logcore.dll（Rust）`raw_search`。现状要点：

- Sink 状态机在 `matched` 中 offset 跳过时不清理上下文暂存（`pending_before` 残留、After 挂到上一命中），即 P1 上下文错位成因。
- `SearcherBuilder` 未设 encoding，仅 BOM 探测，非 BOM 一律按 UTF-8 lossy——GBK 漏检成因。rg 本体同口径，本设计超出 rg 语义做增强（用户已拍板）。
- 路径无任何约束；搜索在 Node 主线程同步调 FFI，阻塞事件循环；无超时。
- 引擎入参经 JSON 下发（cabi 无 ABI 变更路径），新增字段成本低。

## Goals / Non-Goals

**Goals:**
- 上下文窗口正确性、GBK 转码搜索、引擎级超时，三者均在引擎内完成且无跨调用状态。
- 服务端策略（允许根、缺省排除、时限）全部走配置文件，策略进 TS、机制进 Rust，分层不越界。
- 搜索执行不占用事件循环，其他工具调用并发可用。

**Non-Goals:**
- 客户端主动取消、per-call token、多 worker（见 proposal 非目标）。
- 编码探测的精确率优化（够用即可，标注可审计）。

## Decisions

**D1 上下文修复：Sink 状态机修，不重读文件重建窗口**
跳过命中时清空 `pending_before` 并置「上一命中被跳过」标志，其后的 After 上下文按标志丢弃；新一命中到来时清标志。不采用「收集行号后按文件重建窗口」：实现重、性能差、且 grep-searcher 对重叠窗口只回调一次的语义重建时还要对齐。**实施期探针取证**：重叠窗口（跳过命中的 after 与下一命中 before 交叉）的 kind 归属口径，取证记录随本 change 归档。

**D2 编码探测：GBK 严格解码 + CJK 判定的确定性启发式（实施修订，替代 chardetng 原案）**
逐文件头部（至多 64KB）：BOM 命中或整体合法 UTF-8 → 维持既有口径；否则用 encoding_rs 的 GBK 严格解码（`decode` 的 had_errors 标志），解码无误且含 CJK 字符 → 以 GBK 转码搜索并标注 `encoding: "GBK"`；其余 → 维持 lossy。修订理由：零新增依赖（encoding_rs 已在依赖树）、判定完全确定（chardetng 永远给出一个猜测，「探测失败回落 lossy」的场景无法测试）、GBK 是待办的真实痛点且 GB2312/GBK 子集全覆盖；副作用是大五台/拉丁系非 UTF-8 文件回落 lossy（rg 原口径），可接受。被否：chardetng 全猜测（不可测、易误判）、仅报告不转码（不解决痛点，用户已否）。UTF-16 BOM 与二进制跳过路径不动。

**D3 超时：引擎入参 `timeoutMs` + Instant 检查点自停**
`RawSearchParams` 增加 `timeoutMs`（>0 校验，非法即参数错误），`raw_search` 内以 `Instant` 在检查点比对：walk 每个文件条目 + sink 每次 `begin`/`matched`/`context` 回调。到点置内部 stop，按已收集结果返回并置 `timedOut`。无全局状态、无竞态、FFI 导出面不变——优于「全局取消标志 + 独立 cancel 导出」方案（该方案需要串行化兜底、多 worker 时代还要演进 token，而无收益：MCP 同步调用下唯一想停的人就是 Node 自己，把时限作为入参即可）。检查点之间不打断单文件扫描（软上限），`elapsedMs` 如实回传。

**D4 允许根：服务端两步规范化校验**
第一步词法规范化（解析 `.`/`..`、统一分隔符），与白名单比对——**越界在触碰文件系统之前拒绝**（避免通过错误差异探测白名单外路径的存在性）；第二步白名单内的路径做文件系统规范化（解析符号链接、真实大小写），再比对一次，防白名单内的链接逃逸。Windows 下白名单根与目标路径均以规范化形态比对。错误码 `TOOL_PATH_FORBIDDEN`（TOOL_ 族），未配置/空白名单同码。错误反馈按自纠口径：未配置禁用态的描述含禁用原因、配置文件落位与所需配置项、配置保存后重试即生效三要素，避免 agent 把禁用误判为路径或模式错误而反复重试；越界拒绝的描述附带当前允许根清单（本地工具无泄露面，agent 可自选合法路径重试——被否：只给落位提示，agent 仍需猜清单内容）。禁用态下工具保持注册与可列举（被否：不注册——agent 失去全部自纠线索，连「为什么没有这个工具」都无从问起）。策略在 TS 层实现，引擎与 cabi 不感知。

**D5 配置文件：部署根 `search.json`，缺省模板随构建携带，逐调用热加载**
落位部署根（与 `dist/`、`vendor/` 平级），仓库侧放 `mcp/config/search.json` 模板、构建/部署时同步。字段：`allowRoots`（路径数组，缺省空 = 禁用）、`defaultExcludes`（glob 数组，内置常见编译产物清单）、`timeoutMs`（数值，缺省 20000）。加载失败/缺项不致启动失败，按缺省口径执行。**配置热加载**：每次 rgsearch 调用时读取配置文件（单个小 JSON，成本可忽略），编辑保存即生效、无需重启服务端。理由：禁用态反馈引导「改完重试」，若须重启生效，agent 的反馈链路在重启处断裂（它无法替用户重启）。替代方案（启动时一次性加载）被否。**非法值逐项容错**：单项取值非法回落该项缺省 + stderr 诊断（server-shell 既有通道），不连累其他配置项；allowRoots 条目不校验存在性（用户可能后挂目录），搜索时按规范化比对自然拒绝——被否：非法值使策略整体作废（一个错值连累全部项，排障方向反了）。文件名与落位写入 mcp 侧文档与工具描述说明。

**D6 缺省排除注入：TS 请求组装时并入 glob**
把 `defaultExcludes` 以 `!` 前缀模式追加到调用方 glob 数组（rg Override 排除优先语义，调用方包含模式无法解除排除——需要搜被排除目录时把路径直接指进去，模式相对搜索根匹配即失效，天然逃生口）。单文件形态不注入（与引擎对显式文件参数的口径一致）。引擎不改，rg 语义保持纯净。

**D7 异步执行：搜索专用 worker（实施修订，替代 koffi async 原案）**
实施期取证：`engine.ts` 门面已是「专用 worker 内同步 FFI + 主线程消息往返」形态（rg-kernel-search 落地时引入），主线程本就不被搜索阻塞；真正的阻塞面是**引擎 worker 串行队列**——长搜索会堵住同一 worker 上的文档解析与查询。因此方案定为：复用同一 worker 脚本与消息协议，拉起**搜索专用 worker** 承接 rawSearch（`LogcoreEngine` 内双 worker：引擎 worker 与搜索 worker 各自串行队列）。这天然满足 spec「搜索不阻塞服务端消息处理」，且搜索串行化前提免实现（D3 无跨调用取消标志的前提）；引擎错误 TLS 按线程隔离，搜索线程内调用与错误读取自洽。被否：koffi async 线程池调用约定（与本仓既有 worker 架构相悖，TLS 错误映射也要重审）。契约版本随出参模式新增必填 `timedOut` 递增至 0.6.0（沿 0.5.0 声明面扩展前例，修订原「不递增」判断）。

## Risks / Trade-offs

- [软上限：检查点间单个大文件纯扫描可超出时限] → 文档与描述文案写明软上限口径；`elapsedMs` 如实；日志场景单文件扫描通常远小于时限。
- [chardetng 误判编码] → 仅作用于非 BOM 非 UTF-8 文件（占比小）；命中带编码标注可人工复核；探测失败自动落回 lossy 口径，无正确性风险只有召回差异。
- [koffi async 兼容性未知] → 实施期探针；降级路径 worker_threads 已定，契约不受影响。
- [允许根默认空 = 现有部署 rgsearch 立即禁用] → BREAKING 已在 proposal 声明；部署步骤含模板落位 + 冒烟断言（禁用态与白名单态都验）；回滚走 dist.bak。
- [缺省排除改变既有无 glob 调用的结果面] → 排除清单可配置可清空；描述文案写明缺省排除语义与逃生口。

## Migration Plan

实施于独立 wt；收口后按 §2.7 部署：备份 `dist/` → wt 内 build 同步 → `search.json` 模板落位部署根 → 冒烟（工具清单 + 允许根禁用态/白名单态/超时部分结果/编码标注断言 + 文案显式断言）→ 引擎 dll 同步（debug/release 两档，注明 profile）。用户据需编辑 `allowRoots` 后 rgsearch 恢复可用。回滚：恢复 `dist.bak-YYYYMMDD`。

## Open Questions

（无——探针类未知项已列入 tasks，不改变契约与任务拆分。）
