# Proposal

## Why

core 引擎已落地三项 MCP 未接通的能力：标记写（`mark` / `unmark` / `clear_marks`）、标记导航（`next_mark` / `prev_mark`）与查询结果集定位（`query_resolve`）。当前 MCP 客户端只能读标记（`markedOnly` 过滤 + 行记录标记状态），不能写标记，也不能在标记行之间跳转或在过滤结果集中定位锚点——AI 会话对标记的使用是"只读半条腿"，引擎能力与工具面不对齐。本次补齐三个纯宿主侧绑定，不动引擎。

## What Changes

- 新增 `marks` 工具：以 action 参数承载标记写入（标记单行 / 取消单行 / 清空全部）与标记导航（上一 / 下一标记行），行号口径、错误通道与既有点查工具一致。
- `search` 工具新增 `resolve` 模式：在既有过滤条件的结果集中定位距锚点行最近的结果行，补齐"先计数、再定位、后翻页"链路的中间一环。
- `mcp/log-access` 两处 `markedOnly` 命中集语义从"文档打开时恢复的标记行集"更新为"文档当前标记集"（含打开恢复与会话内标记变更）；相关工具描述中"服务端从不写标记"的表述随之更新。
- 引擎侧（crates/core、crates/cabi）零改动；本次全部为宿主侧绑定与工具封装。

## Capabilities

### New Capabilities

- `mcp/marks`: MCP 客户端对已打开文档标记集的写入与导航契约——单行标记 / 取消 / 清空、标记行间导航、当前标记数回报、参数校验与错误通道、幂等语义、会话内可见性。

### Modified Capabilities

- `mcp/log-access`: `markedOnly` 命中集来源从"打开时恢复的标记行集"改为"文档当前标记集"（分页读行与条件计数查询两处）；新增"查询结果集定位"需求（`search` 的 `resolve` 模式）。

## Impact

- `mcp/src/logcore/binding.ts`：补绑 6 个引擎导出（`logcore_mark` / `logcore_unmark` / `logcore_clear_marks` / `logcore_next_mark` / `logcore_prev_mark` / `logcore_query_resolve`）。
- `mcp/src/tools/`：新增 `marks.ts`；`search.ts` 增 `resolve` 模式并更新工具描述。
- 测试：`npm test` 基线 153 条（mcp-export 归档后口径），新增契约单测与引擎在位时的 e2e；C# 侧与引擎侧测试不受影响。
- 规范：归档后 `openspec/specs/mcp/` 新增 `marks/` capability，`log-access` 两处需求更新。

## Out of Scope

- 批量标记（区间或多行列表一次写入）——引擎导出为单行口径，批量写留待后续单独决策。
- 标记导航与上下文窗口的联动（导航命中后自动带窗口）。
- `logcore_feed` / `stop` 追加模式与 `logcore_startup_maintain` 的 MCP 接入。
- 聚合类工具（summarize / crashes 概览）——core 侧聚合器尚不存在，另行立项。
- `list` 元信息中 `markedCount` 的快照语义（保持"打开时恢复数"不变，当前实时值经 `marks` 工具结果回报）。
