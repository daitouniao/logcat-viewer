# Tasks

> 实施标识：分支 `wt/mcp-filter-contract-align`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 本轮范围硬约束：**不改过滤能力集合**（不新增过滤列、不改匹配语义）、**不动 Rust 代码**、**不改任何工具的入参字段集合与结果形状**。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-filter-contract-align`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`npm --prefix mcp ci` + `npm --prefix mcp run build` + `npm --prefix mcp test` 全绿并记录口径数字；确认 `crates/` 工作区无改动（本 change 不触 Rust）
- [x] 1.3 确认前置：`logcore-crash-filter`（引擎侧崩溃类别过滤）与 `mcp-crash-kinds`（行记录崩溃类别命名枚举）已合入目标分支；二者是本 change 引用引擎取值口径与类别集合的前提

## 2. 服务端空条件判定与服务端口径对齐（design D2 / D6）

- [x] 2.1 `mcp/src/tools/search.ts`：有效条件判定补齐级别列的「全选即不生效」特判——级别条件恰好覆盖全部合法取值（1..=7）时该列视为不生效；其余列判定不变（元素/值非空即有效，`markedOnly` 为 `true` 即有效）；在函数注释中锚定「以引擎过滤的判空谓词为准」的约定；验证：新增用例断言 `{"levels":[1,2,3,4,5,6,7]}` 被判为空条件
- [x] 2.2 同上：确认判定入口的单一性——`rows` 的过滤条件复用同一判定函数，改动只落一处；验证：`rows` 与 `search` 对同一条件给出相同的空/非空判定结果
- [x] 2.3 确认不误伤：非全选的级别条件（如 `{"levels":[3]}`）、分钟条件、崩溃类别条件、对象列条件、`markedOnly` 条件均仍判为有效；验证：新增用例逐类断言

## 3. 描述面补写（design D3 / D4 / D5）

- [x] 3.1 `mcp/src/tools/search.ts`：描述补写——过滤条件的取值域（级别取值范围、分钟取值范围、崩溃类别编码取值集合），以及文档标识入参的语义（作用于指定文档、缺省作用于当前驻留文档）与填错时的失败形态；沿既有段落最小 diff 追加，不整段重写；验证：描述含新增表述的断言用例通过
- [x] 3.2 `mcp/src/tools/rows.ts`：描述补写——过滤条件的取值域（与 `search` 同口径，可表述为「同 `search` 的条件取值域」）与文档标识入参语义；验证：描述含新增表述的断言用例通过
- [x] 3.3 `mcp/src/tools/context.ts`：描述补写——文档标识入参语义；验证：描述含新增表述的断言用例通过
- [x] 3.4 `mcp/src/tools/export.ts`：描述补写——过滤条件的取值域与文档标识入参语义；验证：描述含新增表述的断言用例通过
- [x] 3.5 `mcp/src/tools/marks.ts`：描述补写——文档标识入参语义；验证：描述含新增表述的断言用例通过
- [x] 3.6 `mcp/src/tools/list.ts`：描述一致性核查——`list` 不接受文档标识入参（其入参只有路径），确认无需补写该语义；记录核查结论
- [x] 3.7 描述长度核对：补写后核对 7 个工具的描述总长，记录各工具长度；若某工具描述显著膨胀则标记为下一轮专门处理项，不在本 change 内重写；记录核对结论

## 4. 规范与描述一致性核查

- [x] 4.1 `openspec/specs/mcp/log-access/spec.md` 的条件列清单与工具描述、引擎实现三者对齐核查：逐列确认 `msg` / `tags` / `pids` / `tids` / `levels` / `minutes` / `crashKinds` / `markedOnly` 在规范、描述、引擎三处均有对应且无冲突；验证：核查结论成文且无未决项
- [x] 4.2 确认 `crashKinds` 的取值集合描述与行记录所携带的崩溃类别取值集合同源（`java` / `native` / `anr` / `tombstone` / `unknown` 对应编码 0/1/2/3）；验证：新增断言用例比对两者取值集合
- [x] 4.3 描述面同步核查（proposal 规则）：核查本 change 未触及的其余描述表述（缺省值、页大小上限、截断口径、标记来源与持久化口径）仍与实际行为一致；把核查结论补入 design.md 的 D8 明细；验证：核查结论成文
- [x] 4.4 确认与在途 change `mcp-crash-stats` 的边界无重叠：后者只消费崩溃类别取值集合、不定义过滤条件列，本 change 定义条件列；核对后者的 specs delta 不与本 change 重复定义同一需求；验证：核对结论成文

## 5. 测试与回归

- [x] 5.1 `mcp/test/`：新增空条件判定的用例——「非空但等价于空」的级别组合被拒绝（`TOOL_FAILED`），且不返回文档总行数；验证：对应断言用例通过
- [x] 5.2 `mcp/test/`：新增崩溃类别条件的用例——以 `{"crashKinds":[0]}` 提交计数不被判为空条件，且命中行不含无崩溃标记的行（需 dll 门控的端到端用例按既有惯例跳过计数）；验证：契约用例通过，端到端用例在 dll 缺失时按既有口径跳过并计数
- [x] 5.3 `mcp/test/`：新增描述断言——取值域与文档标识语义的表述在位（按 `mcp-tool-docs-sync` 建立的防漂移惯例补正向关键句断言）；验证：对应断言用例通过
- [x] 5.4 `mcp/test/`：既有描述断言（`marks.test.ts` / `crash-kinds.test.ts` / `export.test.ts`）按新文案同步更新，更新后断言口径不变、不放宽；验证：全量测试通过
- [x] 5.5 `npm --prefix mcp test` 全量通过并报告口径数字（对比基线，无新增失败）；确认 `git status` 显示 `crates/` 无改动

## 6. 收口

- [x] 6.1 `mcp/README.md` 核查：README 未逐列枚举过滤条件，确认无需因本 change 改动；记录核查结论
- [x] 6.2 wt 合入目标分支：`git merge wt/mcp-filter-contract-align` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`；本 change 未动 Rust 代码仍须全绿）；验证：master 上 `npm --prefix mcp test` 通过、合入提交在位

## Workflow follow-up

- 部署副本同步（已按 AGENTS.md §2.7 于 apply 收口后执行）：原 `dist` 已备份为 `dist.bak-20261205-221810`，wt 构建产物 94 个文件已逐文件同步至部署目录 `dist`（无陈旧文件）；冒烟 13 项全通过——工具清单 7 个齐全、`search`/`rows`/`export` 描述含取值域、`search`/`rows`/`context`/`export`/`marks` 描述含文档标识语义与 `TOOL_DOC_NOT_FOUND`、全选级别条件按空条件拒绝且不返回计数、非全选级别条件仍可计数；引擎 dll 未变（`vendor/logcore.dll` 不涉及本 change）。归档时无需重复部署，除非归档前代码再变更。
- 归档顺序：本 change 与在途 change `mcp-crash-stats` 无归档先后依赖（后者消费类别取值集合，本 change 定义条件列），但需在后者归档前完成本 change 的规范更新，避免 `mcp-crash-stats` 归档时 `mcp/log-access` 主规范状态与描述不一致。
