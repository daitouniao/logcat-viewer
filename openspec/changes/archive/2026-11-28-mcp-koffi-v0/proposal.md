# Proposal: mcp-koffi-v0

## Why

MCP 服务端壳（`mcp/`）目前只有自述工具 `info`，任何 MCP 客户端都无法通过它读到一条日志数据；而 Rust 引擎（`crates/core` + `crates/cabi`）的索引、过滤与分页能力已随刀0–刀3 全部落地，C# 侧经 P/Invoke 独占使用。重写切片笔记（`openspec/notes/archive/2026-11-20-RUST-CORE-REWRITE-SLICING.md` §4.2）已定案「C# 与 Node.js MCP 共用同一个 dll」的架构，本 change 即刀4 的最小可交付切片（刀4a）：把「MCP 客户端 → Node 薄壳 → koffi → 引擎 dll」这条最难、最不确定的链路先打通，并交付价值密度最高的第一个数据能力。

## What Changes

- **ADDED** `mcp/log-access` 能力：MCP 服务端经共享引擎 dll 打开显式路径的日志文件，返回文档元信息与总行数；按子串条件统计命中行数。
- **ADDED** 新增三个工具：`list`（打开文档并返回元信息与行数）、`search`（仅 `count` 模式：子串过滤 + 命中计数，不返回行文本，空条件拒绝）、`rows`（分页读行：无过滤条件对文档行号翻页、携带过滤条件对命中行集翻页，页大小缺省 500、负起始行支持尾读；返回结构化行记录——行号、级别、进程与线程标识、标签、消息文本等引擎列内容如实透传）。工具名沿用探索稿五工具口径并增补 `rows` 构成长期命名框架（design D6），本切片实现其中三个，`context` / `summarize` / `crashes` 的命名空间由本口径预留。
- **ADDED** Node 侧经 koffi 以 async 形态绑定引擎 dll（沿用重写切片笔记 D4 定案），绑定层覆盖句柄生命周期（打开 / 关闭 / panic 后句柄作废）与懒加载（壳层启动不触碰引擎）。并发调用直接并发、依赖引擎内部锁，前置探针验证。
- **ADDED** 打开过程可干预：转发引擎进度为协议进度通知，处理客户端取消并经引擎取消导出中止打开（不设文件大小硬限，探针不通过则回退大小护栏兜底）。
- **ADDED** 顺带修复：`mcp/package.json` 版本字段为空导致自述工具报告空版本串，本切片填入 `0.1.0` 起步版本并加断言。
- **ADDED** dll 交付链：Rust cdylib 构建产物进入 MCP 工程的运行路径，CI 的 mcp 作业同步扩展。
- **MODIFIED** 无：`mcp/server-shell` 的壳层契约（启动引擎无关、stdout 纪律、退出行为）不变。

## Capabilities

### New Capabilities

- `mcp/log-access`: MCP 客户端经服务端访问日志数据的行为契约——文档会话（显式绝对路径打开、会话内复用、关闭与失效）、元信息与行数查询、子串计数查询、分页读行（全文档行号分页与命中结果集分页）、输出契约（固定英文 JSON、错误码族）与只读边界。

### Modified Capabilities

（无）

## Impact

- **代码**：`mcp/`（新增绑定层与三个工具，`src/tools/` 扩展）；`crates/` 不改——刀0–刀3 已交付的 cabi 面（plan / commit / get_descriptor / row_count / open_query / query_row_count / page / query_page / cancel / close / free 系列）够用，缺口（context 锚点精读、crashes、export）留给后续切片。
- **依赖**：`mcp/package.json` 新增 koffi（Node 对 C ABI dll 的 async 绑定，重写切片笔记 D4 定案，不引入 napi-rs 构建矩阵）。
- **构建 / CI**：CI 的 mcp 作业需要 Rust cdylib 构建或工件传递；本机开发者路径为 `cargo build` → 拷贝产物 → `npm test`。
- **运行时约束**：v0 仅 win-x64（沿用 C12 平台矩阵）；MCP 进程与 GUI 进程对同一文件的读并发安全（只读打开），多 Agent = 多进程实例、索引不共享（既有口径）。
- **无破坏性变更**：现有 `info` 工具与壳层行为不变。
