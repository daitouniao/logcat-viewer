# Tasks

> 实施标识：分支 `wt/mcp-tool-schema-surface`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 本轮范围硬约束：**不改任何工具的字段集合、缺省值、校验规则、结果形状与错误码取值**；只动「声明怎么被表达」与「声明与运行时是否一致」。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-tool-schema-surface`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`npm --prefix mcp ci` + `npm --prefix mcp run build` + `npm --prefix mcp test` 全绿并记录口径数字；确认 `crates/` 工作区无改动（本 change 不触 Rust）
- [x] 1.3 确认前置：`mcp-crash-kinds`（行记录崩溃类别命名枚举）与 `mcp-error-field-mapping`（错误描述字段归属）的实现已合入目标分支；二者构成本 change 的出参模式与错误描述基础（该两项已归档并合入 master，此处仅作基线确认，不作交叉引用）
- [x] 1.4 确认工具集合与边界（design D10）：开工前确认在途 change `mcp-crash-stats` 是否已合入 `master`。**未合入**：本 change 按当前已注册的 7 个工具执行（`info`/`list`/`search`/`rows`/`context`/`export`/`marks`）。**已合入**：本 change 的工具集合顺延为 9 个，须在 tasks 3.x / 4.x / 5.x 增补 `crashes` / `summarize` 两个新工具的入参属性描述、严格模式与对应断言后方可收口。对方新增工具的声明面合规由其所属 change 承担，本 change 不越界；规范一律按「已注册工具」表述，不锁死工具个数。验证：开工前记录判定结论与依据（合入状态），据此确定本轮工具清单

## 2. 出参模式进入协议面（design D1 / D2）

- [x] 2.1 `mcp/src/server.ts`：在 `tools/list` 处理器中为每个工具增返其出参模式的 JSON Schema——转换路径与现有入参模式转换同构（`z.toJSONSchema` + 「根必须为对象」断言），转换失败按编程错误抛出而非静默跳过；验证：`tools/list` 返回的每个工具条目含 `outputSchema` 字段且 `type` 为 `object`
- [x] 2.2 `mcp/src/server.ts`：出参模式与该工具调用结果的结构化内容满足**模式字段集 ⊇ 实际返回字段集**——实际返回不得出现模式未声明的字段；模式中声明的条件性字段在调用结果中可以不出现（`search` 的 `row` 仅 resolve 模式返回、`export` 的 `warnings` 为可选字段，属正常差异而非不一致）。对已注册工具逐一核对；验证：新增用例断言「实际返回字段集 ⊆ 出参模式顶层属性集」，并对 `search`（count 与 resolve 两形态）与 `export`（含/不含 warnings）分别覆盖
- [x] 2.3 出参模式不做额外精简：行记录对象带透传语义（允许附加属性），转换后如实体现；验证：`rows`/`context` 的出参模式中行记录属性允许附加属性，不被静默裁剪

## 3. 入参属性级描述（design D3 / D4）

> 本节工具清单按 tasks 1.4 的判定结果确定；属性描述一律用**中文**（与既有源码注释的语义来源同语种）。

- [x] 3.1 `mcp/src/tools/list.ts`：`path` 属性补 `.describe()`，承载「绝对路径；省略则查询当前驻留文档」的语义；源码注释同步精简，避免与描述文本重复；验证：转换后的入参模式中 `path` 带非空 `description`
- [x] 3.2 `mcp/src/tools/search.ts`：`doc` / `mode` / `query` / `anchor` 四个属性补 `.describe()`，分别承载「文档标识，缺省作用于当前驻留文档」「结果形态，缺省计数」「匹配条件，至少含一个有效条件」「定位锚点行号，1 基，仅定位模式使用」的语义；验证：四个属性均带非空 `description`
- [x] 3.3 `mcp/src/tools/rows.ts`：`doc` / `start` / `end` / `count` / `filter` 五个属性补 `.describe()`，承载行号基、缺省值、互斥关系与上限语义；验证：五个属性均带非空 `description`
- [x] 3.4 `mcp/src/tools/context.ts`：`doc` / `anchor` / `before` / `after` 四个属性补 `.describe()`，承载锚点必填与前窗/后窗缺省/上限/取 0 语义；验证：四个属性均带非空 `description`
- [x] 3.5 `mcp/src/tools/export.ts`：`doc` / `path` / `overwrite` / `filter` 四个属性补 `.describe()`，承载目标路径必填、覆盖缺省、过滤省略即全量的语义；验证：四个属性均带非空 `description`
- [x] 3.6 `mcp/src/tools/marks.ts`：`doc` / `action` / `row` / `anchor` 四个属性补 `.describe()`，承载动作取值与各自的条件必填关系（`mark`/`unmark` 需 `row`，`next`/`prev` 可选 `anchor`）；验证：四个属性均带非空 `description`
- [x] 3.7 `mcp/src/tools/info.ts`：空入参模式保持不变（无可描述属性），确认转换后仍为合法对象模式；验证：转换无异常且 `properties` 为空
- [x] 3.8 属性级描述与工具描述散文分工核对：判定标准为**不矛盾、且不重复跨参数用法引导**——散文已有的文档标识缺省语义与过滤条件取值域属既有事实，属性描述复述这些参数语义允许；被禁止的是把跨参数的用法引导（如「先用 search 计数再分页」）抄进属性描述。确认无同一句用法引导在两处重复；验证：人工核对已注册工具的属性描述与描述散文，核对结论写入 design.md 的 D8 明细段（结论落点固定在 design.md，不散落到别处）

## 4. 未知键口径统一（design D5 / D6）

> 本节工具清单按 tasks 1.4 的判定结果确定（未合入对方时为除 `list` 外的 6 个工具：`search` / `rows` / `context` / `export` / `marks` / `info`）。

- [x] 4.1 `mcp/src/tools/search.ts`：入参模式改为严格模式，未知键不再被静默丢弃；验证：携带未声明键的调用返回 `TOOL_FAILED` 且错误描述含该键名
- [x] 4.2 `mcp/src/tools/rows.ts`：同上（含 `filter` 对象内部的未知列键——过滤条件为按列分键透传引擎，未知列键仍由引擎拒绝，本条只管工具自身入参键）
- [x] 4.3 `mcp/src/tools/context.ts`：同上
- [x] 4.4 `mcp/src/tools/export.ts`：同上
- [x] 4.5 `mcp/src/tools/marks.ts`：同上
- [x] 4.6 `mcp/src/tools/info.ts`：入参模式改为严格模式（其入参为空对象，当前同样静默丢弃未知键；不改其字段集合，仍无任何可描述属性）；验证：携带未声明键的调用返回 `TOOL_FAILED` 且错误描述含该键名
- [x] 4.7 `mcp/src/tools/list.ts`：已是严格模式，确认口径未变（既有行为保持）
- [x] 4.8 `mcp/src/server.ts`：确认参数类失败的错误描述渲染对未知键给出可定位文案——严格模式的校验问题消息形如 `Unrecognized key: "…"，路径为空时按 `(root)` 前缀渲染，键名仍可见；验证：新增用例断言错误描述含被拼错的键名

