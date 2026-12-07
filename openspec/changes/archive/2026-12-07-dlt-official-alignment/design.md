# Design

## Context

DLT verbose 参数解析位于 `crates/core/src/format/dlt/decode.rs` 的 `parse_verbose_params`：按 Noar 逐参数读 TypeInfo（u32，端序随 MSBF），现行口径为「辅助结构位（ARAY=0x100 / VARI=0x800 / FIXP=0x1000 / TRAI=0x2000 / STRU=0x4000）任一置位 → 剩余 payload 全部按十六进制呈现并停止后续参数」；SINT/FLOA 恒小端；无类型位/TYLE 非法降级不判损坏。已与官方实现对标（dlt-viewer 源码克隆于 `.tmp-test/dlt-viewer-ref/`，仅作本地参考不入库），`dlt_common.c` `dlt_message_argument_print` 的 if 链逐分支核实：

- **分派为固定优先序**：STRG > BOOL > SINT|UINT > FLOA > RAWD > TRAI > `else return -1`（无基本类型位命中即整条失败）。多类型位置位自然取首个命中分支；ARAY/STRU 位不在 if 链判定内（被忽略）。
- **VARI**：各分支内均先消费 u16 名长 + 名；SINT|UINT 与 FLOA 分支再消费 u16 单位长 + 单位。BOOL、STRG、RAWD 只消费名。
- **FIXP**：仅 SINT|UINT 分支处理——消费定点描述字段（TYLE 1/2/3 号 4 字节、4 号 8 字节、5 号 16 字节，其余 `return -1`）后照常解析数值本身。FIXP 单独置位落 `else` 失败。
- **TRAI**：u16 长度 + `DLT_MSG_READ_STRING`（字符串直读进正文，非十六进制）。
- **TYLE 非常规宽度**：SINT|UINT 的 TYLE 5 号（128bit）按 hex 16 字节呈现；FLOA 的 TYLE 1/2/5 号按 hex 1/2/16 字节呈现；TYLE 0/6/7 号 `return -1` 失败。
- **端序**：SINT/UINT/FLOA 数值一律 `DLT_ENDIAN_GET_*`（随标准头 MSBF 位）。
- **失败语义**：宏 `DLT_MSG_READ_VALUE` payload 耗尽置 -1，调用点 `return -1` 整条失败；`qdltmsg.cpp` setMsg 参数循环同理。→ 无类型位、TYLE 非法、字节不足均判损坏重同步。core 现行「Noar 超实判损坏」与官方一致，`decode.rs:388` 的「按实际呈现」注释有误。

core 管线约束：解码器产出规范文本行（流式 feed/finish、零分配风格、损坏/超长跳过计数），行形态与十一列契约已在 spec 冻结——本 change 不得改变行形态与列语义。

## Goals / Non-Goals

**Goals:**
- verbose 解析严格对齐官方 if 链口径（分派优先序、VARI/FIXP/TRAI、损坏语义、MSBF 端序）
- 保持既有损坏/降级口径边界清晰：层序不可信（无法按官方口径解析）判损坏重同步
- 注释与实现一致，Noar 超实口径固化进 spec

**Non-Goals:**
- 不引外部 crate（esrlabs/dlt-core 仅作解析口径参考；其依赖树与消息模型不适配本管线）
- 不改行形态、列集、警告计数结构（正文内容与损坏计数变化除外）
- 呈现层偏差不对齐（布尔 `true/false` vs `%d`、NUL/BOM 剥除、浮点格式化）——属呈现细节，core 更友好
- 不支持 DLT v2、FIBEX、裸流（见 proposal 非目标）

## Decisions

