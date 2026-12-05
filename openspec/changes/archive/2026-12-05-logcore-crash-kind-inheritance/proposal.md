# Proposal

## Why

change `logcore-paging-crash-kind` 已归档，`logcore/paging` 的「崩溃摘要字段」需求明文了崩溃类别的整数编码取值集合（`0` = Java / `1` = Native / `2` = ANR / `3` = Tombstone）、集合外按未知类别呈现且不得拒绝该页或报错、原始编码须可获知。核查发现两处缺口：

1. **继承链只到「同构」，没到「取值集合」**。`logcore/query` 的「结果分页」与 `logcore/capture-read` 的「页内容与文本来源」都只声明「与分页同构、携带崩溃摘要」，没有任何一处明写崩溃类别的编码取值集合与分页能力一致。现在能推出来，但只要同构表述被改动、或新增一个不声明同构的读面，链就断了。
2. **core 规范自身留了一个状态没覆盖**：规范同时规定「新增或调整类别须经规范变更」与「集合之外的编码宿主按未知类别呈现」。当 core 新增第 5 类并走完规范变更后，paging 规范的集合已含新编码，但**没规定宿主没跟进怎么办**——宿主若未更新映射，会把新编码当「集合之外」按未知呈现；而按前一条，那个编码是有明确含义的已知类别。规范未覆盖「宿主滞后于 core 规范变更」这一状态。

## What Changes

- **`logcore/paging`「崩溃摘要字段」**：补写宿主滞后状态的处理——类别经规范变更新增或调整后，宿主尚未在其映射中同步该类别时，该编码 SHALL 按未知类别呈现，且宿主 MUST NOT 自行推断其含义；宿主同步后方可呈现该类别的含义。
- **`logcore/query`「结果分页」**：明文写页内崩溃摘要的类别编码取值集合 SHALL 与分页能力一致。
- **`logcore/capture-read`「页内容与文本来源」**：明文写采集源页内崩溃摘要的类别编码取值集合 SHALL 与分页能力一致。

**引擎侧零改动**：本 change 只改规范文本，不动 `crates/`、不改 C ABI、不改页布局、不改任何代码行为。

## Capabilities

### New Capabilities

（无。本 change 只补充既有能力的契约细节，不引入新能力。）

### Modified Capabilities

- `logcore/paging`: 「崩溃摘要字段」补写宿主未同步新增类别时的呈现与推断限制。
- `logcore/query`: 「结果分页」明文继承分页能力的崩溃类别编码取值集合。
- `logcore/capture-read`: 「页内容与文本来源」明文继承分页能力的崩溃类别编码取值集合。

## Impact

- 仅规范文档：`openspec/specs/logcore/paging/spec.md`、`openspec/specs/logcore/query/spec.md`、`openspec/specs/logcore/capture-read/spec.md` 在归档时更新。
- 无代码、无 ABI、无测试改动：三个需求描述的既有行为均已实现，本 change 只把隐含推导改为明文，并补一条此前未覆盖的状态规则。
- 无新增依赖、无数据迁移、无持久状态变更。

## 非目标（Out of Scope）

- **宿主命名表示与 core 编码集合的规范绑定**——经决策**不建立**：core 规范只定义引擎下发面，宿主表示由各宿主能力自行定义，二者不互相引用（保持 `logcore-paging-crash-kind` 的既有分工）。跨宿主语义一致性由各自的对照表与单元测试守护，不靠规范互引。
- **`crates/core` 的类别枚举化**（`u8` → `CrashKind`）与名字函数导出——属较大改动（改 `crates/`、跨 3+ 文件），另议。
- **MCP 与 Next 的规范文本**——MCP 侧的对外表示由 change `mcp-crash-kinds` 承担、界面侧由界面能力自身定义，本 change 不动。
- **崩溃类别的判定逻辑、页布局与字段宽度**——完全不动。
- **`logcore/capture-promote` 与 `logcore/live-filter`**——二者经「与查询/采集页同构」的链条继承取值集合，不另立条目。

## 已知代价与约束

本 change 把「宿主未同步新增类别」的呈现方式定死为「按未知呈现 + 不得自行推断」。代价是：core 新增类别后，宿主在完成映射同步之前会把该类别呈现为未知——这是刻意的保守取舍（宁可少说、不可说错），换来的是任何宿主都不会对未知编码给出未经规范确认的含义。
