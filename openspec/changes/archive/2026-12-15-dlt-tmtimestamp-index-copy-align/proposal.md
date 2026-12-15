# Proposal: dlt-tmtimestamp-index-copy-align

## Why

DLT 视图三处界面事实与官方 dlt-viewer 对照有出入，另有一处快捷键误触缺陷。对照官方查看器逐一核实后的结论：

1. **时间戳列取错字段**：当前时间戳列显示存储头墙钟的「秒.微秒」UTC 原值（与「时间」列同一时刻的换算）；官方查看器的 Timestamp 列显示的是**标准头扩展 tm**（WTMS 置位时存在，0.1ms 单位的相对时间，语义即「启动后时长」）。解码器目前只把 tm 的 4 字节用于 payload 边界计算，值未读出。
2. **序号列 1 基**：`#` 列显示 `ord + 1`（1 起始），官方查看器的 Index 从 0 起。内部（分页序号、MCP、标记存储）本就是 0 基，仅呈现层多加了 1。
3. **复制格式不符预期**：Ctrl+C 复制整行原文、表格复制用制表符分隔；期望两条复制链路统一为分号分隔、行首含索引、只含可见列。
4. **shift+m 误触标记**：焦点在 DLT 条件输入框（APID/CTID 等）内打字时窗口级 `M` 键处理未让位，触发标记切换。规范（`next/log-marks`）已要求「焦点位于过滤输入框等可编辑控件时 MUST NOT 触发标记」，属实现缺口而非契约缺口。

## What Changes

- **logcore/dlt-decode**（MODIFIED ×1）：「规范文本形态与列语义」的时间戳列口径改为标准头扩展 tm：WTMS 置位时取该 0.1ms 单位相对时间，未置位时无值；「时间」列与行首时间保持存储头原值、MUST NOT 做时区换算的既有口径不变。
- **logcore/paging**（MODIFIED ×1）：页布局版本升至 4，行记录尾部在既有「秒 u64 + 微秒 u32」之后追加「tm 原值 u32 + 存在标志」；tm 字段对仅二进制解码 DLT 源填充（WTMS 未置位存在标志为无，且二进制源不再以数值时间戳承载时间戳列），外部导出文本源继续以既有数值时间戳承载其 UTC 折算口径，非 DLT 源均无值。
- **next/log-view-rendering**（MODIFIED ×2、REMOVED ×1）：
  - 「可见行内容与源一致」新增序号列 0 基契约：`#` 列按源文件行序从 0 编号，对齐官方查看器；时间戳列呈现随 tm 口径（无值时留空）。
  - 「复制选中行」契约改写：Ctrl+C 与右键「复制」统一为按可见列拼装——行首 0 基序号，其后按界面列序输出各可见数据列，单元格以分号 `;` 分隔，多行换行连接；不再输出整行原文。
  - 「复制为表格行」需求移除，与复制选中行合并为单一契约；右键菜单的「复制原始文本」与「复制为表格行」两项合并为单一「复制」项。
- **next/log-marks**（无 delta）：标记快捷键让位契约已存在，只修实现——焦点判定补齐 ECU/Session/消息计数/Noar/类型/子类型/APID/CTID 八个 DLT 条件输入框。
- **mcp/log-access**（MODIFIED ×1）：「DLT 行记录字段」的 `timestamp` 口径随 tm，形态为 `分:秒.百分秒`（分不封顶，可超 59）；WTMS 未置位时字段缺省不下发（既有缺省规则覆盖）。
- **联动**：mcp 相关工具描述与描述断言、界面双语文案、`docs/TESTING.md` 用例数同步；显示形态 `分:秒.百分秒`（ff 为百分秒两位）由宿主与 MCP 共用同一换算（秒 = ⌊tm/10000⌋ % 60，百分秒 = ⌊(tm % 10000)/100⌋）。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `logcore/dlt-decode`：时间戳列口径由存储头墙钟换算改为标准头 tm 相对时间（WTMS 置位时存在）。
- `logcore/paging`：页布局 v3 → v4，行记录尾部数值时间戳字段改为 tm 原值 + 存在标志。
- `next/log-view-rendering`：序号列 0 基；复制两条链路统一为分号分隔的可见列拼装（含 0 基序号行首）；「复制为表格行」并入复制选中行。
- `mcp/log-access`：DLT 行记录 `timestamp` 字段口径改为 tm 相对时间。

## Non-goals

- **process/thread 数值列不做**：DLT 标准头/扩展头无数值 PID/TID 字段，官方对应物为扩展头 APID/CTID（字符串），已缺省呈现为两列。
- **外部导出文本通道不动**：该通道无 tm 来源，时间戳列维持「日期时间按 UTC 折算」口径；既有「两通道 MUST NOT 追求口径一致」条款覆盖差异。
- **「时间」列与行首时间不动**：保持存储头时间原值、UTC 展开、不做时区换算。
- **logcat 源完全不变**：序号列 0 基对 logcat 源同样生效（同为呈现层口径），但 logcat 列集与其余行为不变。
- 不做 UTC/本地时区切换开关。
- 导出对话框列选择不跟随可见列（维持按列池全量勾选现状）。
- 标记存储、过滤、聚合、MCP 分页序号等按源文件行号的内部语义不变——0 基只改呈现与复制格式。
- 旧 WinForms 查看器不动。
- 右键菜单合并后不再保留「复制原始文本」入口；完整记录窗口及其上下文区仍按整行规范文本呈现，不受复制口径影响。

## Impact

- **受影响 spec**：`logcore/dlt-decode`、`logcore/paging`、`next/log-view-rendering`、`mcp/log-access`（各出 delta，见 Capabilities）。
- **受影响代码**：
  - `crates/core`：`format/dlt/decode.rs`（读出 tm 值随行传递）、`sidecar.rs`（DLT 行元数据字段调整）、`page.rs`（页布局 v4 编解码）、`export.rs`（时间戳列取值改 tm 形态）；文本合成测试夹具随 v4 升级。
  - `logcat-next`：画布 `#` 列序号取值（去 +1）、复制拼装（分号分隔、合并双链路、去 Raw 口径）、`IsFilterControlFocused` 补八个 DLT 条件框、完整记录窗口标题随 0 基、时间戳单元格按 tm 形态渲染。
  - `mcp`：页布局 v4 解码、`rows`/`context` 行呈现 `timestamp` 口径、工具描述文案与描述断言。
- **受影响测试**：core `decode`/`sidecar`/`page`/`export` 单测、`Next.Tests` 序号/复制/焦点判定用例、`mcp` 页解码夹具（v3 → v4）与描述断言；测试基线数同步 `docs/TESTING.md`。
- **对外描述面核查清单**（防漂移）：`mcp` `rows`/`context`/`list` 工具描述中 timestamp 相关文案；`logcore` 描述符断言（时间戳列语义若有描述性断言）；README 若有行号基点或时间戳描述需同步（初查 README 无 DLT 列描述，落实时复核）。
