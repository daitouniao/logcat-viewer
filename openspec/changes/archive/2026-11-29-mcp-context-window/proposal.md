# Proposal

## Why

AI 客户端按关键词检索命中后，必然要看命中行的前后原文才能理解上下文（崩溃堆栈、异常的前因后果）。当前工具面下这需要多轮往返：先 `search` 计数、再 `rows` 按 filter 定位命中行号、再换算锚点用 `rows` 翻页两次（前窗、后窗），每轮都是一次工具调用与一次引擎往返。一个以行为锚点一次取前后 N 行的 `context` 工具把这条最高频路径收敛为一次调用，且引擎侧零改动（`query_page` 起点任意，窗口读取纯属服务端参数换算）。

## What Changes

- MCP 服务端新增 `context` 工具：以锚点行号（1 基）取前后 N 行原始行，窗口在文档边界自动收缩；行记录形状、截断标记、页大小上限等沿用既有「分页读行」口径。
- 输入含 `doc`（缺省驻留文档）、`anchor`（必填）、`before` / `after`（各有缺省与上限）；输出含窗口行记录序列、实际返回的窗口起止行号与查询概况。
- 窗口读取只读、不新增写入面；引擎不可用降级、文档会话生命周期均沿用 `mcp/log-access` 既有约束。
- spec 层面为 `mcp/log-access` 新增一条「上下文窗口读取」需求（ADDED），既有需求不变。

### 非目标（out of scope）

- 同 tag / 同 pid / 同 tid 的邻近限定过滤（合并稿建议的窗口本地过滤）——AI 拿到窗口行后可自行过滤，v1 不加参数；
- 时间点 / 时间窗作为锚点（依赖时间列语义梳理）；
- 按 filter 自动定位多锚点、多窗口批量读取；
- 崩溃清单、统计聚合、标记暴露等其他 MCP 能力（另行立项）。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `mcp/log-access`: 新增「上下文窗口读取」需求——以锚点行号取前后 N 行原文窗口的行为契约（锚点校验、边界收缩、窗口行记录形状、缺省与上限、错误通道），与既有「分页读行」同属数据访问对外契约，不新建 capability。

## Impact

- `mcp/`（Node 服务端）：新增 `src/tools/context.ts` 工具并在服务端注册；`src/docs/manager.ts` 复用既有 `page` 读取路径（预计仅参数换算，无引擎 FFI 变更）。
- `crates/core`（Rust 引擎）：无改动（`query_page` 已支持任意起点）。
- `mcp/test/`：新增 context 工具契约用例与引擎端到端用例（dll 门控）。
- 工具描述与 README 的工具清单同步更新。
