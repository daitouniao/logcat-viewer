# Proposal

## Why

`logcore/paging` 的「崩溃摘要字段」需求只要求页随行携带「崩溃类别」，未定义类别的取值集合与未知值口径。该类别经 C ABI 以 1 字节整数下发，是宿主必须能分支的对外契约：MCP 侧在途 change `mcp-crash-kinds` 已写死 `0`/`1`/`2`/`3` 与 `unknown` 行为，Next 侧在字段注释与角标映射里同样写死这四个数字。三份各自维护的映射没有权威依据，新增或调整类别时无法判断谁对谁错。本 change 只补齐这条契约缺口，不改任何行为与代码。

## What Changes

- 在 `logcore/paging` 的「崩溃摘要字段」需求中写明崩溃类别的取值集合与含义：`0` = Java、`1` = Native（原生崩溃）、`2` = ANR、`3` = Tombstone。
- 写明未知值口径：引擎给出集合之外的编码时，宿主 SHALL 按未知类别呈现，MUST NOT 拒绝该页或报错，且 MUST 能获知引擎给出的原始编码。
- 写明取值集合的稳定性约束：新增或调整类别属对外契约变更，须经规范变更，宿主不得自行扩展含义。
- 明确非目标：不改崩溃识别判据、不改页二进制布局与字段宽度、不改引擎内部类型表示、不触碰其它字段（级别、进程、线程、tag）的取值定义、不改任何宿主代码。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `logcore/paging`: 「崩溃摘要字段」需求补充崩溃类别的取值集合、各值含义、未知值容错与原始值保留口径。

## Impact

- 仅规范文本：归档时更新 `openspec/specs/logcore/paging/spec.md`，无代码、无 ABI、无测试改动。
- 取值集合只在分页能力定义：`logcore/query` 与 `logcore/capture-read` 已分别声明查询页、采集页与分页同构，取值集合随分页能力继承，不重复落文。
- 对外描述面核查：MCP 的 `mcp-crash-kinds` 契约（`java`/`native`/`anr`/`tombstone` 与数字 `0`–`3` 的对应）与 Next 的字段注释、崩溃角标映射均已按同一集合实现，与本规范一致，无需改动；本规范成为其权威依据。MCP 规范定义对外表示、本规范定义引擎下发值，两者职责不同，接受一致的双写，不互相引用。
- 本 change 不修改 `crates/core` 的 `u8` 表示与内部常量，该项另议（保持 spec-only，不混入代码改造）。
