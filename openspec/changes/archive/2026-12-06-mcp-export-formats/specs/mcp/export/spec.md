# Spec Delta

## ADDED Requirements

### Requirement: 导出格式、列选择与压缩选项

`export` 工具 SHALL 在既有 `path` / `overwrite` / `filter` 参数之外接受可选 `format`（`Text` 缺省 / `Csv` / `Json`）、`columns`（该源格式声明列标识的有序子集，列标识即 `list` 元信息返回的 `columns[].id`）与 `gzip`（布尔，缺省 false）。未携带任一非默认选项时 SHALL 沿用旧导出入口并保持默认文本输出逐字节不变；携带非默认选项时 SHALL 透传 core 新导出入口。引擎按参数错误拒绝非法格式、`Text` 携带列选择、未知/重复/空列选择时，宿主 SHALL 映射为 `TOOL_FAILED` 并保留字段归属。运行中引擎未声明 `exportFormats` 能力、或能力自省不可用导致无法确认时，携带非默认选项的请求 MUST 返回 `TOOL_ENGINE_UNAVAILABLE`，MUST NOT 静默退化为默认文本导出。成功结果 SHALL 回显实际 `format` 与 `gzip`。

#### Scenario: CSV 列选择与 gzip 导出

- **GIVEN** 会话内已打开一个声明 `time` / `level` / `message` 列的日志文档
- **WHEN** 客户端以 `format:"Csv"`、`columns:["time","message"]` 与 `gzip:true` 发起导出
- **THEN** 导出成功，结果回显 `format:"Csv"` 与 `gzip:true`，解压后文件含且仅含这两列，顺序与声明一致

#### Scenario: JSON Lines 导出

- **GIVEN** 会话内已打开一个日志文档
- **WHEN** 客户端以 `format:"Json"` 发起导出
- **THEN** 导出成功，文件每行一个 JSON 对象，键与该源格式声明列一致

#### Scenario: 默认文本路径不变

- **GIVEN** 会话内已打开一个日志文档
- **WHEN** 客户端不携带 `format` / `columns` / `gzip` 发起导出
- **THEN** 导出成功，结果回显 `format:"Text"` 与 `gzip:false`，文件内容与旧导出路径逐字节一致

#### Scenario: 引擎能力不足时拒绝非默认选项

- **GIVEN** 所加载引擎的 ABI 能力集不含 `exportFormats`，或能力自省不可用
- **WHEN** 客户端携带 `format:"Csv"` 或 `gzip:true` 发起导出
- **THEN** 返回错误码 `TOOL_ENGINE_UNAVAILABLE` 的错误结果，不产生作业与目标文件

#### Scenario: 非法选项映射为参数错误

- **GIVEN** 会话内已打开一个日志文档
- **WHEN** 客户端以 `format:"Text"` 携带 `columns`，或以未知列标识发起结构化导出
- **THEN** 返回错误码 `TOOL_FAILED` 的错误结果，描述保留引擎字段归属，不产生作业与目标文件

#### Scenario: 重复或空列选择被拒

- **GIVEN** 会话内已打开一个日志文档
- **WHEN** 客户端以重复列标识发起结构化导出，或携带空列数组发起导出
- **THEN** 返回错误码 `TOOL_FAILED` 的错误结果，描述保留引擎字段归属，不产生作业与目标文件

#### Scenario: 工具描述与参数一致

- **GIVEN** 客户端读取 `export` 工具定义
- **WHEN** 检查入参 schema 与描述
- **THEN** `format` 枚举、`columns` 语义（含取值来源为 `list` 元信息的声明列标识）与 `gzip` 缺省值均有说明，并写明能力不足时拒绝非默认选项

## MODIFIED Requirements

### Requirement: 导出内容与查询口径一致

文本格式（缺省）下，导出文件 SHALL 按结果集升序逐条包含记录原文，每条后一个换行符，不含行号列、页头或其它服务端附加内容；同一条件导出的文件内容与按相同条件分页读取的记录原文 SHALL 一致，且重复导出同一结果集 SHALL 得到相同字节内容。结构化格式（`Csv` / `Json`）的导出内容、列选择与压缩口径见「导出格式、列选择与压缩选项」。

#### Scenario: 导出与分页原文一致

- **GIVEN** 某过滤条件的结果集可分页读取
- **WHEN** 以文本格式（缺省）导出该结果集并逐页读取同一结果集
- **THEN** 导出文件中各行原文与分页读取的对应记录原文逐字节一致

#### Scenario: 重复导出字节一致

- **GIVEN** 同一文档与同一过滤条件
- **WHEN** 先后发起两次导出到不同目标路径
- **THEN** 两个目标文件字节内容一致
