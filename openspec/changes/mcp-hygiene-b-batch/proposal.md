# Proposal

## Why

两项 MCP 卫生项让客户端（尤其模型客户端）无法自我纠正：一是过滤条件里的对象列被传成裸数组时（如 `{"pids":[123]}`），服务端把形状错误透传给引擎，只得到不含形状说明的泛化拒绝；二是 `marks` 的 `written` 在对已标记行重复标记时仍报 `1`，与「幂等、标记总数不变」自相矛盾，客户端会误判本次调用真的产生了变更。两项都在工具返回面上误导调用方，且都属纯服务端行为，与引擎无关，适合一次收口。

## What Changes

- **过滤条件容器形状前置校验**：凡接受共享过滤条件的入口（条件计数查询、分页读行、统计聚合、标记的按条件批量动作、导出），在触碰引擎前逐列校验容器形状——对象列（`pids` / `tids` / `tags` / `sessions` / `messageCounters` / `noars` / `ecus` / `apids` / `ctids` / `types` / `subtypes` / `msg`）的值必须是对象（如 `{"values":[...]}`），传裸数组、字符串、数字、布尔或 `null` 时以参数错误拒绝，错误描述 SHALL 点名列名、给出期望形状与一条正确示例；数组列（`levels` / `minutes` / `crashKinds`）必须是数组；`timeRange` 必须是对象、`markedOnly` 必须是布尔——后两者现被误报为「空条件被拒绝」。
- **未知顶层列名提示**：顶层键不属已知集合（如拼成 `pid`）时由宿主拒绝并点明该键、列出可用列名，不再落到引擎的泛化 `invalid argument: filter`；嵌套键与 `values` 元素级校验仍交引擎，拒绝原因原样保留。
- **过滤条件 schema 消除副本**：`rows` / `summarize` 各自复制的过滤条件 schema 统一复用 `search` 中既有的共享 schema，保证补丁只落一处。
- **`marks` 的 `written` 改为实际变更行数**（**BREAKING**：结果语义变更）：单行、区间、按条件三条路径统一为「本次真实发生状态变化的行数」，等于动作前后标记总数的差值——重复标记已标记行、重复取消未标记行返回 `0` 且 `markedCount` 不变；对已部分标记的区间或命中集，只计新增（或移除）的行数。清空与导航动作仍不携带该值。
- **契约版本递增**（**BREAKING**）：按壳层契约口径，`written` 语义不兼容变更使 `CONTRACT_VERSION` 由 `0.9.0` 递增至 `0.10.0`，同步 `info` 自述断言。
- 同步对外描述面：五个工具的描述与字段注释、`mcp/README.md` 新增「`marks` 写入返回值语义」小节，并补齐对应描述断言测试。

非目标（out of scope）：

- 不改引擎 C ABI、不改 Rust 解码/过滤实现，不新增 `mark_bits` 之外的引擎调用。
- 不新增过滤维度、不改错误码集合（形状错误仍取 `TOOL_FAILED`）、不改幂等行为本身。
- 不改变导出「空条件即全量」的既有口径，也不给导出新增空条件拒绝。
- 不在宿主重复实现取值级校验（越界、非法正则、嵌套键校验仍归引擎）。
- 不处理 rgsearch 配置被升级覆盖那条待办（另行立 change）。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `mcp/log-access`: 新增「过滤条件的容器形状校验」与「过滤条件的未知列名提示」两条需求——容器形态与顶层列名在宿主侧拒绝并点明列名、期望形状与示例，不再透传引擎；原「条件计数查询」需求不改，形状合规条件的透传与取值级校验口径保持不变。
- `mcp/marks`: 标记写入的结果值 `written` 由「本次目标行数」改为「本次实际发生状态变化的行数」，并补幂等、部分已标记区间与部分已标记命中集的取值场景。
- `mcp/export`: 导出参数口径补「过滤条件形状与列名按条件计数查询同口径前置拒绝，且不产生作业与文件」。
- `mcp/analysis`: 新增「聚合入口的过滤条件形状校验」，明确该入口沿用共享口径并保留空条件拒绝的既有文案。

## Impact

- 代码：`mcp/src/tools/filter-condition.ts`（新增共享形状与列名校验）、`mcp/src/tools/search.ts`（共享 schema 保持单点定义）、`rows.ts` / `summarize.ts`（改用共享 schema 并接入校验）、`marks.ts` / `export.ts`（接入校验与描述文案）、`mcp/src/docs/manager.ts`（单行 `marksWrite` 与两条批量路径的 `written` 计算）、`mcp/src/contract.ts`（契约版本注释与常量）。
- 测试：`mcp/test/marks.test.ts`（`written` 断言改口径）、`filter-contract-align.test.ts` / `log-access.test.ts` / `export.test.ts` / `analysis.test.ts`（形状与未知列拒绝用例）、`contract.test.ts` / `server.test.ts` / `engine-parity.test.ts` / `e2e.test.ts`（契约版本断言）、`tool-description-sync.test.ts` / `tool-schema-surface.test.ts`（描述断言）。
- 描述面：`mcp/README.md` 新增 `marks` 写入返回值语义小节。
- 部署：属 mcp 变更，按仓库规程从 worktree 构建产物部署到部署根，扩展 `mcp/dev/smoke-deploy.mjs` 的断言并跑通冒烟（工具清单 + 形状/未知列错误文案 + 重复标记 `written:0` 且 `markedCount` 不变），部署通过方可合入与归档。
