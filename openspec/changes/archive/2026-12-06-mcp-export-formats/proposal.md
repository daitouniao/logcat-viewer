# Proposal

## Why

core 已归档 `logcore-export-formats`：新导出入口 `logcore_query_export_with_options` 支持 `Text` / `Csv` / `Json` 三种格式、声明列的有序子集与 gzip，且 ABI 能力集新增 `exportFormats`。MCP `export` 仍只调用旧 `queryExport`，agent 只能拿到记录原文文本；需要结构化交付时只能再分页拉行自行拼装，大结果集的压缩也只能由调用方另做。补齐宿主接线即可对齐 core，引擎零改动。

## What Changes

- **绑定新导出入口**
  - `binding` 增加 `logcore_query_export_with_options` 绑定与 `queryExportWithOptions` 作业句柄路径；保留旧 `queryExport` 作为默认文本路径。
  - 经 `logcore_abi_info` 读取 `exportFormats` 能力，作为新选项的可用性守卫；能力缺失或无法确认时，携带非默认选项的请求拒绝，不静默降级。
- **`export` 工具参数**
  - 新增可选 `format`（`Text` 默认 / `Csv` / `Json`）、`columns`（该源格式声明列标识的有序子集）与 `gzip`（布尔，默认 false）。
  - 既有 `path` / `overwrite` / `filter` 参数与同步等待、客户端取消、警示回显、原子写盘语义不变。
  - 成功结果回显实际 `format` 与 `gzip`，便于调用方确认落盘形态。
- **默认路径兼容**
  - 不携带任一非默认选项时继续走旧 `queryExport`，输出与现版本逐字节一致。
  - `Text` 携带 `columns`、未知/重复/空列选择、非法格式等由引擎按参数错误拒绝，宿主映射为 `TOOL_FAILED` 并保留字段归属。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `mcp/export`: 新增「导出格式、列选择与压缩选项」需求；既有导出参数、受理守卫、同步等待、终态结果与警示口径保持不变。

## Impact

- 代码：`mcp/src/logcore/binding.ts`（新 ABI 绑定、作业句柄与 `exportFormats` 能力查询）、`mcp/src/logcore/engine-worker.ts` / `engine.ts`（操作分发）、`mcp/src/docs/manager.ts`（导出选项编排与默认路径选择）、`mcp/src/tools/export.ts`（schema、描述、结果回显）、`mcp/src/server.ts`（如需注册面调整）。
- 测试：新增格式/列选择/gzip/能力不足/默认文本回归用例；同步工具描述断言。
- 对外契约：纯加法；省略新参数的调用方行为不变。
- 部署：MCP `dist/` 从 wt 构建后同步到部署目标并冒烟；core 与 `vendor/logcore.dll` 不改。

## Out of Scope

- MCP 时间区间条件、UTF-16 显式编码与 `list` 元信息字段（另立 `mcp-core-alignment`）。
- next 导出 UI 与整结果集导出（另立 `next-export-result-set`）。
- core 导出实现、新格式、新压缩算法与除 UTF-8 外的输出编码。
- 异步作业工具面与跨调用作业驻留。
