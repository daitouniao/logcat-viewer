# Proposal

## Why

采集进行中切换过滤条件偶发失败：探针实证约 7% 的切换会命中引擎 `BUSY`（宿主以 fire-and-forget 方式释放旧查询后立即开启新查询，引擎单活动查询登记位未腾出即拒绝）。失败时状态栏只显示笼统的「过滤失败」，用户无法理解也无法自救。产品决策：**不向用户显示这类失败**，以自动重试消除。

## What Changes

- **释放时序收口**（采集态）：切换过滤时旧实时查询的释放从 fire-and-forget 改为待释放登记（pending-release），开启新查询前先等待其完成，消除竞态根源；清除过滤与重置的对外签名与行为不变。
- **瞬态冲突自动重试**：采集态开启新查询遇 `BUSY` 时在后台自动重试（有限次数、短间隔），全程保持「过滤进行中」反馈，用户无感。
- **静默回落（白名单提示口径）**：采集态开启最终失败时，凡宿主没有可理解原因文案的错误（重试耗尽的 `BUSY`、源停止/排空/关闭等生命周期码、其他未识别码）一律静默回落全量采集视图，MUST NOT 呈现错误提示，消息区恢复采集状态显示；「未识别错误码回退通用文案」的既有行为随之限定到文件视图。
- **错误提示范围收紧**：采集态仅保留有本地化原因文案的错误提示（现即 `INVALID_ARG`、`INTERNAL`、`IO_ERROR`）。文件视图与提升后文件视图的失败提示行为不变。

### 非目标（Out of Scope）

- 引擎侧任何改动：单活动查询语义、登记机制、`open_query` 契约均不动；「原子替换式开启」已被引擎侧设计（D1）否决，本 change 不复活。
- 不新增 `Error.Filter.BUSY` / `Error.Filter.CLOSED` 本地化文案——这两个码在本 change 后走静默路径，不会浮出为错误。
- 不做多活动查询、事件携带查询 id（引擎「形态二」）；MCP 与 UI 同时在同一采集源开查询的互斥现状不变。
- 文件视图（非采集态）的过滤失败提示路径不变——该场景无 `BUSY` 竞态，不引入重试。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `next/message-filter`：「过滤期间的状态与错误」需求中，采集态切换/清除过滤的失败处理由「回到全量并提示错误」改为「瞬态冲突自动重试、最终失败静默回落全量采集视图且不提示错误」；有本地化原因文案的错误（条件无效、数据处理出错等）仍提示；「未识别错误码回退通用文案」限定到文件视图。其余需求不变。

## Impact

- **代码**（仅宿主，无引擎 / 无 MCP / 无 ABI 变更）：
  - `logcat-next/Next.App/Services/FilterController.cs`：`ApplyAsync` 采集态开启前等待待释放任务；`OpenQuery` 外增加 `BUSY` 有限重试（须尊重 version 守卫，晚到结果照旧丢弃）；`Clear` / `Reset` 对外签名与行为不变，仅释放任务登记为待释放。
  - `logcat-next/Next.App/ViewModels/MainViewModel.cs`：静默回落路径的状态栏处理（消息区恢复采集状态、`HasError` 不置位）。
  - 文案表（`Strings.zh-CN.json` / `Strings.en-US.json`）不改。
- **测试**：`Next.Tests` 中 `FilterController` 单测与采集态过滤相关用例：新增 BUSY 重试、重试耗尽静默回落、CLOSED 静默回落用例；既有失败提示用例中采集态部分按新行为修订。
- **对外描述面核查**：`README.md` / `README.zh-CN.md` 若有涉及采集态过滤失败提示的表述须同步；`docs/FEATURES.md` 已停止维护，不更新。
