# Proposal

## Why

DLT 源的时间戳列只显示两位小数（形如 `0:07.24`），用户报「小数点后面的数值不完整」。核查后确认这不是解析丢数，而是**呈现形态把有效分辨率砍掉了**：

- DLT 标准头扩展的相对时间戳（tm）单位是 **0.1 毫秒**（1 计数 = 100 微秒）。
- 现有三处同形实现都只取到**百分秒**：`⌊(计数 % 10000) / 100⌋`，即 10 毫秒分辨率——源里存在的 0.1 毫秒分辨率被截断丢弃。
  - 界面（C#）：`logcat-next/Next.Interop/LogcorePageDecoder.cs` 的 `DecodeTimestamp`
  - MCP 服务（TypeScript）：`mcp/src/logcore/layout.ts` 的 `deriveTmTimestamp`
  - 结构化导出（Rust）：`crates/core/src/export.rs` 的 `tm_text`
- 三处实现的契约文字（含 `openspec/specs/mcp/log-access/spec.md` 的「`分:秒.百分秒`」、`openspec/specs/logcore/paging/spec.md` 的「宿主据此呈现 `0:00.00`」）都把「百分秒两位」写成硬契约，因此这不是可以随手改的显示细节，而是**改公开行为**。

改用**四位小数**（`分:秒.ffff`）后，1 位小数 = 0.1 秒、4 位小数 = 0.1 毫秒，与 tm 计数的原生分辨率一一对应，**零信息损失**，且不改相对时间语义、不改数据模型、不改引擎装载侧。

## What Changes

- **MODIFIED** `mcp/log-access` 的「DLT 行记录字段」需求：时间戳形态由 `分:秒.百分秒`（百分秒两位）改为 `分:秒.四位小数`——分不封顶、秒两位、小数四位取 `计数 % 10000` 原值（1 计数 = 0.1 毫秒 = 0.0001 秒，恰好是四位小数的个位，故四位形态零信息损失），例：计数 `72453` → `0:07.2453`，计数 `54000000` → `90:00.0000`。相应场景断言同步更新；同需求中「与官方 DLT 查看器的 Timestamp 列同源」收窄为「数据来源同源（同一 tm 计数）」。
- **MODIFIED** `logcore/dlt-decode` 的「规范文本形态与列语义」需求：同段「与官方查看器的 Timestamp 列同源」收窄为「数据来源同源（同一 tm 计数）」——该需求约束的是列取哪个字段，不约束呈现精度，呈现精度由宿主侧 `next/log-view-rendering` 与 MCP 侧 `mcp/log-access` 各自承载。
- **MODIFIED** `logcore/paging` 的「页内容与文本切片」需求：场景「微秒为零的行仍携带时间戳」中宿主呈现形态由 `0:00.00` 改为 `0:00.0000`（呈现精度口径，计数原值不变）。
- **MODIFIED** `next/log-view-rendering` 的「列集、列序与可见列随源格式」需求：场景「时间戳列呈现数值形态」当前写作 `秒.微秒` 形态，与实现（二进制 DLT 源为相对时间形态）已漂移；本 change 顺带把该场景订正为实际形态 `分:秒.四位小数`（相对时间戳），并明确数值形态仅适用于外部导出文本源。
- **实现改动（三处同形，必须同步）**：
  - Rust `crates/core/src/export.rs` 的 `tm_text`：`分:秒.百分秒` → `分:秒.四位小数`；同文件三处注释（`CellValue::Tm` 变体注释、`cell_value` 分支注释、`tm_text` 注释）同批改。
  - TypeScript `mcp/src/logcore/layout.ts` 的 `deriveTmTimestamp`：同上；同文件类型注释、`mcp/src/docs/manager.ts` 的 `presentRow` 注释同批改。
  - C# `logcat-next/Next.Interop/LogcorePageDecoder.cs` 的 `DecodeTimestamp`：同上；其 XML 注释同批改。
