# Design

## Context

- core `FilterExpr` 已支持 `timeRange`（`{from?, to?}`，`MM-DD HH:MM:SS`，闭区间，至少一端，跨年/倒序拒绝）与 `crashKinds`（0–3）。
- MCP 的 `search` / `rows` / `summarize` 共用一个「是否含有效条件」判断；该判断只识别数组列、带 `values` 的对象列与 `markedOnly`，`timeRange` 对象没有 `values`，因此单独时间区间会被误判为空条件。`export` 不使用该判空（空条件即全量），判空改动不影响它，但描述需同批补 `timeRange` 口径（见 D5）。
- core 编码轴已扩展为 `Utf8` / `Gbk` / `Utf16Le` / `Utf16Be`；MCP `list` 的枚举与描述仍只有前两者；能力标识 `encodingOverride` 语义不变。
- core 描述符已返回 `format` / `columns` / `loadMode` / `sourcePath`；MCP 打开时只保存 `format`，`list` 输出未包含这些字段。

## Goals / Non-Goals

**Goals:**

- 修复仅时间区间被误判为空条件的宿主缺陷，并补齐描述与取值域。
- 暴露 UTF-16LE/BE 显式编码，保持能力守卫。
- 暴露描述符的源格式、列结构、装载模式与源路径。

**Non-Goals:**

- 不改 core、不新增过滤维度、不改变空条件对 `export` 的恒等语义。
- 不改 next 的过滤/编码 UI。
- 不增加采集态数据面或目录打开。

## Decisions

**D1 抽出共享条件判空函数。** 把 `hasValidCondition` / 空条件判断从 `search.ts` 抽到共享模块（如 `src/tools/filter-condition.ts`），`search` / `rows` / `summarize` 共用；`export` 保持不调用该函数。判空新增两类有效项：`crashKinds` 作为数组列（既有数组分支已覆盖，但需在描述与测试中固化）；`timeRange` 的 `from` 或 `to` 至少一个非空字符串。仅两端都空或都缺省的 `timeRange` 视为未启用：宿主判空先行以 `TOOL_FAILED` 拒绝（无其他有效条件时），与引擎对无边界区间的拒绝殊途同归，错误码一致。

**D2 时间区间只做形状识别，语义交引擎。** 宿主不重复校验 `MM-DD HH:MM:SS`、倒序或跨年；原样透传，引擎拒绝时映射 `TOOL_FAILED` 并保留字段归属。这样与 `mcp/log-access` 的「原样透传、不做形状改写」一致，避免两套校验口径。

**D3 编码枚举扩展但能力语义不变。** `list` 的 `encoding` 枚举与 TypeScript 类型扩展为四值；`options.encoding` 原样透传；打开前仍经 `encodingOverrideCapability` 三态守卫。`Utf16Le` / `Utf16Be` 不需要新能力标识。

**D4 描述符字段驻留而非二次读取。** `buildDoc` 已取一次描述符，把 `format` / `columns` / `loadMode` / `sourcePath` 保存到 `ResidentDoc`，`metaOf` 与 `DocMeta` 透出；缺失时分别回退为 `''` / `[]` / `''` / `null`。不新增引擎调用，避免 `list` 时句柄已关闭或重建导致的不一致。

**D5 输出 schema 与工具描述同步。** `listOutputSchema` 增加四个字段；`list` 描述说明编码四值、列结构与 `sourcePath` 用途。`search` / `rows` / `summarize` 的描述补 `timeRange` 端点格式、闭区间与「至少一端」；`crashKinds` 明确 0–3。`export` 不接入判空、行为不变，但描述同步补 `timeRange` 口径（纯文案对齐，避免描述与功能漂移）。描述断言与 schema 断言同批更新。

**D6 兼容性。** 新增字段与枚举值均为加法；既有只读路径、错误码与响应字段不变；不升级 npm 版本（无新依赖）。

## Risks / Trade-offs

- `timeRange` 端点格式错误在引擎侧才暴露：错误信息仍带字段归属，可接受；宿主预先校验会与 core 规则重复。
- 描述符字段驻留增加少量内存：每文档四个字段，可忽略。
- UTF-16 显式覆盖依赖同一 `encodingOverride` 能力：旧引擎即使枚举被扩展也会被能力守卫拒绝，不会静默错读。

## Testing

- 条件判空：仅 `timeRange` 的 `search` / `rows` / `summarize` 放行；两端为空仍按空条件拒绝；`export` 空条件仍为全量。
- 时间区间：闭区间边界、单端、与列条件相交、非法端点/倒序映射 `TOOL_FAILED`。
- 编码：`Utf16Le` / `Utf16Be` 透传并返回描述符编码；能力缺失/未知仍拒绝；`Utf8` / `Gbk` 回归。
- 元信息：logcat 六列、DLT 十一列、`loadMode`、`sourcePath`；字段缺失回退不失败。
- 描述：`list` 四值与新字段，`search` / `rows` / `summarize` / `export` 的 `timeRange` / `crashKinds` 关键句。
