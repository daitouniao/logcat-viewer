# Tasks

> 实施标识：分支 `wt/mcp-engine-host-parity`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 本轮范围硬约束：**不改引擎侧任何文件**（页布局版本、页头与行宽、字段布局、ABI 导出面一概不动）、**不改 CI 既有用例集与通过标准**、**不动 C# 侧与 Next 侧的动态库发现逻辑**。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-engine-host-parity`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`npm --prefix mcp ci` + `npm --prefix mcp run build` + `npm --prefix mcp test` 全绿并记录口径数字（显式设 `LOGCAT_LOGCORE_DLL` 指向本 worktree 自编的调试产物）；确认 `crates/` 工作区无改动（本 change 不触 Rust）
- [x] 1.3 确认前置：`mcp-tool-schema-surface` 与 `mcp-filter-contract-align` 已合入目标分支；二者构成本 change 的基础面

## 2. 开发树回退的产物选择改为调试优先（design D4）

- [x] 2.1 `mcp/src/logcore/discovery.ts`：开发树回退的产物档位顺序由发布档优先改为调试档优先（发布档仅在无调试产物时作后备）；显式路径、环境变量、部署目录 vendor 三级途径的优先级不变；验证：新增用例断言「开发树回退在两个档位产物均存在时命中调试档」
- [x] 2.2 `mcp/test/logcore-discovery.test.ts`：既有「开发树回退命中 release 或 debug 产物」用例的路径断言保持兼容（其正则已含两个档位），确认不因顺序调整而失败；验证：既有用例仍通过
- [x] 2.3 确认显式路径与环境变量两级的行为不受影响：显式路径仍优先于一切、环境变量仍优先于回退；验证：既有 discovery 用例全绿

## 3. 宿主与引擎不同代时的可诊断失败（design D1 / D2 / D3 / D5）

- [x] 3.1 `mcp/src/logcore/layout.ts` 与引擎加载路径：引擎加载完成后、首次取页之前，比对引擎产物的页布局版本与宿主期望版本；不一致时构造带失败码与「实际产物路径 + 期望版本 + 实际版本」的失败；验证：新增用例断言三者齐备
  - 实施批注：引擎未导出页布局版本（`crates/cabi` 无 version 类导出），校验落点为页解码处——`mcp/src/logcore/layout.ts` 抛 `PageLayoutVersionError`（带双方版本号），`mcp/src/logcore/binding.ts` 以 `decodePageBuffer` 收口，三处页解码共用同一失败形态；断言见 `mcp/test/logcore-layout.test.ts`（2 条）。
- [x] 3.2 `mcp/src/docs/manager.ts` 与 `mcp/src/tool-error.ts`：该失败映射为既有错误码 `TOOL_ENGINE_HANDLE_INVALID`（不新增错误码），错误描述按字段归属格式给出路径与双版本号；验证：新增用例断言错误码取值与描述内容
- [x] 3.3 确认自述工具与会话不受影响：不同代时自述工具调用正常、会话存活；验证：新增用例断言自述工具在引擎不同代下仍返回正常结果
  - 实施批注：真实 v1 引擎产物在 plan/commit 阶段即以 `InvalidState`（引擎码 5）告终，未触达页解码，故端到端用「等价失败注入」验证：注入的失败与真实链路同码同形（同构造函数 `layoutVersionMismatchMessage`、同错误码），用例见 `mcp/test/engine-parity.test.ts`（1 条，含数据工具失败 + 自述工具正常 + 会话存活 + 工具列举仍在）。
- [x] 3.4 `mcp/test/logcore-error-map.test.ts` 与 `mcp/test/log-access.test.ts`：既有错误映射用例按新描述形态同步更新（更新后断言口径不变、不放宽）；验证：全量测试通过

## 4. 描述面同步核查（proposal 规则）

- [x] 4.1 逐条核查 7 个工具描述中与引擎加载失败相关的表述（现描述是否提及引擎不可用、其失败形态是否与新的可定位失败一致）；发现冲突处做最小对齐，不整段重写；验证：核查结论写入本 change 的 design.md（补充 D8 的核查明细）
- [x] 4.2 `mcp/test/`：按既有防漂移惯例补描述断言——若描述中新增了「引擎产物与宿主不同代」的失败形态表述，则补对应正向关键句断言；验证：对应断言用例通过
  - 实施批注：核查结论为 7 条工具描述均未承诺引擎加载失败形态（既有的 `TOOL_ENGINE_UNAVAILABLE` 也从未进描述），故未改写描述；本任务的前置条件「描述中新增了失败形态表述」不成立，故不新增描述断言，既有防漂移断言保持原样。
