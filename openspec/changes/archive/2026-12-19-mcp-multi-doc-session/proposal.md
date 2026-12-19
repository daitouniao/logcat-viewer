# Proposal

## Why

MCP 服务端当前是单槽模型：`list` 打开新路径即原子切换驻留文档并释放旧文档，旧 `docId` 随之失效。AI 客户端做「回归前后两份日志对比」「两次崩溃对照」时只能先后打开，后者挤掉前者，同一次会话内无法持有两个文档。

能力待办 C2（多文档会话）与 A5（`close`）已登记，其中 `close` 已随 `mcp-hygiene-close-schema-info` 落地，core 侧支持同一实例多活动源、句柄关闭即释放，前置条件已齐；「单文档驻留无需改」的旧结论（O7 / Q1 偏向丙）由本变更正式推翻。

## What Changes

- **会话多文档驻留**：`list` 打开新路径改为「加入会话」，不再释放既有驻留文档；同路径重复打开仍复用（行为不变）。
- **容量上限与淘汰**：会话同时驻留文档数默认 4，可用配置文件 `maxResidentDocs` 覆盖；达到上限再打开新路径时，按「最久未被使用」淘汰一个文档并释放其引擎句柄，淘汰对调用方静默（不报错），被淘汰文档的标识随之失效。
- **元信息查询返回全部驻留文档**：`list` 不携带路径时返回会话内全部驻留文档（最近打开在前）；携带路径时返回打开后的会话文档列表。每条元信息新增「活跃」标记（会话内恰一条为真）。单文档场景输出与现状逐字段一致，仅多出该布尔字段。
- **`doc` 缺省语义固定**：各文档访问工具省略 `doc` 时作用于最近一次成功打开的文档（活跃文档）；显式引用不存在或已被淘汰的文档标识仍返回 `TOOL_DOC_NOT_FOUND`。
- **`close` 支持按文档关闭**：新增可选 `doc`；省略时只关闭活跃文档、其余保留；显式指定时只关闭该文档；无驻留文档时仍幂等成功。关闭/淘汰某文档 MUST NOT 中断进行中的导出作业（沿用既有「作业持有独立数据引用」口径）。
- **对外的语义级破坏性变更（BREAKING）**：打开新路径不再使旧 `docId` 失效（旧文档持续可用，直至被关闭或淘汰）；`list` 无路径的返回项数不再恒为 0 或 1。旧工具入参形状不变，调用方无需改参。
- **描述面同步**：`list` / `close` 及八个携带 `doc` 的工具（`search` / `rows` / `context` / `marks` / `export` / `crashes` / `summarize`）的描述与 `doc` 字段说明改为多文档口径；MCP README 的单文档语义同步改写；描述断言测试随行为同步更新。
- **契约版本递增**：上述行为语义不兼容变更，按既有口径递增契约版本（`0.8.0` → `0.9.0`），并同步 `info` 自述断言与 README。

**范围外（Non-Goals）**

- 跨文件聚合查询、跨文档时间对齐、并排对比查询（core 查询句柄仍是单文档语义，本变更只解决「多份同时驻留 + 可切换」）。
- 不设「无上限」模式，不提供调用方指定淘汰对象的入参。
- 不新增对比类工具，不改既有工具的入参/出参形状（`close` 仅追加可选 `doc`）。
- 不改 GUI（WinForms）与 Next 宿主的单活动文档模型；两者另受内存约束（列索引 ≈ 0.75×体积）。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `mcp/log-access`：会话内文档的驻留模型由单文档改为多文档（复用、活跃文档、容量淘汰）、无路径元信息查询返回全部驻留文档（含活跃标记）、`close` 支持按文档关闭。
- `mcp/marks`：标记写入的「缺省文档」口径由「当前驻留文档」改为「活跃文档」。
- `mcp/analysis`：崩溃事件清单与统计分布聚合的作用对象由「当前驻留文档」改为「请求作用的文档（缺省为活跃文档）」。
- `mcp/export`：源文件守卫与「源文档零影响」的作用对象改为「请求作用的文档（缺省为活跃文档）」，其余驻留文档不受影响。

## Impact

- **代码**：`mcp/src/docs/manager.ts`（驻留文档集合 + 活跃指针 + LRU + 按标识解析）、`mcp/src/tools/list.ts`（含 `active` 字段）、`mcp/src/tools/close.ts`、`mcp/src/contract.ts`（契约版本 `0.9.0`）、`mcp/src/logcore/config.ts`（`maxResidentDocs` 字段）、`mcp/src/logcore/storage-roots.ts` / `mcp/src/server.ts`（配置透传）、八个带 `doc` 工具的作用对象解析。
- **测试**：`mcp/test/log-access.test.ts`、`close-info.test.ts`、`list-encoding.test.ts`、`tool-schema-surface.test.ts`、`tool-description-sync.test.ts`、`dependencies.test.ts`（契约版本断言），以及多文档新增用例；假引擎夹具需支持多 slot（现状多处固定 `slot: 1`）。
- **依赖/引擎**：无 Rust/core 改动，无新增依赖；沿用既有 `closeAndFree` 句柄释放语义。
- **部署**：属 `mcp/` 变更，按既有约定从 worktree 构建 `dist/` 部署到部署目标并做冒烟断言（工具清单 + 描述文案）。
- **文档**：MCP README（单文档语义、配置项）、`docs/TESTING.md`（用例数联动）、`openspec/notes/2026-12-06-MCP-CAPABILITY-BACKLOG.md` 的 C2 / Q1 状态。
