# Tasks

## 1. 实施环境与基线

- [x] 1.1 在独立 worktree 中实施：分支 `wt/mcp-toolset-split`，路径为仓库同级 `logcat-wt/mcp-toolset-split/`（以 `git worktree list` 定位）；验证：`git worktree list` 可见该分支与目录，主工作树无本次代码改动
- [x] 1.2 记录改动前基线：`npm --prefix mcp test`（按 TESTING.md 口径指定引擎 dll）全过，记下用例条数；验证：条数与 `docs/TESTING.md` 当前 mcp 基线一致——基线 **527/527 零跳过**（沙箱内默认并发会因并发拉起服务端触发超时而伪失败，改用 `--test-concurrency=2` 跑，口径已记入 TESTING）

## 2. 工具集装配

- [x] 2.1 服务端装配选项增加工具集（`all` 缺省 / `search`），新增取值解析函数：白名单匹配、缺省与非法值回落 `all`、返回非法原值供调用方诊断；验证：`toolset.test.ts` 的「工具集取值解析」三态用例通过
- [x] 2.2 装配按工具集分流，且既有 `includeDataTools` / `includeInfoTool` 优先：仅检索分支只创建引擎门面并注册检索工具与自述工具，跳过文档管理器、存储根解析、缓存与启动维护；验证：「既有 includeDataTools:false 仍得到纯壳层（工具集不越权）」用例通过
- [x] 2.3 入口读取环境变量 `LOGCAT_MCP_TOOLSET` 并传入装配，启动诊断输出生效工具集，非法取值另输出回落诊断；验证：子进程用例断言标准错误含 `toolset search` / `toolset all`，非法取值含 `unknown LOGCAT_MCP_TOOLSET value`
- [x] 2.4 仅检索实例的工具面契约对齐全过：对任一日志数据工具调用断言 `TOOL_NOT_FOUND` 且不触碰引擎，对检索工具断言参数面与结果形状与全量实例一致；验证：`toolset.test.ts` 对应用例全过
- [x] 2.5 自述一致性：断言两种实例的 `info` 字段集合完全相同，仅检索实例缓存自述如实呈现不可用；验证：「两种实例的 info 字段集合一致」用例与部署冒烟「自述缓存如实不可用」均通过

## 3. 对外描述面与断言同步

- [x] 3.1 更新检索工具描述（可作为仅检索实例单独提供、参数与结果不变）与自述工具描述（不列举已注册工具、清单以工具列举为准）；验证：`tool-description-sync` 新增关键句断言通过
- [x] 3.2 工具清单断言按「工具集 → 期望清单」表驱动：新增 `toolset.test.ts` 承载两套清单与仅检索用例，`server.test.ts` / `e2e.test.ts` 保留缺省全量断言（默认行为不变）；验证：`npm --prefix mcp test` 全过
- [x] 3.3 `mcp/README.md` 补「工具集：并列注册」一节：两种取值、两条注册示例、共用部署目录与检索配置、仍依赖引擎库、自检方法；验证：部署冒烟按 `--toolset search` 实起仅检索实例，列举与示例一致
- [x] 3.4 仓库根 `README.md` 与 `README.zh-CN.md` 同步：工具集说明 + `mcpServers` 并列注册示例；验证：两份 README 对应段落表述一致（改动落在主工作树待提交的 README 重写版上）

## 4. 部署冒烟与部署

- [x] 4.1 部署冒烟脚本接可选工具集参数（`--toolset all|search`，缺省 `all`），按同一张清单表断言，补齐缺失的 `dirscan`，并在仅检索实例上真实执行一次检索；验证：对部署目录分别以两种工具集跑冒烟，均通过
- [x] 4.2 `docs/BUILDING.md` 补本次新增的部署动作：两种工具集各冒烟一次、并列注册的环境变量，并修正冒烟清单里的工具清单（补 `dirscan`）；验证：文档命令与脚本参数一致且可复跑
- [x] 4.3 按既有部署约定同步构建产物到 MCP 部署目录（先备份、再同步、后冒烟）；引擎库未改动故 `vendor/logcore.dll` 未替换；验证：备份 `dist.bak-20261224` 存在，两个实例冒烟均通过

## 5. 集成验证与数字联动

- [x] 5.1 全量回归：主 run **541/541 零跳过**（`LOGCAT_LOGCORE_DLL` 指 debug dll，`--test-concurrency=2`）；无 dll 口径 519 条、422 过、97 skip、0 失败；发版或 push 前另跑 `bash scripts/ci-check.sh`（尚未执行，push 前补）
- [x] 5.2 用例条数变化同批更新：`docs/TESTING.md` §0 与 §7 的 mcp 基线改为 541（无 dll 519/97）；双 README 徽章与状态行改为 3,868；验证：三处数字与本机实跑一致

## 6. 收口

- [x] 6.1 把 `wt/mcp-toolset-split` 合入目标分支 `master`；验证：`git merge wt/mcp-toolset-split` 完成（提交 `9534059`），`git branch --contains` 可见该分支提交，tasks 全部关闭

## Workflow follow-up

- 验收通过后再归档（用户明确指示归档时执行）；归档时同批把探索笔记 `openspec/notes/2026-12-24-RGSEARCH-SPLIT.md` 移入归档目录，并清除本次 worktree。
