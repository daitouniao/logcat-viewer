# Design

## Context

core 已归档的 `logcore-export-formats` 提供：

- 新 C ABI `logcore_query_export_with_options(query, requestJson, outJob)`，请求 JSON 字段 `path` / `overwrite` / `format` / `columns` / `gzip`，缺省等价旧入口。
- 格式取值 `Text` / `Csv` / `Json`；`columns` 为源格式声明列标识的有序子集；`gzip` 对最终输出流压缩；完成事件字节数为压缩后大小。
- ABI 能力集新增 `exportFormats`，`abi_info` 已可读取。
- 旧入口 `logcore_query_export` 与既有作业事件/取消/释放语义保持不变。

MCP 现状：`binding.ts` 只绑定旧入口；`manager.export` 开查询后走旧入口并轮询终态；`export` 工具只有 `path` / `overwrite` / `filter`。能力探测已有 `abiInfo` 通道（`encodingOverride` 已用同一模式）。

## Goals / Non-Goals

**Goals:**

- 把 core 的结构化导出与 gzip 能力暴露给 MCP 调用方。
- 默认调用保持旧路径与逐字节一致输出。
- 选项能力不足时明确拒绝，不静默降级。
- 工具 schema 与描述和实际能力一致。

**Non-Goals:**

- 不改 core、不新增格式、不做异步作业工具面。
- 不改既有同步等待、取消传播、警示回显与原子写盘口径。
- 不处理 MCP 时间区间、编码或 `list` 元信息（另立 change）。

## Decisions

**D1 按选项是否出现选择入口。** 仅当 `format` 非 `Text`、`columns` 字段出现（含空数组）或 `gzip` 为 true 时调用新 ABI；其余继续调用旧 `queryExport`。判据是字段出现而非内容非空：空列选择须交由引擎按空集合拒绝，不得因「非空」判据静默落入默认文本路径。理由：默认文本路径必须与旧版本逐字节一致，旧入口已由既有测试锁定；新入口作为可选增强。

**D2 能力守卫采用与显式编码相同的三态口径。** 读取 `abiInfo` 的 `exportFormats`：有能力则允许；明确无能力则拒绝；`abiInfo` 缺失或解析失败（能力未知）也拒绝。仅在携带非默认选项时检查；默认文本路径不依赖能力集。错误码 `TOOL_ENGINE_UNAVAILABLE`。

**D3 列标识不在宿主白名单校验。** `columns` 原样透传，由引擎按源格式声明列校验未知/重复/空集合与 `Text` 携带列选择。宿主负责把 `InvalidArg` 的字段归属映射到 `TOOL_FAILED` 描述，避免宿主与引擎两套口径。

**D4 成功结果回显格式与压缩标记。** 结果增加 `format` 与 `gzip`，缺省路径回显 `Text` / false；既有 `path`、`rows`、`bytes`、`warnings`、耗时字段保持不变。警示阈值仍由 core 固定并经事件回显。

**D5 作业生命周期与默认路径共用。** 新入口复用既有 `export` 槽位与轮询循环：受理 → 释放查询 → 轮询终态 → 释放作业；异常路径 finally 兜底。取消、失败、完成事件口径不变。

**D6 schema 与描述同步。** `format` 用枚举，`columns` 用字符串数组，`gzip` 缺省 false；描述写明 `Text` 不接受 `columns`、`columns` 取值即 `list` 元信息返回的声明列标识（`columns[].id`）、非默认选项需要 `exportFormats` 能力，并给出一组 CSV + gzip 示例。描述断言与 schema 断言同批更新。

**D7 不升级 npm 版本。** 无新依赖，沿用既有发版节奏。

## Risks / Trade-offs

- 旧引擎配新宿主：默认路径可用，结构化选项被明确拒绝；这是刻意选择，避免旧引擎忽略字段导致静默错误输出。
- 列选择错误只在引擎侧暴露：错误文案可能不如宿主预校验具体；但避免两套校验口径漂移，且引擎已按字段名拒绝。
- gzip 结果字节数口径变化：完成事件已是压缩后字节数，既有结果字段无需换算。

## Testing

- 默认路径：无新参数导出结果与旧路径逐字节一致，回显 `Text` / false。
- 结构化：CSV 列选择顺序、JSON Lines 形状、gzip 解压后内容与未压缩一致。
- 能力：`exportFormats` 缺失 / `abiInfo` 不可用时非默认选项拒绝，默认路径仍可用。
- 错误：未知列、重复列、空列、`Text` 携带列选择均映射 `TOOL_FAILED` 且保留字段。
- 生命周期：取消与失败不残留目标/临时文件；成功释放全部槽位。
- 描述：`export` schema 与描述含新参数及能力守卫关键句。
