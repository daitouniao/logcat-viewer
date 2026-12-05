# Design

## Context

引擎契约已就绪（`dlt-log-format` 归档）：源描述符带 `format` 轴与按格式组装的 `columns[]` 列集（列 id 跨版本稳定）；装载完成事件带 `warnings[]`（`{ code, count }`，首版两码 `DLT_RECORD_SKIPPED` / `DLT_TRUNCATED`）；进度事件阶段轴含 `Decoding`。C# 绑定契约层已解析 `columns[]`（`logcore/LogcoreContracts.cs`），但 next 宿主的列布局（`Next.App/Services/ColumnLayout.cs`，常量 6 列）、进度归一（`LoadProgressView.cs`，五阶段 switch）、过滤行控件（按固定 6 列布局）均未消费。探索笔记：`openspec/notes/2026-12-05-NEXT-DLT-UI.md`。

## Goals / Non-Goals

**Goals:**

- 列布局、过滤输入可用性、进度阶段、警告呈现全部由引擎下发的契约数据驱动，不按格式名特判。
- 既有 logcat 格式下的行为零回归：列宽、拖拽、持久化、过滤交互、进度文案均不变。

**Non-Goals:**

- 不动引擎（Rust）与 MCP；不改契约形状（列集、警告、阶段均既有）。
- 不做主 WinForms 适配；不做 DLT 列的自定义配置。

## Decisions

### D1 列布局按契约列集驱动（笔记 K1 定稿：甲）

`ColumnLayout` 从常量类改为按列集实例构建：固定列数、默认宽、最小宽由「列 id → 宽度参数」映射表给出，logcat 六列沿用现值（78/128/68/68/30/200 与 MinWidths 53/80/48/48/24/60），DLT 四列（time/level/tag/message）按同表取值。表头重排（`LogCanvas`）与列宽持久化随实例参数化，算法（拖拽限位、正文列吃剩余宽）不变。

- 备选乙（DLT 特判固定 4 列）弃：每加一个格式多一处特判，与「发列即表头」的契约意图相悖。
- 判定依据取描述符列集（`columns[]`），不取 `format == "Dlt"` 字符串分支——未来新格式宿主零改动。
- DLT 四列默认宽度沿用映射表中对应列的 logcat 现值（time=128、level=30、tag=200），实机体验后再按反馈调整，不预设独立取值。

### D2 列宽持久化按源格式分键（随 D1）

设置文件中列宽记录从单一全局记录改为按源格式各成一套；既有全局记录只读迁移为 logcat 格式记录的初值，用户已调列宽不丢失（一次性读取迁移，不改写旧记录，容错读取沿 `app-storage` 既有契约）。记录形状沿用「N 个宽度值」数组，按格式分套后数量校验（现 `NormalizeStored` 的数量不符回退）天然成立。键面四项（语言 / 主题 / 最近文件 / 列宽）不变，变化落在列宽项内部的记录维度——delta 落 `next/app-storage` 的「列宽设置的容错读取」MODIFIED。

### D3 过滤维度可用性由列集推导（笔记 K2 定稿）

过滤行结构化控件按 D1 的列集渲染：列集不含 pid/tid 列则不渲染对应输入框（而非渲染后置灰——DLT 下无列可对齐，置灰悬空违背 `message-filter` 既有布局条款「控件对齐对应列文本起点」）。`FilterController` 生效时仅组装可用维度，未渲染维度 MUST NOT 进入查询。tag/minute/level/正文维度 DLT 具备，照常。

### D4 解码警告契约层解析 + 状态栏一次性提示（笔记 K3 定稿）

`LogcoreContracts` 补解析装载完成事件 `warnings[]`（JSON 缺字段安全，既有消费方不受影响）；装载收敛处把非空警告映射为状态栏消息区一次性提示。已知码映射本地化文案（两码各一条），未知码忽略并记诊断日志——避免文案键缺失显示裸键。呈现与 `FilterErrorText` 同族（消息区临时信息），错误提示优先级更高（见 spec「警告与错误不互相覆盖」）。

### D5 进度阶段补解码分支

`LoadProgressView` 阶段 switch 增加 `"Decoding"` → `Stage.Decoding`，新增本地化键并按双语口径生成与断言（`LangScope.InZh` / `InEn`）。其余百分比规则不动。

### D6 打开对话框过滤项为引导增强

`OpenFilePickerAsync` 增加「日志文件 (*.log; *.txt; *.dlt)」过滤项并保留「所有文件」兜底项。现对话框不设过滤项、接受一切文件，此项不改变可打开集合，不立 spec 需求。

### D7 解码失败错误码专门映射（审查决策 B 定稿）

`DLT_DECODE_FAILED`（params 携带失败记录偏移）在装载错误文案机制中新增映射：错误说明指明解码失败与失败位置，不回退「未识别错误码 → 通用打开失败」的兜底文案。落位 `next/log-view-rendering`「数据来源不可用时给出明确说明」MODIFIED。其余未识别错误码仍走既有通用兜底。理由：损坏文件打不开时「只说打开失败」与本次「静默少条要透出」的披露初衷同族，且实现与 4.2 警告呈现同族（错误码 → 本地化文案映射）。

## Risks / Trade-offs

- [`ColumnLayout` 常量被表头、画布、测试多处引用，重构面广] → 保留纯计算类形态（无 UI 依赖）与既有单测结构，测试按新参数化形态改写；DLT 与 logcat 两种列集各自断言。
- [过滤行控件与列起点强耦合（`message-filter` 布局条款）] → DLT 场景单测覆盖「无 pid/tid 列时控件排布与生效条件」，防止隐藏后布局错位。
- [警告提示与既有状态栏消息（复制反馈、过滤错误、采集状态）竞争消息区] → 警告仅在装载收敛时刻一次性写入，错误优先级更高，消息区生命周期沿用既有机制，不新增常驻状态。
- [列宽按格式分套引入设置记录维度变化] → 迁移只读不改写旧记录，行为变化已落本 change 的 `next/app-storage` delta（「列宽设置的容错读取」MODIFIED），键面四项不变。

## Migration Plan

纯应用代码变更，无部署迁移。回滚 = revert 提交；列宽旧键保留未动，回滚后列宽行为回到全局单键。

## Open Questions

无——笔记 K1–K3 三项均已在本文定稿，遗留仅实现期细节（DLT 各列默认宽度取值、本地化键命名），归 tasks 期按现有惯例定。
