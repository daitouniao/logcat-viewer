# Proposal

## Why

core 已具备三项 MCP 尚未暴露的能力：`timeRange` 过滤条件（闭区间，端点 `MM-DD HH:MM:SS`）、UTF-16LE/BE 显式编码覆盖（`encodingOverride` 能力语义不变），以及描述符中的 `format` / `columns` / `loadMode` / `sourcePath` 元信息。MCP 当前：`search` / `rows` / `summarize` 的条件判空不识别 `timeRange`，单独按时间过滤会被误判为空条件；`list` 的 `encoding` 枚举只有 `Utf8` / `Gbk`；`list` 输出丢弃描述符的源格式与列结构。补齐这三项即可把 MCP 数据面与 core 对齐，core 零改动。

## What Changes

- **时间区间条件**
  - 条件判空识别 `timeRange`：`from` 或 `to` 至少一个非空即视为有效条件；单独时间区间可用于 `search` / `rows` / `summarize`，不再被误判为空条件。
  - 工具 schema 与描述补充 `timeRange` 端点格式、闭区间与“至少一端”口径；非法端点、起始晚于结束等由引擎拒绝并映射 `TOOL_FAILED`。
- **显式编码扩展**
  - `list` 的 `encoding` 枚举扩展为 `Utf8` / `Gbk` / `Utf16Le` / `Utf16Be`，透传 `options.encoding`。
  - 能力守卫沿用 `encodingOverride`：明确无能力或能力未知时仍返回 `TOOL_ENGINE_UNAVAILABLE`，不静默退化。
- **源描述元信息**
  - `list` 输出新增 `format`、`columns`（`id` / `labelKey` / `width` 有序数组）、`loadMode` 与 `sourcePath`，值取自引擎描述符；缺失时以空值/空数组/`null` 表示，不使打开失败。
  - 工具描述说明新字段用途与取值。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `mcp/log-access`: 「显式路径打开日志文档」编码取值扩展为四个并补充元信息字段；「条件计数查询」把 `crashKinds` 与 `timeRange` 纳入有效条件口径；新增「文档元信息含源描述」需求。
- `mcp/analysis`: 新增「时间区间过滤参与聚合」需求，明确仅时间区间不被判为空条件。

## Impact

- 代码：`mcp/src/tools/search.ts`、`rows.ts`、`summarize.ts`、`export.ts`（共享条件判空与描述；`export` 不接入判空，仅描述补 `timeRange` 口径）、`tools/list.ts`（编码枚举与元信息输出）、`docs/manager.ts`（描述符字段驻留与元信息）、必要时 `contract.ts` / `tool-context.ts` 的共享类型。
- 测试：新增仅时间区间计数/分页/聚合、非法时间区间、UTF-16 显式打开、能力不足、`list` 元信息形状用例；同步描述断言。
- 文档：`docs/TESTING.md` 计数按实际用例更新；README / MCP 工具说明如列出编码或过滤维度需同批修正。
- 部署：MCP `dist/` 从 wt 构建后同步并冒烟；core 与 `vendor/logcore.dll` 不改。
- 对外契约：纯加法；既有 `Utf8` / `Gbk`、既有条件与元信息字段行为不变。

## Out of Scope

- core 时间区间/编码/描述符实现与规范。
- next 的过滤与编码 UI（另立 change）。
- `export` 工具的格式选项（另立 `mcp-export-formats`）。
- 目录/多文件打开、采集态数据面与正则语法扩展。
