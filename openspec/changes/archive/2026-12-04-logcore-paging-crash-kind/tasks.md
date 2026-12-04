# Tasks

## 1. 规范核对与校验

- [x] 1.1 核对 delta 与现状口径一致：`mcp-crash-kinds` 的对外契约（`java`/`native`/`anr`/`tombstone` 对应 `0`/`1`/`2`/`3`，集合之外为 `unknown` 且保留原数字）、Next 的字段注释与崩溃角标映射均与 delta 逐项对应；验证：三处检索结果无冲突（本 change 无代码改动，不建 worktree——纯规范文本，无可合入的代码分支）
- [x] 1.2 核查无其它对外描述面需要同步：`logcore/query` 与 `logcore/capture-read` 只声明与分页同构、未另立数字集合；`next/log-view-rendering` 只写类别名、不写数字；MCP 工具描述、README、字段注释均未把崩溃类别写成与本 delta 不同的集合；验证：检索 `crashKind` / 崩溃类别相关描述，无冲突项
- [x] 1.3 运行 `openspec validate logcore-paging-crash-kind --strict`，验证通过

## 2. 归档前置

- [x] 2.1 确认合入路径：目标分支 `master`——本 change 无代码分支，`master` 不产生代码合入；规范内容随 `openspec archive` 并入主规范（归档后核验移到 Workflow follow-up）

## Workflow follow-up

- 用户明确指示「可以归档」后执行 `openspec archive logcore-paging-crash-kind`，delta 并入 `openspec/specs/logcore/paging/spec.md`。
- 归档后核验主规范含崩溃类别取值集合与未知值口径，且无残留旧表述。
- 本 change 与 `crates/core` 的 `u8` → 枚举改造无关，后者另议。
