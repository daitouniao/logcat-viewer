# next 宿主 DLT 显示与过滤——宿主适配现状（探索笔记）

> 日期：2026-12-05
> 触发：用户提出「支持 DLT 显示，过滤」，先探索后立项。
> 关联：引擎侧 `dlt-log-format`（已归档 2026-12-03）与 `dlt-typeinfo-encoding-fix`（已归档 2026-12-04）的 Non-Goal 明确「不动 UI 与 MCP」，本笔记承接其宿主侧遗留。

## 1. 现状事实（代码取证）

### 1.1 引擎侧：已齐备

- 格式三态判定（Dlt / Binary / 文本），`.dlt` 走 `Route::LocalDecode`（`crates/core/src/source.rs:630-642`）；DLT 导出文本直读在判文本后判出（`source.rs:647-651`，design D15）。
- 列集按格式组装：`columns_for(format)`，DLT 固定 4 数据列 `time / level / tag / message`，pid/tid 不发列（归档 design D6）。
- 解码进度新增 `Stage::Decoding`；装载完成事件带 `warnings[]`（`DLT_RECORD_SKIPPED` / `DLT_TRUNCATED`）；错误码 `DLT_DECODE_FAILED`。
- MCP 已消费 `columns_for`，DLT 四列显示正确。

### 1.2 next 宿主（logcat-next）：零 DLT 特判，四项缺口

1. **列布局硬编码**：`Next.App/Services/ColumnLayout.cs` `FixedColumnCount = 6`（# / Time / PID / TID / Lv / Tag）+ Message，表头与自绘画布共用。DLT 打开后 PID/TID 空列占位。牵连面：拖拽（`SetWidth`）、持久化（`NormalizeStored` 数量不符整体回退默认）、`LogCanvas` 表头重排。
2. **Decoding 阶段落未知**：`Next.App/Services/LoadProgressView.cs:20-28` switch 无 `"Decoding"` 分支 → `StageUnknown`。大文件解码期进度显示「未知」。
3. **warnings[] 无人接**：C# 契约层 `logcore/` 全树 grep `warnings` 零命中——连解析都没有；损坏文件「静默少条」。MCP 侧已披露（tool-docs-sync 补过文案），宿主是缺口。
4. **文件对话框无 filter**：`MainViewModel.OpenFileAsync`（MainViewModel.cs:470-475）不设 pattern，任何文件可选。能用，但无引导。

### 1.3 过滤面：引擎已通，宿主仅 UX 问题（重要结论）

- DLT 解码产物是**规范文本行**（`format/dlt/decode.rs:523-557` `format_line`：`[APID/CTID] [log] [info] 消息`），重走 logcat 文本解析与索引。
- 因此级别过滤（level 由 DLT 子类型映射，`subtype_level` decode.rs:503-512）、Tag 过滤（tag = `APID/CTID` 复合，`composite_tag` decode.rs:560-566）、文本过滤在 DLT 文件上**引擎侧天然可用**，next 的 FilterController 走同一 OpenQuery 通道，无需引擎改动。
- pid/tid 在 DLT 行为「未知」语义（`parse.rs:4`：pid/tid = -1 不丢行）：next 的 `PidInput` / `TidInput` 过滤对 DLT 文件恒 0 命中，不崩但误导。

### 1.4 主 WinForms 宿主（本次不做）

`logcat-viewer/Controls/LogListView.cs:12` 硬编码 7 列；契约层 `logcore/LogcoreContracts.cs:123` 已解析 `columns[]` 但 UI 不消费。留待后续 change。

## 2. 待决项（K1–K3）

### K1 列布局动态化方案

- 为什么：ColumnLayout 常量列数（`FixedColumnCount`/`ColumnCount`/`DefaultWidths`/`MinWidths`）渗入拖拽、持久化、表头、画布多处，DLT 需要 4 列布局。
- 方案：
  - 甲：**按 `columns[]` 动态建列**——契约层已下发列集（`descriptor.rs`），宿主按列 id 映射宽度/最小宽/本地化标签，列数随格式变化。通用化一次收口，后续新格式免费。
  - 乙：DLT 特判固定 4 列——改动最小，但每加一个格式多一处特判，且与引擎「发列即表头」的契约意图相悖。
- 偏向：甲。契约面已在（columns[] 已到 LogcoreContracts 同层），宿主欠的就是消费这一步。
- 附带决策（随甲生效）：列宽持久化 key 是否按格式区分（DLT 4 列与 logcat 6 列不能共用一条记录）——倾向按格式分 key 或记录带格式维度，tasks 期定。

### K2 DLT 下 PID/TID 过滤输入的处理

- 为什么：恒 0 命中，纯误导。
- 方案：
  - 甲：DLT 源（descriptor format=Dlt）下禁用并置灰 PID/TID 输入，提示文案说明。
  - 乙：保留原样（0 命中不出提示）。
- 偏向：甲，但要先核实 next 过滤面板的布局约束（置灰实现成本）。

### K3 warnings[] 呈现位置

- 为什么：契约层需新增解析，UI 需定呈现形态。
- 方案：
  - 甲：装载完成后状态栏一次性提示（如「已跳过 N 条损坏记录」），复用现有状态文案机制。
  - 乙：常驻角标/标记行。
- 偏向：甲。与 `FilterErrorText` 同族（一次性、状态栏），成本低；乙的交互复杂度对首版过重。

## 3. 范围拍板（用户已确认，2026-12-05）

- 宿主范围：**只做 next**，主 WinForms 另立后续 change。
- 附带项：Decoding 阶段、warnings[] 透出、文件 filter 加 `*.dlt`——**全部纳入**。
- 过滤：引擎侧无需改动；宿主侧做 K2 的 UX 处理。
