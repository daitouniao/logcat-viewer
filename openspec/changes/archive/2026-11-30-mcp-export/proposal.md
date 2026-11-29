# Proposal

## Why

MCP 只读面已齐（计数 / 分页 / 上下文 / 标记读全通），但 agent 面对大结果集（如数十万行正则命中）只能分页拉取，没有"落地成文件"的出口。logcore 的查询结果集导出能力已随 `logcore-export` 落地并归档（spec、FFI、异步作业语义全部就绪），MCP 侧零绑定——补一块纯宿主层工作就能让 agent 把查询结果写成文件自行取用，成本最小、价值直接。

## What Changes

- 新增 MCP 工具 `export`：把查询（与 search/rows 共用 filter 形状；**不携带 filter 即导出全量文档**）的结果行原文写入调用方指定的绝对路径文件。
- 绑定引擎导出作业四个 FFI 导出（发起点 / 事件轮询 / 取消 / 释放），作业经既有专用 worker 串行执行。
- 工具调用同步等待作业终态（对齐 open 的装载观察模式），返回终态结果（状态、行数、字节数）；警示事件摘要随结果回显。
- 客户端取消（AbortSignal）传播到作业取消，取消后仍观察到取消终态再返回。
- 受理阶段守卫（非绝对路径、父目录缺失、目标已存在未声明覆盖、目标是源文件、目标非普通文件）由引擎执行，宿主映射为带目标路径字段的错误消息。
- 边界口径：`mcp/log-access` 的只读边界原文即"**在本能力内** SHALL NOT 提供任何写入、导出能力"——导出属新行为域，落独立 capability，log-access 契约零改动。

## Capabilities

### New Capabilities

- `mcp/export`：MCP 客户端经服务端把查询结果集导出为文件的行为契约——工具参数与 filter 口径、受理守卫的错误通道、作业同步等待与客户端取消传播、终态结果形状、警示回显、对源文档的零影响边界。

### Modified Capabilities

（无——log-access 的只读边界已把导出显式划出本能力，导出行为不触及读面契约。）

## Impact

- `mcp/`：`src/logcore/binding.ts`（四个新 FFI 绑定 + 作业句柄槽位）、`engine-worker.ts` / `engine.ts`（新操作分发）、`src/docs/manager.ts`（导出编排：开查询 → 发起 → 释放查询 → 轮询终态 → 释放作业）、`src/tools/export.ts`（新工具 + schema）、`server.ts`（注册）；测试 `log-access.test.ts` 或新增测试文件。
- 引擎（crates/）零改动；无新依赖。
- 工具清单从 5 件变 6 件，`server.test.ts` / `e2e.test.ts` 的精确清单断言需同步。