- **D1 严格对齐官方 if 链分派（用户拍板）**：`parse_verbose_params` 按官方优先序重写分派（STRG > BOOL > SINT|UINT > FLOA > RAWD > TRAI），多类型位置位取首个命中分支；ARAY/STRU 位掩掉不参与分派；VARI 名字段消费覆盖字符串/布尔/整数/浮点/原始字节五类（含 BOOL），数值类再消费单位，**TRAI 分支不消费 VARI 附加字段**（名字字节按跟踪信息长度语义被读入文本——官方行为，同错同对）；FIXP 仅整数分支处理（消费描述字段后照常解析）；TRAI 改为 u16 长度 + 字符串文本呈现；浮点 TYLE 1/2/5 号按对应宽度 hex 呈现。替代方案（保留 AUX 位一票否决降级、或仅部分对齐）被否：用户明确「解析部分严格对齐官方」。理由：口径唯一，真实样本回归时有官方行为作唯一准绳，不猜。
- **D2 VARI 附加字段内容不进正文**：正文只呈现参数值文本，变量名/单位仅被消费跳过。理由：规范行是纯文本管线，name=value 形态会改变正文契约并波及测试与宿主呈现；消费跳过已满足「不降级」目标，后续若要呈现名/单位属行为变更另起 change。替代方案（name=value 呈现）被否：契约膨胀，收益存疑。
- **D3 ARAY/STRU 忽略 = 按基本类型解析单值**：与官方一致（if 链不含 ARAY/STRU 分支，直接按基本类型读）。数组/结构体的多元素展开不在官方口径内，MUST NOT 自行发明。后果：多元素数组只解出首元素，其余字节继续按后续参数解析——与官方同错同对，对齐优先。
- **D4 无法按官方口径解析即判损坏（用户拍板 E1）**：无基本类型位命中（含 FIXP 单独置位）、TYLE 宽度声明非法（0/6/7 号）、参数字节不足、附加字段字节不足，一律返回 None 判损坏重同步，与官方 `else return -1` 一致。**推翻现行「类型不可识别降级不判损坏」原则**（原 spec 条款随本 change 废止）。理由：口径唯一性优先；resync 有魔数锚点，级联丢失风险可控；写入器系统性写错的极端场景接受「全军覆没」并以官方行为为解释。
- **D5 合成样本覆盖先行**：`gen.rs` 补用例（TRAI 文本负载、VARI+STRG、VARI+SINT 含名+单位、VARI+BOOL、VARI+RAWD、FIXP+SINT、ARAY|SINT、STRU|UINT、SINT/FLOA 的 MSBF、FLOA TYLE_8BIT、无类型位、TYLE 非法、FIXP 单独置位），测试先行锁定正文形态与损坏计数，再动解析。沿用既有 gen/tests 模式。
- **D6 SINT/FLOA MSBF 端序修复并入本 change（用户拍板 F1）**：有符号整数与浮点按标准头 MSBF 位选择端序，与 UINT 既有实现同构。属真 bug 修复（MSBF=1 记录的数值静默错值），与分派重写同函数同批实施，拆开反而两次跑全量。
- **D7 呈现层偏差保留**：布尔 `true/false`、字符串剥尾部 NUL 与 BOM、浮点 `format_float` 均不对齐官方（`%d`、原样含 NUL、`%g`）。呈现细节非解析口径，改动只增测试面无行为收益；spec 不锁死呈现细节。

## Risks / Trade-offs

- [损坏口径收紧可能让「写入器系统性写错 TYLE/类型位」的文件全军覆没] → 与官方行为完全一致（同错同对）；resync 魔数锚点限制级联范围；真实样本回归时验证。
- [VARI 字段形状在真实 ECU 上有变体（如无单位的数值类）] → 附加字段长度以声明值为准消费，形状不符按 D4 判损坏；真实样本回归时再评估是否放宽。
- [MSBF 端序修复改变既有输出文本] → 修复对象本就是错值；合成用例锁定新口径，主树既有 MSBF 用例（若有）随 1.2/2.x 调整。
- [注释修正不属行为变更，无测试可锁] → 以代码评审把关；spec 场景「参数声明个数超出实际判损坏」固化口径。
- [TRAI 由 hex 改文本呈现改变既有输出] → 官方口径即准绳；gen.rs 既有 TRAI 用例随 1.1 更新。

## Migration Plan

单 crate 内聚改动：wt 分支实施 → 合成用例全绿 → 主树全量测试（CI 口径）→ 用户验收 → 归档。无数据迁移。wt 合入 master 后按用户拍板同步 release `logcore.dll` 到 mcp 部署副本的 `vendor/`（沿备份惯例，不覆盖旧备份并注明 profile）——本 change 虽不动 `mcp/`，但 DLT 解析增强直接改变 MCP rows 的消息正文输出，同步使部署副本与主树引擎能力对齐。

## Open Questions

（无）