- [x] 4.3 `mcp/README.md`：补本地测试须显式指定引擎产物的理由（开发树回退在无该变量时可能命中与源码不同代的产物），并把回退顺序同步为调试优先；验证：README 表述与实现一致

## 5. 部署规范（design D6 / D7）

- [x] 5.1 `docs/BUILDING.md`：新增 MCP 部署小节——部署前须确认该 change 的 worktree 已同步 master（基点漂移会使部署副本落后且无提示）；服务端的 JS 产物与引擎动态库必须来自同一 worktree 的同一次构建，不得跨来源混用；备份 → 同步 → 冒烟的既有顺序沿用不变；验证：文档条款与实现一致可对照
- [x] 5.2 `docs/BUILDING.md`（同节）：补部署冒烟清单——工具清单齐全、关键描述文案在位、引擎产物与 JS 产物同代（跑一次真实数据访问）、出参模式与入参属性描述在位、未知键被拒；验证：清单各项均可由部署副本实测
- [x] 5.3 核对 `AGENTS.md` §2.7 的 MCP 部署约定与本节是否冲突或需补充；若有冲突，按规范修订流程提出拟改文本与理由交用户批准，不在本次直接改规则文件；验证：核对结论成文

## 6. 持续集成补上发现链验证（design D8）

- [x] 6.1 `.github/workflows/ci.yml` 的 MCP 作业：新增一条发现链验证步骤——**清空** `LOGCAT_LOGCORE_DLL`、只保留本次新编的调试产物，走完整发现链并执行一次真实数据访问；既有用例集与通过标准不变；验证：本地以同样方式（清空环境变量）跑通该步骤
- [x] 6.2 确认新步骤确实覆盖开发树回退分支：清空环境变量后，宿主进程内解析到的应是开发树回退而非显式路径；验证：新步骤的诊断输出能体现回退途径，否则步骤无意义
- [x] 6.3 确认新步骤在 Node 两个版本矩阵下都通过（既有矩阵为 26 与 22）；验证：本地按两个版本分别跑该步骤
  - 实施批注：新步骤位于矩阵化的 MCP 作业内，26 与 22 两个版本自动各跑一遍；本地已装 Node 26.8.1 并跑通（探针 + 63 条用例全过、0 跳过），本机无 Node 22 安装，Node 22 的结果由 CI 矩阵给出。

## 7. 回归与收口

- [x] 7.1 `npm --prefix mcp test` 全量通过并报告口径数字（对比基线，无新增失败）；确认 `git status` 显示 `crates/` 无改动
- [x] 7.2 复核 `docs/TESTING.md` 的 MCP 口径记录：本次新增用例使用例数变化，须同批更新该文档的用例数与变更说明（不等到打 tag）；验证：文档数字与实测一致
- [x] 7.3 wt 合入目标分支：`git merge wt/mcp-engine-host-parity` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`；本 change 未动 Rust 代码仍须全绿）；验证：master 上 `npm --prefix mcp test` 通过、合入提交在位
  - 实施批注：合入前按 CI 口径实测 `cargo build -p logcore` 通过 + `bash scripts/run-tests-en-us.sh` **932/932 全绿**；合入提交 `e8e34e6`（来源分支提交 `f8d9552`），与同期并入的 `logcore-abi-introspection` 手工解了 `binding.ts` 与本文件的冲突（双方改动均保留）；master 上 MCP 全量实测 **249 条，249 通过 / 0 失败 / 0 跳过**（= 232 基线 + abi 8 + 本 change 9），合入提交在位。

## Workflow follow-up

- 部署副本同步（归档时随归档指令一并确认）：先备份部署目录的 `dist` 为 `dist.bak-YYYYMMDD`，再同步本 worktree 的构建产物；引擎动态库须自本 worktree 编译（不取主工作树的既有产物）；冒烟按 `docs/BUILDING.md` 新增的清单逐项断言，其中「引擎产物与 JS 产物同代」一项须真实跑一次数据访问。
- 部署前基点核对为人工前置条件：若本 change 合入 master 期间 master 有并行改动，部署前须先确认本 worktree 已同步 master，避免部署副本再次落后。
- 另立 change 校正 `dlt-full-columns` 归档引入的规范回退：`mcp/log-access` 条件列清单丢失 `crashKinds`、DLT 行记录字段名规范写 `messageCounter` 而实现为 `mcnt`。该问题与本 change 的耦合链议题无关，不夹带。
