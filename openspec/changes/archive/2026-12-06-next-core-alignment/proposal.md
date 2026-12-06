# Proposal

## Why

core 已导出 `logcore_context`（按锚点读取前后行窗口）、`logcore_abi_info`（能力自省）与 `options.encoding` 的 UTF-16 显式覆盖，next 均未接入：`Next.Interop` 不绑上下文与 ABI 自省，打开文件固定走自动判定，详情窗口只能看单条记录。补齐这三项后，next 的数据访问面与 core 对齐，用户可在详情中查看上下文、在自动判定不适合时显式指定编码，宿主也能按引擎能力做保守降级。

## What Changes

- **ABI 自省**
  - `Next.Interop` 以可选方式绑定 `logcore_abi_info`，读取 ABI 兼容版本、引擎版本与能力集；能力集用于显式编码与上下文的能力门控，版本字段仅保留在互操作层供诊断、不进界面；缺失或解析失败时按「能力未知」处理，不影响既有打开与渲染。
- **显式编码覆盖**
  - 文件打开增加「打开（指定编码）」入口：`Auto`（缺省）/ `Utf8` / `Gbk` / `Utf16Le` / `Utf16Be`；选择值写入 plan 请求 `options.encoding`，`Auto` 省略该字段。
  - 仅作用于本地文件源；采集源与 DLT 本地解码不受影响；选择不持久化，下次打开回到 `Auto`。
  - 状态栏在文档装载成功后显示当前文档编码（含自动判定结果），本地化标签随语言切换刷新。
  - `encodingOverride` 能力明确不支持或未知时，该入口不可用，既有自动判定打开不变。
- **记录上下文窗口**
  - 「完整记录」窗口在原文之外增加只读上下文区：默认锚点前后各 10 行，按文档行号升序展示并高亮锚点行。
  - 上下文经 core 读取，边界按引擎收缩；装载中、采集中或引擎不可用时显示本地化不可用说明，记录原文仍正常展示。
- **保持不变**
  - 现有打开、渲染、选择、复制、崩溃信息条、列宽与主题/语言行为不变；不做设置持久化与自定义窗口大小。

## Capabilities

### New Capabilities

- `next/encoding-override`: 打开文件时的显式编码选择、能力守卫、失败口径与不持久化边界。

### Modified Capabilities

- `next/log-view-rendering`: 新增「记录上下文窗口」需求，定义上下文区的内容、锚点、边界与不可用降级。

## Impact

- 代码：`logcat-next/Next.Interop/LogcoreLibrary.cs`（可选绑定 `abi_info` / `context`）、`LogcoreSource.cs`（上下文读取）、`LogFileLoader`/打开流程（编码选项）、`MainWindow` 菜单与门控、`RecordDetailWindow` 与视图模型（上下文区）、中英文资源。
- 测试：新增 ABI 能力三态、编码选项透传、UTF-16 打开、上下文窗口边界/高亮/不可用降级、语言切换用例。
- 文档：`docs/TESTING.md` 计数按实际用例更新；README 打开/详情说明如涉及编码或上下文需同批修正。
- 对外契约：纯加法；`Auto` 与既有打开行为不变。

## Out of Scope

- core 的上下文/编码/自省实现与规范。
- MCP 的 `list` 编码与元信息（另立 `mcp-core-alignment`）。
- 上下文窗口大小可配置、上下文内编辑/标记、采集态上下文。
- 编码选择持久化与按文件记忆。
