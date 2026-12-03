# Proposal

## Why

产品目标格式目前只有 Android logcat。DLT（AUTOSAR Diagnostic Log and Trace）是汽车域最常见的二进制日志格式，已有真实样本与外部 dlt-viewer 导出文本的使用诉求。源获取契约（`logcore/source-acquire`）在 Rust 化时已为 DLT 预留了接缝：格式轴、`columns[]` 列声明下发机制、魔数先行判定均已落码落地（魔数当前只用于拒收并提示），`route = LocalDecode` 与 `warnings[]` 两个契约面按探索笔记（`openspec/notes/DLT-FORMAT-AND-RUST.md`）预留待补。core 采集面（capture-read / capture-promote / live-filter）已全部收口，是接入第二个格式的合适时机；DLT 与 UI 侧在途 change（next-adb-capture）改动面不相交，可并行推进。

## What Changes

- 新增 `.dlt` 二进制源的本地解码：core 在 plan 阶段以存储头魔数 `DLT\x01` 判定 `format = Dlt`、路由 `route = LocalDecode`（魔数判定先于文本嗅探）；commit 阶段把 `.dlt` 流式解码为规范文本（临时产物，UTF-8），汇入既有索引路径，索引、过滤、分页、标记、导出、崩溃角标全部复用，无 DLT 专属分支。
- 新增外部通道：dlt-viewer 2.31.0 的 ASCII 导出文本原样直读，行首识别扩展为「可选数字索引 + `yyyy/MM/dd`（斜杠）」，并按 DLT 列语义提取级别与 Tag；与 logcat 文本的两种行首形态并存。
- 列声明改为按格式组装随源描述下发：logcat 维持现有 6 列 id 不变；DLT 为固定 4 数据列（`time` / `level` / `tag` / `message`，无 pid/tid；行序不作为数据列下发，design D6 已定）。宿主仍只按列声明渲染。
- 源描述新增 `warnings[]` 警告计数（形状 `{ code, count }`），DLT 为首个使用方：`DLT_RECORD_SKIPPED`（损坏记录跳过数）与 `DLT_TRUNCATED`（单条超长跳过数）。
- DLT 源的描述符取值：编码轴恒 `Utf8`（不触发编码判定）、追加模式 `ReloadOnly`（禁用自动重载）、租约性质 `Ephemeral`（关闭即删）、时间语义 `Original`（按文件原值显示，不换算时区）、装载模式恒分块渐进（不入 sidecar 缓存）、身份四要素取源 `.dlt` 文件、显示路径取源路径（解码产物路径不外泄）。
- DLT 解码产物纳入临时产物与锁标记既有机制（落临时目录、锁标记独占、启动维护按无主产物回收）。
- 错误码表新增 DLT 专属错误码：首条记录解析失败不打开（终态错误），中间损坏跳过计数不打断。

## Capabilities

### New Capabilities

- `logcore/dlt-decode`: DLT 格式解码行为契约——魔数判定与格式路由、`.dlt` 流式记录解析（层序、端序、resync）、payload 三分派（verbose / non-verbose / control）与级别映射、规范文本形态、外部导出文本直读与列提取、失败与损坏口径（首条失败不打开、中间损坏跳过计数、空文件空文档）、解码进度与取消、临时产物生命周期。

### Modified Capabilities

- `logcore/source-acquire`: 「两段式获取流程」「代理路由三态判定」——格式判定链加入 DLT 魔数判定（先于嗅探）；「三轴源描述」——`route` 增加 `LocalDecode` 取值、`format` 增加 `Dlt` 取值、DLT 源的租约/时间语义/装载模式/身份/显示路径取值；「列声明下发」——列集由格式组装下发；新增 `warnings[]` 警告计数要求；「临时产物与锁标记」「启动维护流程」——临时产物与维护对象纳入 DLT 解码产物。
- `logcore/encoding`: 「文件源编码判定」——DLT 源不适用编码判定（解码产物恒 UTF-8，编码轴恒 `Utf8`）。

## 需同步核查的对外描述面

- `docs/TESTING.md`：用例数与覆盖率基线随本 change 联动更新。
- README（两份）：格式支持描述若提及仅支持 logcat，须同步。
- `next/log-view-rendering` 与宿主列渲染代码：核查「按列声明渲染」无 logcat 列数硬编码；`next/load-progress` 的装载阶段文案映射对新增「解码」阶段的容忍性（exhaustive match 需补分支）；DLT 列表头 labelKey 复用宿主既有文案。
- `crates/core/src/format.rs` 的 `detect_unsupported_format`：DLT 判出后从「拒收标签」转为「路由入口」，注释与测试同步。
- 错误码表（cabi 错误映射与设计 D15 扩展）：`DLT_DECODE_FAILED` 及参数口径。
- MCP：无工具与描述变化（DLT 是文件源，第二宿主经既有工具面即可读回 DLT 列集），核查 `rows` 行 JSON 列组装与无「仅支持 logcat」类文案。

## Impact

- `crates/core`：新增 `format/dlt/` 解码模块（魔数判定、记录解析、resync、payload 分派、规范文本产出）；`descriptor.rs` 的 route 取值、按格式组装列集、`warnings[]`；`source.rs` 获取链接入解码分支；行解析器行首形态扩展；不新增 C ABI 导出。
- `crates/cabi`：无新导出；错误码表扩展。
- MCP（`mcp/`）：无工具与描述变化（DLT 是文件源，第二宿主经既有工具面即可读回），核查 `rows` 行 JSON 列组装按列声明执行。
- `Next.Interop` / `Next.App`：无绑定与 UI 逻辑改动（列声明下发机制已就位）；核查描述符解析对新增 `warnings[]` 字段与 `LocalDecode` 取值的容忍性，强类型解析时补只读属性（不涉行为）。
- 测试：Rust 单测为主体（合成 `.dlt` 生成器 + 已知答案样本）；IT 经 FFI 验证「按契约调一次拿回正确数据」；对拍在文本层（CLI dump diff）。
- 范围外（明确不做）：FIBEX 驱动的 non-verbose 全解析、二进制 hex dump 视图、时区换算、每格式列配置、DLT 入 sidecar 缓存、第三方 CSV 导出适配、老 viewer（C# WinForms 旧界面）接入 DLT。

## 范围与非目标

见上节 Impact 的范围外清单；本 change 范围 = `logcore/dlt-decode` 新契约 + `logcore/source-acquire` / `logcore/encoding` 两条 delta + Rust 侧实现与测试。UI 与 MCP 接入不在本 change。
