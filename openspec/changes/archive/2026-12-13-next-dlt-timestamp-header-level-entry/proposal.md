# Proposal: next-dlt-timestamp-header-level-entry

## Why

DLT 视图当前有两处界面事实需要收敛：

1. **时间戳列没有表头**：`next/log-view-rendering` 已要求表头按列池顺序呈现「时间、时间戳、ECU、类型、子类型、APID、CTID、Payload」八列，但宿主表头的列标识登记表遗漏了时间戳。结果该列有数据、有宽度，却顶着一段空白表头——用户无法从表头确认这列是什么，拖拽列宽时也缺少列身份提示。
2. **级别入口在 DLT 下挤占行首区**：级别列缺省隐藏时，级别多选入口按 `next/message-filter` 的「恒在例外」搬进过滤行行首区，把行首区的标记计数（`[N]`）压到只剩勾选框，且该入口与其它按列对齐的条件控件不在同一条列线上。DLT 排查中这个入口的使用频率明显低于它带来的排布噪音。

## What Changes

- **修实现（不改进规范）**：补齐时间戳列的表头，文案取列声明的文案键（中文「时间戳」/ 英文 Timestamp）并随界面语言切换；位置与宽度继续由既有列布局驱动。该行为规范已覆盖，本次只补实现与回归断言。
- **改契约（`next/message-filter`）**：
  - 级别多选入口不再「恒在」：入口只在级别列可见时呈现于该列上方；级别列不可见时入口不呈现，行首区只留「仅看标记」与高级条件入口，两处不再互为备份。
  - 级别维度与其他可过滤维度同口径：级别列被隐藏时，已生效的级别条件 SHALL 随之剔除，并立即按剔除后的条件重建结果集（与隐藏其它列的行为一致），MUST NOT 留下「界面无入口、结果集却被过滤」的状态。
  - 由此 DLT 缺省视图没有级别过滤入口；要按级别过滤，用户需先用表头右键菜单勾选「级别」列。
- **补契约（`next/log-view-rendering`）**：新增「表头与可见列一一对应」需求，把「每个可见数据列 MUST 有对应表头、MUST NOT 出现有列无表头」写成长期约定，让这类缺项由测试拦截而不是靠目测发现。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `next/message-filter`：级别多选入口的位置规则由「级别列 / 过滤行行首区二选一」改为「仅级别列」；级别维度退出条件输入可用性的例外条款，随级别列隐藏一并剔除。
- `next/log-view-rendering`：新增「表头与可见列一一对应」需求（ADDED ×1），把既有「表头呈现八列」的散落要求收敛为可断言的契约。

## Non-goals

- 不改 DLT 缺省可见列集合：级别列仍缺省隐藏，会话标识、消息计数、Noar 维持隐藏。
- 不给时间戳列增加条件输入：`next/message-filter` 既有契约明确时间戳列不提供条件输入。
- 不改时间与时间戳的取值形态（`秒.微秒`、UTC 原值）。
- 不改 logcat 源行为：logcat 列恒呈现、不可隐藏，级别入口行为不变。
- 不引入「级别过滤生效中」的常驻指示器或条件胶囊。
- 不动表头列选择菜单的列池顺序（级别列仍排在 CTID 之后）。
- 不改过滤行高度、序号列最小宽度、正文列最小宽度等既有布局参数。

## Impact

- 受影响规范：`next/message-filter`（MODIFY ×3：级别多选的交互、结构化条件控件布局与可用性、按列集推导的条件输入可用性）、`next/log-view-rendering`（ADDED ×1）。
- 受影响代码：`logcat-next/Next.App/Views/MainWindow.axaml`（补时间戳表头元素）、`Views/MainWindow.axaml.cs`（表头列标识登记、级别入口定位与行首区预留宽度）、`Services/ColumnMenuModel.cs`（级别入口落点判定退场）、`Services/FilterConditions.cs`（隐藏维度剔除纳入级别）、`ViewModels/MainViewModel.cs`（隐藏级别列时复位级别选择状态）。
- 受影响测试：`Next.Tests` 的 `ColumnVisibilityAndFilterTests`、`DltColumnMenuTests`、`FilterDimensionAvailabilityTests` 口径改写；新增三条回归：「列池每列都有表头元素」「级别列隐藏时级别掩码被清空」「隐藏级别列后级别选择状态复位」。
- 探索笔记：本次探索产出落 `openspec/notes/`，归档时同批移入 `openspec/notes/archive/`。
- 描述面：无 MCP 工具描述与 README 文案变化；相关代码注释（级别入口落点、级别恒在说明）同批改写，防止注释与行为漂移。
- 用例数净增，`docs/TESTING.md` 同批更新。
