# Tasks: mcp-filter-surface

- [x] 0.1. 在仓库主分支拉出独立 worktree 实施本 change：分支 `wt/mcp-filter-surface`（路径以 `git worktree list` 为准），目标合入分支为主分支。

## 1 工具层

- [x] 1.1. `mcp/src/tools/search.ts`：修正 `isEmptyCondition`——有效条件白名单：任一数组列（`levels`/`minutes`）元素非空 ∨ 任一对象列（`pids`/`tids`/`tags`/`msg`）`values` 非空 ∨ `markedOnly === true`（与引擎判空谓词逐键一致，design D1）；保持「空条件 → `TOOL_FAILED` + 现有英文消息」的拒绝路径不变。测试名：`search count tool` 系列补用例（数组列条件接受、`markedOnly` 单传接受、空对象与全空列拒绝）。
- [x] 1.2. `mcp/src/tools/rows.ts`：`filter` 携带时复用 1.1 判定函数，空 filter → `TOOL_FAILED`（消息复用 `search` 文案，design D4）；参数校验（空 filter、`start=0`）提前到 doc 校验之前，与 `search` 顺序对齐（design D5）；判定函数从 `search.ts` 导出共享。测试名：`rows tool` 系列补用例（空对象拒绝、数组列条件放行）。
- [x] 1.3. `mcp/src/tools/search.ts` 与 `rows.ts` 工具描述改写（design D3）：`search` 写全条件形状（列键名、`msg.mode` 双模式、`op`/`exclude`/`case`、空条件口径、`markedOnly` 现状说明），`rows` 回指 `search` 并补正则提及与空 filter 拒绝口径；描述不复制引擎边界数值（超限由引擎拒绝透传）。

## 2 测试

- [x] 2.1. dll 门控 e2e（`log access e2e` 系列补用例）：正则模式计数（`mode:"regex"` 命中口径）、列条件与正文条件相交计数（`{"levels":[3],"msg":{...}}` 只计同时满足行）、无效正则（`(abc`）返回 `TOOL_FAILED` 且描述含引擎拒绝原因；dll 缺失时 skip 计数。
- [x] 2.2. 既有用例口径核对：`search count tool` / `rows tool` / `log access e2e` 现有用例语义不受空条件判定修正与 rows 空 filter 收口影响（既有用例均传非空对象列条件、rows 无空 filter 用例）；如有断言依赖旧行为则随本 change 修订并注明。

## 3 收口

- [x] 3.1. 全量测试通过（受影响类全过 + 全量无新增失败；`npm test` 有 dll 口径 + 纯契约口径各跑一遍），将 `wt/mcp-filter-surface` 合入主分支。