## 5. 测试与描述面同步核查

- [x] 5.1 `mcp/test/`：新增列举出参模式的用例——`tools/list` 每个工具条目含 `outputSchema`、根为对象、且**出参模式顶层属性集 ⊇ 该工具调用结果的结构化内容字段集**（实际返回不得出现模式未声明的字段；`search` 的 `row`、`export` 的 `warnings` 为条件性字段，允许模式有而结果无）；验证：对应断言用例通过
- [x] 5.2 `mcp/test/`：新增入参属性描述的断言——已注册工具的每个入参属性都有非空 `description`（`info` 除外，其无可描述属性）；验证：对应断言用例通过
- [x] 5.3 `mcp/test/`：新增未知键拒绝的断言——**全部已注册工具**（含 `info`）携带未声明键返回 `TOOL_FAILED`、错误描述含键名，且不产生部分结果；另断言过滤条件对象内的未知列键由引擎侧拒绝、错误码同为 `TOOL_FAILED`；验证：对应断言用例通过
- [x] 5.4 描述面同步核查（proposal 规则）：逐条核对已注册工具描述散文中提及的过滤条件列、缺省值、页大小上限、截断口径、崩溃四字段、标记来源与持久化口径与实际行为一致；**核查基线为现状散文**——文档标识的缺省语义与失败形态、过滤条件取值域（levels 1–7 / minutes 0–59 / crash kinds 0–3）已在位，本 change 不重复处理；把核查结论写入本 change 的 design.md 的 D8 明细段（结论落点固定在 design.md）；验证：核对结论成文且无未决项
- [x] 5.5 `mcp/test/`：新增出参模式转换失败的用例——注入一个转换后根类型非对象的出参模式（或等效的探针），断言 `tools/list` 整体失败而非静默跳过该工具；验证：对应断言用例通过
- [x] 5.6 `mcp/test/`：既有描述断言（`marks.test.ts` / `crash-kinds.test.ts` / `export.test.ts`）在描述文案未改动的前提下应仍全绿；若因属性描述引入而需调整，仅作最小对齐，不改断言口径

## 6. 回归与收口

- [x] 6.1 `npm --prefix mcp test` 全量通过并报告口径数字（对比基线，无新增失败）；确认 `git status` 显示 `crates/` 无改动
- [x] 6.2 `mcp/README.md` 核查：README 的工具清单（`list`/`search`/`rows`/`context`/`export`/`marks` 与自述工具）与实际注册工具一致，本 change 不增删工具故无需改；记录核查结论
- [x] 6.3 契约版本核对：确认 `mcp/src/contract.ts` 的 `CONTRACT_VERSION` 保持 `0.2.0`（design D9 的判定链），本 change 未触发递增；验证：确认后记录结论
- [ ] 6.4 wt 合入目标分支：`git merge wt/mcp-tool-schema-surface` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`；本 change 未动 Rust 代码仍须全绿）；验证：master 上 `npm --prefix mcp test` 通过、合入提交在位
- [x] 6.5 测试文档数字联动：按 AGENTS.md §3.4「用例数一变即更新」，把本次 MCP 用例数变化写入 `docs/TESTING.md` 的 MCP 节实测记录，并同步 README 中的测试数字/徽章；验证：数字与实测一致、两处 README 同步

## Workflow follow-up

- 部署副本同步（归档时随归档指令一并确认）：先备份 `D:\06.install\LogcatUse\logcat-mcp\dist` 为 `dist.bak-YYYYMMDD`，再同步 wt 构建产物；冒烟须显式断言部署副本中 `tools/list` 返回含 `outputSchema`、入参属性带 `description`、未知键被拒（沿 `mcp-tool-docs-sync` 的 D6 惯例，不只做工具清单冒烟）；引擎 dll 不变。
- 描述散文层的措辞补写（文档标识语义、过滤条件取值域披露）与 `mcp/log-access` 规范层的 `crashKinds` 列清单已在此前的 change 中合入 master（design D8.1），本 change 不重复处理这两项。
- 与在途 change `mcp-crash-stats` 的边界见 design D10：本 change 先行、对象为落地时已注册的工具集合；对方新增工具的声明面合规由对方承担，引用为单向声明，不在对方 change 中回引。
