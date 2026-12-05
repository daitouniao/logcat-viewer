# Tasks

> 实施标识：本 change 为 **spec-only**（纯规范文本），无可合入的代码分支，按既有先例不建 worktree；主规范内容随 `openspec archive` 并入。
> **design 有意跳过**：本 change 只做契约文字的补写，不含任何需要取舍的技术方案（无代码、无 ABI、无布局变更、无新依赖），无可设计之处；跳过原因记在此处以留可追溯性。
> 依赖状态：change `logcore-paging-crash-kind` 已归档（`logcore/paging` 的崩溃类别取值集合已入库），本 change 在其之上补两处缺口。
> 本轮范围硬约束：**不改 `crates/` 下任何文件**、不改 C ABI、不改页布局与字段宽度、不改任何代码行为。

## 1. 规范核对

- [x] 1.1 核对 delta 与现状行为一致：`logcore/query` 与 `logcore/capture-read` 的页内容本就与文件源分页同构，崩溃类别编码本就同源；本 change 只把隐含推导改为明文，不要求任何代码改动；验证：逐条比对主规范现状表述，确认无新增行为要求（2026-12-05 已核对，实际无代码改动）
- [x] 1.2 核对 `logcore/paging` 的新增状态规则不与既有条款冲突：既有条款已规定「集合之外的编码按未知类别呈现」；新增条款规定「宿主未同步新增类别时同样按未知呈现且不得自行推断」，二者一致不矛盾；验证：通读修改后需求全文，无互斥表述（2026-12-05 已核对）
- [x] 1.3 核对未越界到非目标：确认 delta 中不含宿主命名表示与 core 编码集合的绑定句（经决策不建立）、不含 `crates/` 枚举化要求、不改 MCP 与 Next 的规范文本；验证：检索 delta 全文，无越界条款（2026-12-05 已核对）
- [x] 1.4 运行 `openspec validate logcore-crash-kind-inheritance --strict`，验证通过（2026-12-05 通过）

## 2. 归档前置

- [x] 2.1 确认合入路径：目标分支 `master`——本 change 无代码分支，`master` 不产生代码合入；规范内容随 `openspec archive` 并入主规范（归档后核验移到 Workflow follow-up）
- [x] 2.2 归档后核验主规范：`logcore/paging` 含宿主未同步新增类别的呈现与推断限制；`logcore/query` 与 `logcore/capture-read` 含崩溃类别编码取值集合的明文继承；无残留旧表述（2026-12-05 归档后已核验：三处均命中，paging 仅补「非崩溃行不带摘要」句，无重复场景）

## Workflow follow-up

- 用户明确指示「可以归档」后执行 `openspec archive logcore-crash-kind-inheritance`，三个 delta 并入对应主规范。
- 本 change 与 `crates/core` 的 `u8` → 枚举改造无关，后者另议；与 MCP 侧的 `mcp-crash-kinds` 无冲突（后者定义 MCP 对外表示，本 change 定义引擎下发面与宿主继承，二者按既有分工不互相引用）。
- **2026-12-05 协调**：`logcore-crash-attribution` 已归档，其「摘要只归属崩溃块头行」句与 3 个归属场景已并入本 change 的 `logcore/paging` MODIFIED 块；本 change 归档时 MUST 保留这些内容，不得整块覆盖丢失。
- **2026-12-05 归档前核对**：该次归档（`dbbd163`）已把上述归属内容以独立需求「崩溃块归属」并入主规范，同时主规范「崩溃摘要字段」已含有本 change 的宿主滞后条款与对应场景。为避免归档时在「崩溃摘要字段」下重复同一批归属场景，本 change 的 `logcore/paging` delta 已裁剪为与主规范现状等价的 9 个场景（仅保留 Java/Native/ANR/Tombstone/异常缺失/未知/未同步/同步/非崩溃行）；归属场景仍完整保留在主规范「崩溃块归属」需求中，无内容丢失。
