# Proposal

## Why

DLT（AUTOSAR Diagnostic Log and Trace）源当前只呈现时间、级别、Tag、正文四列，ECU、Session、消息计数、Noar、Type、Subtype、APID、CTID 等头部字段在解码或文本解析阶段被丢弃，用户无法按这些字段排查问题，过滤也只能依赖复合 Tag。DLT 文件是本项目已支持的正式源格式，补齐列与过滤维度才能让 DLT 排障达到 logcat 同等可用度。

## What Changes

- DLT 列集由 4 列扩为 11 列：时间、ECU、Session、消息计数、Noar、Type、Subtype、APID、CTID、级别、正文；**BREAKING**：DLT 不再呈现复合 Tag 列（logcat 的 tag 列与过滤不变）。
- 复合 Tag 不再作为 DLT 列，但继续保留为行元数据，供引擎与 MCP 的 `tags` 条件使用；next 不呈现该列与对应控件。
- `.dlt` 二进制解码保留 ECU、Session、消息计数、Noar，并把全部头部字段写入规范文本行；dlt-viewer 导出文本通道同步回填这些字段。两通道都按 11 列语义取值。
- 每行元数据与页行契约扩展：新增 5 个字符串维度（ECU / Type / Subtype / APID / CTID）与 3 个数值维度（会话标识 / 消息计数 / Noar）；页缓冲布局升版，Rust / C# / TypeScript 三份解码器同步。**BREAKING**：页缓冲布局版本号变化，不兼容旧缓冲。
- 过滤新增 8 个维度：字符串维度沿用 tag 的匹配语义（默认子串、任一命中、忽略大小写、可排除），数值维度沿用集合精确匹配。
- next 宿主按新列集渲染表头与行内容，并在同一过滤行内按列起点对齐新增 8 个条件输入；列宽按格式分套的持久化沿用既有机制。
- 解码文本、行元数据、页缓冲与宿主列布局同步扩展；DLT 头部字段元数据仅驻内存，sidecar 索引缓存格式不变（DLT 本就不落 sidecar）。
- MCP `rows` / `context` 行记录平铺新增字段；**BREAKING**：DLT 行不再下发 `pid` / `tid`（不可得字段缺省而非 -1）；`search` / `export` 的过滤条件文档补列新维度。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `logcore/dlt-decode`：DLT 规范文本形态与列语义改为 11 列；二进制解码保留头部字段；外部导出文本直读按同一列语义取值；Tag 列的复合语义退为内部元数据。
- `logcore/source-acquire`：列声明下发中的 DLT 固定列集由 4 列改为 11 列。
- `logcore/paging`：页内容与文本切片新增 DLT 列取值，页缓冲布局版本升级。
- `logcore/filter`：条件模型新增 DLT 头部字段维度；缺失字段的命中/排除语义与既有元数据条件一致。
- `next/log-view-rendering`：列集随源格式的 DLT 分支改为 11 列，列序与缺失字段留空规则更新。
- `next/message-filter`：结构化条件控件的列覆盖范围扩展；不具备 Tag 列的 DLT 源不再呈现 Tag 条件，新增 DLT 维度条件输入。
- `mcp/log-access`：分页读行与上下文窗口的行记录新增 DLT 字段；条件计数查询支持新增维度；DLT 行 `pid` / `tid` 缺省。

## Impact

- 引擎（`crates/core`）：DLT 解码、行解析、行元数据与 sidecar 编解码、页缓冲编码、过滤解析与编译、列集组装。
- next 宿主：契约模型与页解码、列布局与画布、过滤条件组装与控件排布、表头与双语文案。
- MCP：页布局解码、行记录映射、`rows` / `context` / `search` / `export` 的工具描述与输出模式、相关描述断言测试。
- 需同步核查的对外描述面：MCP 工具描述与标题（`rows` / `context` / `search` / `export`）、工具输出字段说明、README 中关于 DLT 支持范围的表述、`docs/TESTING.md` 与 README 的用例数/徽章（按联动规则随用例变化更新）、相关字段注释；对应描述断言测试必须同批更新。
- 不做：主 WinForms 宿主（沿用硬编码列）；FIBEX 与非 verbose 解析；时间列过滤；列显隐/排序自定义；旧 DLT 列宽记录的迁移（列数不符按既有容错回退默认）。