- **MCP 工具描述与 schema 注释同批改（§2.7）**：`mcp/src/tools/rows.ts`（zod 字段描述 + rows 描述散文）、`mcp/src/tools/context.ts`（context 描述散文）、`mcp/src/logcore/layout.ts`、`mcp/src/docs/manager.ts` 六处旧形态文案改为四位小数表述；`mcp/test/tool-description-sync.test.ts` 的形态断言同步更新。
- **MCP 契约版本递增**：`mcp/src/contract.ts` 的 `CONTRACT_VERSION` 由 `0.6.0` → `0.7.0`，注释追加本变更条目（判定链见 design.md D5）。
- **非目标（out of scope）**：不改 tm 计数的承载方式与页布局版本（v4 字段与偏移不动）；不改数值时间戳 `秒.微秒` 六位形态（外部导出文本源）；不改「相对时间戳缺失即留空」的语义；不引入绝对时间戳列；不改列池与列显隐；不涉及 viewer / uicore / android-tools（已核对无 DLT 时间戳列实现）；不新增依赖。

## Capabilities

### New Capabilities

无

### Modified Capabilities

- `mcp/log-access`：「DLT 行记录字段」需求的时间戳形态契约（百分秒两位 → 四位小数）；同一需求中「与官方 DLT 查看器同源」的措辞收窄为「数据来源同源」（呈现精度已高于官方两位形态）。
- `logcore/paging`：「页内容与文本切片」需求中相对时间戳的宿主呈现形态断言。
- `logcore/dlt-decode`：「规范文本形态与列语义」需求中「与官方查看器的 Timestamp 列同源」的措辞收窄为「数据来源同源（同一 tm 计数）」，呈现精度不在该需求约束范围内。
- `next/log-view-rendering`：「列集、列序与可见列随源格式」需求中时间戳列的呈现形态场景（顺带订正与实现漂移处）。

## Impact

- 受影响 spec：`openspec/specs/mcp/log-access/spec.md`、`openspec/specs/logcore/paging/spec.md`、`openspec/specs/logcore/dlt-decode/spec.md`、`openspec/specs/next/log-view-rendering/spec.md`（delta 落于本 change 的 `specs/` 下同名路径）。
- 受影响代码：Rust `crates/core/src/export.rs`、TypeScript `mcp/src/logcore/layout.ts` 与 `mcp/src/docs/manager.ts`、C# `logcat-next/Next.Interop/LogcorePageDecoder.cs`。
- 受影响测试：Rust `crates/core/src/export.rs`（`export_dlt_timestamp_formats_tm` 等断言）、TypeScript `mcp/test/layout-v4.test.ts`、`mcp/test/logcore-layout.test.ts` 与 `mcp/test/tool-description-sync.test.ts`、C# `logcat-next/Next.Tests/PageDecodeTests.cs`（`DecodePage_v4_dlt_row_tm_mm_ss_ff` / `..._minutes_unbounded`）。
- **对外描述面（必须同批改，非可选核对）**：`mcp` 工具描述与 schema 注释有六处硬写旧形态——`mcp/src/tools/rows.ts` 的 zod 字段描述与 rows 工具描述散文、`mcp/src/tools/context.ts` 的 context 工具描述散文、`mcp/src/logcore/layout.ts` 的类型注释与 `deriveTmTimestamp` 注释、`mcp/src/docs/manager.ts` 的 `presentRow` 注释；其中 `mcp/test/tool-description-sync.test.ts` 断言了 `"minutes:seconds.centiseconds"`，不改必然红。按 AGENTS.md §2.7，描述与 schema 须同功能且以显式断言固化。
- **契约版本**：MCP 契约版本由 `0.6.0` 递增至 `0.7.0`（`mcp/src/contract.ts`）——`timestamp` 字段取值形态变更对客户端可见（按 `分:秒.ff` 解析小数位的既有客户端会受影响），属 `mcp/server-shell` 口径下的不向后兼容变更；判定链见 design.md D5。
- **引擎产物同步**：本 change 改动 Rust 引擎（`crates/core/src/export.rs` 编入 `logcore.dll`），按 AGENTS.md §2.7 须同步 `logcore/target/<profile>/logcore.dll` 至部署目标 `vendor/logcore.dll`，并在汇报中注明来源 profile。
- 已核对确认**不需要 delta** 的 spec：`openspec/specs/logcore/export/spec.md`（只规定「导出取值口径与分页读行一致」，形态随实现自动对齐）；`openspec/specs/viewer/*`（旧 WinForms 壳无 DLT 时间戳列，`logcat-viewer` 与 `logcat-uicore` 中无该列实现）。
- 不受影响：数据模型、页布局版本（v4 字段与偏移不动）、列池、错误码、依赖与工程文件（无新增依赖、无 csproj 改动）。
