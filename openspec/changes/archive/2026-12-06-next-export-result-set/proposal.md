# Proposal

## Why

core 已归档 `logcore-export-formats` 与异步作业契约：`logcore_query_export_with_options` 支持 `Text` / `Csv` / `Json`、列选择与 gzip，`logcore_export_poll_events` / `logcore_export_cancel` / `logcore_export_free` 提供进度、取消与释放。next 已封装 `LogcoreExportJob`，但 App 零引用；现有导出只有「标记行」「选择行」两个入口，且由宿主分页拼装，无法导出当前过滤结果集，也没有格式/列/压缩选项。补齐这一入口即把 next 的导出面对齐 core。

## What Changes

- **新导出入口**
  - 新增「导出当前结果集」：过滤生效时导出命中结果集，无过滤时导出整份文档；均按文档行号升序。
  - 触发时刻生成结果集快照，导出期间过滤、标记、选择或追加行变化不影响本次内容。
- **导出选项**
  - 选项对话框提供 `format`（`Text` 默认 / `Csv` / `Json`）、`columns`（结构化格式可选列）与 `gzip`；`Text` 不接受列选择。
  - 默认文件名按源文件名 + 范围后缀生成，扩展名随格式变化，gzip 追加 `.gz`；保存对话框保持既有覆盖确认语义。
- **core 作业接线**
  - `Next.Interop` 绑定 `logcore_query_export_with_options`，`LogcoreQuery` 增加带选项的导出方法并返回 `LogcoreExportJob`。
  - 结果集导出统一走 core 作业：完成、进度、警示、取消与原子替换由引擎承担；界面展示进度并可取消。
- **门控**
  - 未打开文档、装载渐进、采集中或导出进行中时三个导出入口均置灰；导出进行中同时置灰打开与过滤入口。
  - 旧引擎缺少 `exportFormats` 能力时仅保留文本导出，结构化与 gzip 选项不可用，不静默降级。
- **保持不变**
  - 「导出标记行」「导出选择行」的范围、宿主分页取数与内容口径不变；本次不迁移这两个入口到 core 作业。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `next/export-rows`: 「导出入口与门控」扩展为三个入口；新增「当前结果集导出范围与内容」「导出格式、列选择与压缩」两项需求。

## Impact

- 代码：`logcat-next/Next.Interop/LogcoreLibrary.cs`、`LogcoreQuery.cs`、新增导出选项模型；`Next.App` 导出服务、选项对话框、菜单与门控、状态栏进度/取消、本地化文本。
- 测试：新增结果集范围、选项透传、格式/列/gzip、门控、取消与旧引擎降级用例；同步导出相关现有用例。
- 文档：`docs/TESTING.md` 计数按实际用例更新；README 导出说明如涉及入口数量需同批修正。
- 对外契约：纯加法；既有两个导出入口行为不变。

## Out of Scope

- 把「导出标记行」「导出选择行」迁移到 core 导出作业。
- 跨文件导出、导出编码/BOM、除 gzip 外的压缩格式。
- 列宽或导出列选择持久化。
- MCP 导出格式接入与 core 导出实现。
