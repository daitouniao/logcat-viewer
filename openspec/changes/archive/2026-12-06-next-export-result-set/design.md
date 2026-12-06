# Design

## Context

- core 已提供 `logcore_query_export_with_options`（请求 JSON：`path` / `overwrite` / `format` / `columns` / `gzip`）与既有作业事件 `logcore_export_poll_events` / `logcore_export_cancel` / `logcore_export_free`。
- next 已绑定旧 `logcore_query_export` 与 `LogcoreExportJob`（轮询、取消、释放），但 App 未引用；现有「导出标记行」「导出选择行」由 `RowSetExporter` 分页拼装，与 core 作业无关。
- 过滤生效时由查询句柄承载命中集；无过滤时可通过空条件查询得到恒等结果集（core 既有语义）。
- 采集态查询不可导出，且采集进行中既有导出入口全部置灰。
- 新导出符号与 `exportFormats` 能力同期引入，符号是否存在足以判断引擎是否支持新选项。

## Goals / Non-Goals

**Goals:**

- 新增「导出当前结果集」入口，覆盖过滤结果与整份文档。
- 暴露 core 的格式、列选择与 gzip 选项。
- 用 core 作业承载进度、取消与原子替换。
- 旧引擎保留文本导出，结构化选项不可用。

**Non-Goals:**

- 不迁移「导出标记行」「导出选择行」到 core 作业。
- 不做跨文件导出、导出编码/BOM、列选择持久化。
- 不新增 core ABI。

## Decisions

**D1 结果集来源：有过滤用现查询，无过滤开空条件查询。** 过滤生效时复用当前 `LogcoreQuery` 的命中集；无过滤时对源句柄开 `{}` 查询取得全量行。两者都在导出受理后立即释放临时查询（core 作业持结果快照，源与查询关闭不影响导出）；当前过滤查询由控制器持有，不由导出服务释放。

**D2 新符号按可选导出解析。** `Next.Interop` 对 `logcore_query_export_with_options` 使用可选解析：存在则暴露 `SupportsExportFormats` 与 `ExportWithOptions`，缺失时 `SupportsExportFormats=false`，旧 `Export` 仍可用。这样旧引擎不会被新增必需符号打断。

**D3 统一走 `LogcoreExportJob`。** 导出服务持有作业句柄，用 UI 定时器轮询事件：`progress` 更新状态栏，`warning` 汇总，`done` / `cancelled` / `error` 进入终态；取消调用 `logcore_export_cancel`，终态后 `logcore_export_free`。完成反馈行数与目标路径，失败/取消按既有反馈口径显示。

**D4 选项对话框在保存对话框之前。** 用户先选格式/列/gzip，再选目标路径；任一步取消都不产生文件。`Text` 下禁用列选择；结构化格式默认全选声明列；gzip 独立勾选。默认文件名：源文件名 + `_result`（有过滤时 `_filtered`；「仅看标记」开启亦视为有过滤，与 D1 的结果集来源一致），扩展名 `.txt` / `.csv` / `.json`，gzip 追加 `.gz`。

**D5 列清单取当前文档描述符。** 列标识、标签与宽度来自 `LogcoreDescriptor`，展示本地化列名；提交时按用户勾选顺序生成 `columns`。旧引擎或 `Text` 不提交 `columns`。

**D6 门控复用既有导出状态。** 新增 `IsExporting` 覆盖三个入口；导出进行中禁用打开、过滤输入与「仅看标记」，终态恢复。装载渐进、采集中、未打开文档时三个入口均不可用。

**D7 标记/选择导出保持原实现。** `RowSetExporter` 继续承担这两条路径；本次只新增结果集导出，避免同时改动取数与进度模型造成回归。

**D8 错误映射本地化。** 引擎 `InvalidArg` 字段（path/format/columns/gzip）映射为对应本地化提示；结构化选项在旧引擎下不出现，不产生“导出后才发现不支持”的路径。

## Risks / Trade-offs

- 无过滤时多开一次空条件查询：开销与一次过滤查询同量级，受理后立即释放，可接受。
- 列选择 UI 增加一次交互：默认全选并记忆本次选择，用户可直接确认；不持久化，避免设置面膨胀。
- 旧引擎只支持文本：与 core 能力边界一致，且不静默忽略选项。

## Testing

- 结果集：有过滤导出命中集、无过滤导出全量、快照不随过滤变化、空结果集。
- 选项：Text 默认逐字节一致、CSV/JSON 列选择与顺序、gzip 解压一致、Text 禁用列选择。
- 生命周期：进度事件、取消不留产物、失败保留原目标、终态释放作业。
- 门控：未打开/装载/采集/导出中三入口状态；导出中过滤与打开禁用。
- 旧引擎：新符号缺失时仅文本可用，结构化入口不可见。
