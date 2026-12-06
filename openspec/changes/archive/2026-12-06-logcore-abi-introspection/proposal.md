# Proposal

## Why

MCP 侧已实证部署的引擎 dll 新旧不一致：旧 dll 缺 `timeRange` / `crashKinds`，但当前没有任何版本或能力自省入口，只能靠字符串探针猜测部署的是哪一版（R18）。没有版本握手，任何新增导出都会被消费方硬绑，抬高所有宿主的最低 dll 版本；R7 及后续新增 ABI 导出都在等这个前置。

## What Changes

- **新增可选 C ABI 自省导出**：提供 `logcore_abi_info`，无句柄、任意状态可调用，返回引擎的 ABI 兼容版本、引擎版本与能力标识集合（JSON）。
- **能力标识覆盖可滞后的增量能力**：首版固定为 `crashKinds`、`queryAggregate`、`queryCrashes`、`startupMaintain`、`timeRange`；标识稳定、只增不改，移除或改名须提升 ABI 版本。
- **消费方按可选符号接入**：MCP 绑定表把该导出放入既有 `optionalFns`；符号缺失时按「旧引擎、能力未知」降级，不阻止 MCP 启动与既有工具工作。
- **MCP 可观测**：首次加载引擎时若自省可用，向诊断输出（stderr）记录 dll 路径与解析来源、ABI 版本、引擎版本与能力列表；不可用时记录「旧引擎、缺少自省」的降级说明。不改任何工具的名称、描述、入参或结果模式。
- **MCP 只记录不门控**：本 change 的 MCP 不设最低 ABI 版本、不按版本拒绝引擎；版本兼容校验留给后续 change，避免把「可观测」扩大成「强制升级」。
- **不抬高最低 dll 版本**：自省导出本身不是必需符号；next 与旧 viewer 不接入也不受影响，其绑定面与最低版本不变。

## Capabilities

### New Capabilities

- `logcore/abi-introspection`: 引擎 ABI 兼容版本、引擎版本与能力标识集合的自省契约，以及消费方对「自省符号缺失」的降级约定。

### Modified Capabilities

无。MCP 的对外工具契约不变；诊断输出现有规范已覆盖，不新增需求。

## Impact

- 代码：`crates/cabi/src/lib.rs`（新增导出与单元测试）、`mcp/src/logcore/binding.ts`（可选绑定、dll 路径保留与诊断记录）、`mcp/src/logcore/engine-worker.ts`（加载时记录诊断）；`mcp` 侧测试覆盖自省缺失、调用失败与在位三种路径。
- 对外描述面：不涉及 MCP 工具标题/描述/入参/结果模式、README 功能性描述；`mcp/src/logcore/binding.ts` 的注释需随可选符号清单更新；`docs/TESTING.md` 的用例计数按实际新增用例同批更新。
- 契约：新增一个可选导出，属增量 ABI；既有导出签名与行为不变。宿主未升级不会因该符号缺失而失败。

## Out of Scope

- R7 CrashKind 枚举化及其它新增导出。
- next / 旧 viewer 的自省接入；本次只保证符号可选、不抬高其最低 dll 版本。
- 把引擎版本或能力集合并进 MCP `info` 工具结果（会破坏空壳的引擎无关性，另立 change 评估）。
- 部署脚本、dll 版本一致性校验工具。
- MCP 的最低 ABI 版本门控（本 change 只记录诊断，不按版本拒绝引擎）。
- 把 Cargo workspace 版本纳入发版同步流程的规则调整（需另立规则变更，不在本 change 内）。
