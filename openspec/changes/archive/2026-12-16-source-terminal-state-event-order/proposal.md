# Proposal

## Why

源生命周期里多处终态迁移的语句顺序为「先存终态状态、后把终态事件入队」；观察者（宿主轮询，或 stop 入口的同步状态判定）在两条语句之间的调度空隙里看到终态状态后立即轮询事件，会收到空结果，终态事件被漏取。CI 上反复抖动的两条 disk-failure 用例（`disk_failure_clears_queue_and_keeps_committed_rows` 与 `disk_failure_during_drain_is_terminal_error`）正是这一时序缺陷的直接暴露；该窗口对任何宿主都成立，不是用例写法问题。

## What Changes

- **MODIFIED** `logcore/source-acquire` 的「事件通道为轮询制」需求：增补顺序契约「终态可见即终态事件已可轮询」——宿主观测到句柄进入终态后立即轮询，该源的终态事件 SHALL 已可读取（除非此前轮询已取走）；终态事件入队 SHALL 先于终态状态可被观察。覆盖完成、停止、失败、作废四类终态。新增对应 GIVEN/WHEN/THEN 场景。
- **非目标（out of scope）**：不改事件形状、错误码值、`状态 × 操作` 矩阵判定、轮询的消费型清空语义与关闭清空事件语义；不涉及 mcp / viewer / next / uicore / android-tools 任何模块；不改已归档规格。

## Capabilities

### New Capabilities

无

### Modified Capabilities

- `logcore/source-acquire`：在「事件通道为轮询制」需求下增补「终态可见即终态事件已可轮询」契约与场景（完成 / 停止 / 失败 / 作废四类终态）。

## Impact

- 受影响 spec：`openspec/specs/logcore/source-acquire/spec.md`（delta 落于本 change 的 `specs/logcore/source-acquire/spec.md`）。
- 受影响代码：Rust core 源生命周期中的终态迁移位点（终态状态存储与终态事件入队的顺序）；相关测试（两条 disk-failure 用例与 panic/作废类用例的扰动面 + 新增顺序回归用例）。
- 对外描述面核查：本 change 不改工具能力、公开文案与字段——mcp 工具描述与标题、README、字段注释均无「终态事件与状态时序」的描述面，无需同步描述断言测试。
- 不受影响：错误码值、事件形状、状态机矩阵、mcp / viewer / next / uicore / android-tools、依赖与 csproj（无新增依赖、无工程文件改动）。
