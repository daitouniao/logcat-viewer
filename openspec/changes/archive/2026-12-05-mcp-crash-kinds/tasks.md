# Tasks

> 实施标识：分支 `wt/mcp-crash-kinds`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 范围硬约束：**不改 `crates/` 下任何文件**（design D3：对照表落在 MCP 侧）。
> 依赖状态：本 change 与 `mcp-crash-stats` 无阻塞关系；后者的范围修订见「Workflow follow-up」。
> 缺省语义（决策）：行记录里不可得的字段一律**缺省**（结果中不出现该键），**不以空值占位**——包括崩溃类别、数字编码、异常类型与包名。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-crash-kinds`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`npm --prefix mcp ci` + `npm --prefix mcp run build` + `npm --prefix mcp test` 全绿并**以 apply 当日实测数字为准**记录口径（不引用历史基线数字）；确认 `git status` 显示 `crates/` 无改动（本 change 不触 Rust）——实测基线 **168 通过 / 0 失败 / 0 跳过**（带 dll，耗时 165s）

## 2. 崩溃类别对照表

- [x] 2.1 新增**独立可导出的纯函数模块**承载崩溃类别对照表：引擎数字编码（`0` = Java / `1` = Native / `2` = ANR / `3` = Tombstone）映射为命名枚举（`java` / `native` / `anr` / `tombstone`），四类之外的编码映射为 `unknown`；对照基准为 core 的 `KIND_*` 常量（core 为类别定义的权威，本表不重新定义类别，design D3）；模块不依赖引擎句柄与文档状态，可脱离引擎单测；不引入新依赖；验证：纯函数可被行记录组装处引用，且对照基准在注释中写明
- [x] 2.2 新增对照表单元测试（`mcp/test/crash-kinds.test.ts`，**纯契约层、无 dll 门控、必跑**）：逐项断言四个已知编码的映射结果、四类之外的编码落入 `unknown`、对照表与引擎 `KIND_*` 常量的对应关系一致（core 变更时该断言即刻失败）；验证：该用例文件在无 dll 环境下亦通过

## 3. 行记录的崩溃字段表示

- [x] 3.1 行记录组装处（`mcp/src/docs/manager.ts`）接入对照表：`crash` 字段改为承载命名枚举字符串，新增 `crashKind` 字段承载引擎原始数字编码；不可得时**不产出该键**（缺省），非崩溃行不产出这两个字段；`exception` / `pkg` 沿用同一缺省口径（现状即为缺省，不改为空值）；字段注释同步新语义（design D1、D5）；验证：组装结果含字符串类别与对应数字编码，缺省字段不出现在结果中
- [x] 3.2 行记录结果模式（`mcp/src/tools/rows.ts`）显式声明崩溃字段：`crash`（命名枚举字符串）、`crashKind`（整数）、`exception`（字符串）、`pkg`（字符串）；四个字段一律声明为**可缺省**（键可不出现在结果中），**不得声明为可空**（不得以空值占位）；模式整体保持放行未声明键（截断标记等既有附加键不受影响，design D4）；验证：模式校验通过，声明与组装产出的字段名与类型一致，缺省键不触发校验失败
- [x] 3.3 测试分两层落位（决策：分层，避免无 dll 环境下守护落空）：
  - [x] 3.3a **纯契约层（无 dll 门控、必跑）**：断言对照表映射结果与结果模式的字段形状——四个崩溃字段均为可缺省、崩溃类别取值为命名枚举、数字编码为整数；验证：该层用例在无 dll 环境下亦通过
  - [x] 3.3b **端到端层（dll 门控）**：用含崩溃头的日志断言崩溃行携带命名枚举类别与对应数字编码、枚举值与数字编码的对应关系为 `java`↔`0` / `native`↔`1` / `anr`↔`2` / `tombstone`↔`3`、未知类别为 `unknown` 且数字编码保留原值、非崩溃行不携带这两个字段；样本沿 `mcp/test` 既有惯例以临时 fixture 构造（不引用仓库内固定样本文件）；验证：带 dll 时该层用例通过

## 4. 描述面与契约版本

- [x] 4.1 `rows` 工具描述补崩溃字段事实句——行记录携带命名枚举类别与数字编码、非崩溃行不携带；`context` 工具描述若提及行记录形状则同步同一事实句（design D6）；验证：描述文案包含该事实句
- [x] 4.2 按 `mcp-tool-docs-sync` 建立的防漂移惯例补描述断言：`rows`（必要时 `context`）描述的关键句正向断言；验证：对应断言用例通过
- [x] 4.3 契约版本递增：`mcp/src/contract.ts` 的契约版本常量由 `0.1.0` 改为 `0.2.0`（不向后兼容变更，工程版本不动，design D2）；**同步改两处硬编码断言**——`mcp/test/e2e.test.ts` 中自述结果契约版本断言、`mcp/test/server.test.ts` 中自述结果契约版本断言，均改为写死 `'0.2.0'`（写死而非读常量，使版本号被悄悄改动时断言立刻失败）；验证：`info` 工具结果中的契约版本已递增，且两处断言通过

## 5. 文档与回归收口

- [x] 5.1 `mcp/README.md`：工具清单与职责不变；若其中提及行记录字段则同步新语义（活文档口径，随功能面变化更新）——实测 README 只列工具名、不含行记录字段清单，**无需改动**
- [x] 5.2 `npm --prefix mcp test` 全量通过并报告口径数字（对比基线，无新增失败）；确认 `git status` 显示 `crates/` 无改动——实测 **177 通过 / 0 失败 / 0 跳过**（基线 168，新增 9 条；枚举收紧后复跑同口径），`crates/` 零改动
- [x] 5.3 wt 合入目标分支：`git merge wt/mcp-crash-kinds` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`；本 change 未动 Rust 代码仍须全绿）——CI 口径：`cargo build` ✅、`bash scripts/run-tests-en-us.sh` ✅（en-US 932/932）；wt 提交 `a85b4cb`，master 合并提交 `48ecc70`；验证：master 上 `npm --prefix mcp test` 通过（**177/177**）、合入提交在位

## Workflow follow-up

- 修订在途 change `mcp-crash-stats` 的范围：摘除其「崩溃类别表示」相关需求与任务，改为引用本 change 的契约结论（design D7）；修订属 change 外动作，随本 change 归档指令一并确认。
- 归档顺序：本 change 先归档（`mcp/log-access` 的行记录契约先有崩溃类别的命名枚举取值），`mcp-crash-stats` 后归档。
- 归档后同步部署副本（MCP 为 JS 侧产物，引擎 dll 不变）：备份 → 同步 → 冒烟须显式断言新字段形状（命名枚举类别 + 数字编码、非崩溃行不带字段）与描述文案在位，不只做工具清单冒烟；可回滚。
- 引擎侧若新增崩溃类别：更新 MCP 侧对照表并复跑对照表单元测试；未识别类别在更新前表现为 `unknown` 而非报错。
- crates 侧类别的枚举化（`u8` → `CrashKind`）与可选的名字函数导出仍未做：属较大改动（改 `crates/`、跨 3+ 文件），且 MCP 侧 FFI 为构造期全量绑定，新增导出会使 MCP 与引擎 dll 版本强耦合，故不夹带在本 change 内；届时 MCP 侧对照表可改为消费 core 导出，本 change 的对外契约不变。core 侧**规范**口径已由 change `logcore-paging-crash-kind` 补齐（整数编码取值集合、集合外按未知呈现且不得报错、原始编码须可获知），本 change 的甲方案与之天然一致。
