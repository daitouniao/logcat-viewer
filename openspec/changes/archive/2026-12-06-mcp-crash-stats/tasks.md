# Tasks

> 实施标识：分支 `wt/mcp-crash-stats`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 依赖状态：引擎侧分析原语**已落地并归档**（`logcore_query_aggregate` / `logcore_query_crashes`，契约见 `logcore/aggregation`）；本轮在 MCP 侧绑定并消费，Rust 侧零改动。
> 类别表示依赖：行记录中崩溃类别的命名枚举与对照表由 change `mcp-crash-kinds`（已归档）承担，本 change 只消费其取值集合与对照表（design D13）。
> 本轮范围硬约束：**不改 `crates/` 下任何文件**（design D1）。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-crash-stats`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`npm --prefix mcp ci` + `npm --prefix mcp run build` + `npm --prefix mcp test` 全绿并记录口径数字（同基点基线 253 条用例，本 change 后 267 条）；确认 `crates/` 工作区无改动（`git status` 核查，本 change 不触 Rust）
- [x] 1.3 确认引擎产物含分析原语：当前部署/开发档 `logcore.dll` 导出 `logcore_query_aggregate` 与 `logcore_query_crashes`（缺失时按 tasks 3.4 的降级路径验证）

## 2. 引擎绑定与操作透传（design D10）

- [x] 2.1 `mcp/src/logcore/binding.ts`：以**可选符号**方式绑定 `logcore_query_aggregate` 与 `logcore_query_crashes`（签名沿 `logcore_free_string` 的可释放字符串约定：入参 JSON 字符串 + 出参 JSON 字符串，调用前清空出参）——沿既有 `startupMaintain` / `abiInfo` 的 `tryBind` 做法，符号缺失不抛错、不阻断引擎加载；验证：符号存在时可解析，缺失时构造成功且记诊断
- [x] 2.2 `mcp/src/logcore/engine-worker.ts`：新增对应引擎操作分发（`queryAggregate` / `queryCrashes`），参数为查询槽位号与请求 JSON 文本，返回解析后的 JSON 值；符号不可用时以带明确说明的失败抛出（错误描述指明引擎产物缺少分析原语）
- [x] 2.3 `mcp/src/logcore/engine.ts`：新增两个门面方法（薄封装 `call`），供 manager 调用；验证：类型与错误映射沿既有门面口径

## 3. 分析面取数（design D3 / D4 / D5 / D6）

- [x] 3.1 `mcp/src/docs/manager.ts`：新增分布聚合取数方法——开查询句柄（携带过滤条件，缺省不过滤）→ 调用引擎聚合原语（维度映射到引擎维度名，`topN` 透传）→ 释放查询句柄；返回分布项（含「元数据缺失」项原样透出）、截断前总项数、截断标记、命中总数与耗时；只读，不触碰标记与持久状态；验证：各维度计数之和（含缺失项）等于命中总数
- [x] 3.2 同上：新增崩溃清单取数方法——开查询句柄 → 调用引擎崩溃清单原语（**不传 `limit`**，取全量崩溃项）→ 释放查询句柄；宿主侧按既有对照表把引擎原始编码翻译为对外命名枚举（集合外编码呈现为 `unknown`），按「类别 × 异常类型 × 包名」分组计数，按对外类别名过滤，总数按筛选后的实际崩溃数给出，清单项另行截断；缺失字段以「不可得即缺省」呈现，不以空值占位；验证：分组计数不随清单上限漂移
- [x] 3.3 同上：两个方法在发起引擎调用前检查取消信号，已取消则以 `TOOL_CANCELLED` 拒绝且不发起调用；结果含耗时与命中总数（design D7）；验证：取消用例通过
- [x] 3.4 同上：符号不可用时两方法以带明确说明的失败拒绝（错误描述指明引擎产物缺少分析原语），不返回空结果冒充「无崩溃」/「无分布」；验证：缺符号场景下其余工具仍可用

## 4. `crashes` 工具（design D2 / D4 / D11）

- [x] 4.1 `mcp/src/tools/crashes.ts`：输入模式 `doc`（可选）/ `kind`（可选，取值为命名枚举 `java` / `native` / `anr` / `tombstone` / `unknown`）/ `limit`（可选，缺省有界）；输出含崩溃事件清单（1 基行号、类别、异常类型、包名）、崩溃总数、按「类别 × 异常类型 × 包名」分组的计数、命中总数、耗时、截断标记；验证：模式校验通过
- [x] 4.2 同上：`kind` 携带不支持的值时以参数错误拒绝（`TOOL_FAILED`），不静默忽略；`limit` 超限按契约截断并显式标记；未打开文档时以 `TOOL_DOC_NOT_FOUND` 拒绝；验证：对应用例通过
- [x] 4.3 `mcp/src/server.ts`：注册 `crashes` 工具；验证：`tools/list` 返回该工具且描述非空

## 5. `summarize` 工具（design D2 / D5 / D8 / D11）

- [x] 5.1 `mcp/src/tools/summarize.ts`：输入模式 `doc`（可选）/ `groupBy`（必填，四维度之一）/ `topN`（可选，缺省有界）/ `filter`（可选）；输出含该维度的计数项（取值 + 计数，按计数降序，「元数据缺失」项独立保留）、被截断前的总项数、截断标记、命中总数、耗时；验证：模式校验通过
- [x] 5.2 同上：不支持的维度以参数错误拒绝；空过滤条件以参数错误拒绝（口径与 `search` / `rows` 一致，复用既有 `isEmptyCondition`）；Top N 截断时显式标记；未打开文档以 `TOOL_DOC_NOT_FOUND` 拒绝；验证：对应用例通过
- [x] 5.3 `mcp/src/server.ts`：注册 `summarize` 工具；验证：`tools/list` 返回该工具且描述非空

## 6. 描述面与文档（design D9，proposal 规则）

- [x] 6.1 `mcp/src/tools/crashes.ts` 与 `mcp/src/tools/summarize.ts`：标题与描述补齐——崩溃清单答「崩了什么」、分布答「什么分布」；两者描述均须写明分析在引擎内一次完成、耗时取决于文档规模与过滤范围、需要时可先用 `search` 计数或带过滤条件收敛范围（design D9）；描述须写明崩溃类别以命名枚举表示、取值集合与行记录一致
- [x] 6.2 `mcp/test/`：按 `mcp-tool-docs-sync` 建立的防漂移惯例补描述断言——两个新工具的标题与关键句正向断言；验证：对应断言用例通过
- [x] 6.3 `mcp/README.md`：工具清单补 `crashes` 与 `summarize` 两项及其职责（活文档，随功能面变化更新）

## 7. 回归与收口

- [x] 7.1 `npm --prefix mcp test` 全量通过并报告口径数字（**267 条，267 通过 / 0 失败 / 0 跳过**，同基点基线 253 条，+14；引擎 dll 取 worktree 内 `cargo build` 自建产物，`node --test --test-concurrency=4` 口径）；确认 `git status` 显示 `crates/` 无改动
- [x] 7.2 wt 合入目标分支：`git merge wt/mcp-crash-stats` 合入 `master`（已合入，合并提交 `c374aad`；冲突仅 `mcp/src/logcore/binding.ts` 一处，已按「两边的可选导出都保留」解决：master 的 `context` + 本 change 的 `queryAggregate`/`queryCrashes`；合入后 master 上 MCP 全量 **270 条 / 270 通过 / 0 失败 / 0 跳过**）

## Workflow follow-up

- **部署已完成**（§2.7）：apply 收口后即从 wt 部署到 `D:\06.install\LogcatUse\logcat-mcp\`——备份 `dist.bak-20261206-121711` → 同步 wt 的 `mcp/dist`（116 个文件）→ 冒烟通过（工具清单 9 项含 `crashes`/`summarize`、两工具描述关键句在位、出参模式在位、经部署副本引擎产物真实调用 `crashes`/`summarize` 成功且聚合计数之和等于命中总数）。引擎 dll 未变（部署副本 `vendor/logcore.dll` 已是含分析原语的产物，冒烟实测可调用）。
- **本机全量口径说明**：本机 72 逻辑核，`node --test` 默认并发随核数放大，共享文件里的「大样本打开 / 导出中途取消」等重型用例在并发跑时可能撞上 120s 等待上限而报超时（同轮对照：未改动的基线树在同机同并发下可通过，重型用例单独跑亦通过）。判定为**环境争用**，非本 change 引入；本 change 的分析面用例自建 6 行小样本，不参与大样本装载。收口数字取 `--test-concurrency=4` 全绿口径。
- **基点落后提示**：本 worktree 建自 `64c6ebe`；期间 `master` 已前进到 `bbb07c5`（新增 `logcore-crash-context`：新增上下文窗口一次读取原语并接入 MCP，测试侧多出 `context-primitive` 用例文件）。合入前需先处理基点落差（rebase 或以 master 为准重跑），合并冲突与合入后复跑由验收阶段一并处理。
- 归档顺序：无前置约束（`mcp-crash-kinds` 与 `logcore-paging-crash-kind` 均已归档）。
- 本 change 归档后，盘点笔记「MCP 能力盘点」的 C1 项（绑定 core 聚合原语替换宿主扫描）随之关闭，无需另立后续 change。
- 归档时按既有惯例 `git mv` 本 change 目录到 `openspec/changes/archive/YYYY-MM-DD-mcp-crash-stats/`（在途 change 目录不入库，归档时随批入库）。
