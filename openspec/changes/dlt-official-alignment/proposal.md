# Proposal

## Why

core 的 DLT verbose 参数解析与官方实现（dlt-viewer `qdltargument.cpp` / `dlt_common.c`）存在多处偏离：辅助信息位（ARAY/VARI/FIXP/TRAI/STRU）任一置位即整体降级十六进制；SINT/FLOA 端序恒按小端处理（官方按标准头 MSBF 位，MSBF=1 的 ECU 出来的有符号数与浮点静默出错值）；无类型位/TYLE 宽度非法降级呈现（官方整条失败判损坏）；TRAI 按十六进制呈现（官方按字符串直读）；FIXP 一律降级（官方为整数类修饰位，消费定点描述字段后照常解析数值）。官方口径已逐行核实（`dlt_common.c` `dlt_message_argument_print` if 链：STRG > BOOL > SINT|UINT > FLOA > RAWD > TRAI > else 失败）。真实 ECU 大量使用变量名标注与结构化日志，命中降级即满行十六进制——这是「DLT 不好用」的已知能力缺口之二（其一 non-verbose 无 FIBEX 映射不在本 change）。

另：`decode.rs` 中 noar 超实场景的注释（「按实际呈现不判损坏」）与实现（判损坏重同步）矛盾，经查官方两套实现（C 库宏置 -1 整条失败；dlt-viewer Qt 路径整条失败）均与 core 现状一致，须修正注释、固化口径。

背景说明：最初触发本探索的「解码失败」真实样本未能取得，根因未定案；本 change 修的是解析口径偏离与可读性缺口，不承诺消除该症状，样本到手后另行回归。

## What Changes

verbose 参数解析严格对齐官方口径（`dlt_message_argument_print` 逐分支核实）：

- 分派改为官方 if 链固定优先序（字符串 > 布尔 > 有符号/无符号整数 > 浮点 > 原始字节 > 跟踪信息），多类型位置位时取优先序首个命中分支；数组（ARAY）与结构体（STRU）标志位被忽略，不影响分派
- VARI（变量信息）置位时先消费附加变量名字段（所有类型），数值类再消费单位字段；附加字段内容不进入消息正文
- FIXP（定点）为整数类修饰位：与 SINT/UINT 同置时先消费定点描述字段（TYLE 1/2/3 号 4 字节、4 号 8 字节、5 号 16 字节）后照常解析数值；FIXP 单独置位（无基本类型位命中）按无法解析处理
- TRAI（跟踪信息）改为 u16 长度 + 字符串文本呈现（原为十六进制）
- SINT/FLOA 端序按标准头 MSBF 标志位处理（修复现行恒小端的静默错值 bug）
- 无基本类型位命中、TYLE 宽度声明非法、参数或附加字段字节不足，均按损坏记录处理（重同步，与官方 `return -1` 一致）；浮点的非常规宽度（TYLE 1/2/5 号）按官方口径以对应宽度十六进制呈现，不判损坏
- 修正 `decode.rs` noar 超实场景注释，行为保持与官方一致（判损坏重同步）
- 合成样本生成器补充上述口径用例（含 MSBF、FIXP 修饰位、非常规宽度、损坏口径）

**呈现层保留偏差（有意不随本 change 对齐）**：布尔参数呈现 `true/false`（官方 `%d`）、字符串剥除尾部 NUL 与 UTF-8 BOM（官方原样进入文本）、浮点格式化沿用现行 `format_float`（官方 `%g`）。属呈现细节而非解析口径，core 更友好。

**非目标（out of scope）**：
- non-verbose 的 FIBEX 消息 ID 映射（独立大件）
- 裸流支持（存储头可选性变更涉及流式重同步语义重设计）
- DLT v2 协议支持（新存储头/新标准头，独立立项）

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `logcore/dlt-decode`：「payload 分派与级别映射」需求按官方 if 链优先序重写：辅助信息位按位处理（VARI 消费附加字段、FIXP 为整数类修饰位、TRAI 字符串呈现、ARAY/STRU 忽略）、多类型位按优先序取命中分支、SINT/FLOA 端序按 MSBF、无类型位命中与 TYLE 宽度非法按损坏记录处理（原「未识别降级不判损坏」口径废止，用户拍板 E1）。

## Impact

- 代码：`crates/core/src/format/dlt/decode.rs`（`parse_verbose_params` 重写分派与端序、注释修正）及其测试 `tests.rs`、合成样本生成器 `gen.rs`；无宿主（next/uicore/viewer）、MCP、C ABI 改动。
- 可观察行为变化：① verbose 辅助参数行由十六进制降级变为解析文本（TRAI 为文本、VARI 消费后正常解析、FIXP 数值正常解析）；② MSBF=1 记录的 SINT/FLOA 数值文本改变（原错值 → 正确值）；③ 原先「未识别降级」的记录（无基本类型位命中——含仅辅助位置位——与 TYLE 非法）现按损坏处理（计入损坏跳过、触发重同步）；④ 行形态、十一列、警告计数结构、级别映射均不变。
- 对外描述面核查：MCP 工具（list/rows/context/search）描述不含 DLT 参数级细节，无涉；两 README 无 DLT 解码行为描述，无涉；`logcore/dlt-decode` spec 即本 change 修改对象。
- 兼容性：MSBF 端序修复与损坏口径收紧为**行为变更**（旧输出文本会变）；其余为向后兼容的放宽（原降级的部分场景变为正常解析）。
