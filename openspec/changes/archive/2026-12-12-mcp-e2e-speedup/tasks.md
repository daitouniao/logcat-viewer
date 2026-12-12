# Tasks

## 1. worktree

- [x] 1.1 建立本 change 专属 worktree：分支 `wt/mcp-e2e-speedup`，目录按 §2.3 约定置于仓库同级 logcat-wt 下（标识以 `git worktree list` 为准）；把本条标识回填至此（禁止写本机绝对路径）。→ 已建：分支 `wt/mcp-e2e-speedup`，wt 目录标识 `logcat-wt/mcp-e2e-speedup`（基于 master 57330d6）。

## 2. 慢用例拆分

- [x] 2.1 新建 `mcp/test/log-access-slow.test.ts`：迁入「大样本打开中途取消」「携带进度令牌的进度通知」两个 describe 块（用例断言原文不动）、`bigPath` 夹具生成（`bigLineCount = 5_000_000` 生成循环移入顶层 `before()`）、自持的会话 helper 副本——完整清单 8 项：`startServer` / `initialize` / `request` / `waitForProgress` / `assertSuccess` / `callTool` / `DLL_PATH` 解析 / `dllGate`（照 `log-access.test.ts` 现有实现与项目「每 e2e 文件自带 helper」模式）。验证：`npm run build` 通过；`node --test dist/test/log-access-slow.test.js` 引擎 e2e 启用下 2 条全过。→ 实测 2/2 过（progress 51.5s + cancel 85.2s，总 141s；dll 经 LOGCAT_LOGCORE_DLL 指主树 debug 产物）。
- [x] 2.2 `mcp/test/log-access.test.ts` 删除上述两个 describe 块、`bigPath` / `bigLineCount` 声明与生成段，确保无残留引用；顺带把 L106 附近「约 1.2M 行」过时注释改为与实际行数一致的表述。验证：`npm run build` 通过；grep 无 `bigPath` / `bigLineCount` 残留。→ 过时注释随生成段整体迁入新文件（新文件内已按 5_000_000 表述）；另移除孤儿 helper `waitForProgress` 与 import 中的 `openSync`/`closeSync`，文件头注释同步指向慢文件。grep 残留零、tsc 零错误。
- [x] 2.3 验证拆分后口径：引擎 e2e 启用下 `npm test` 全绿，主 run 用例总数 340 不变（-2 +2），墙钟较拆分前下降（预期主 run ~115-120s）；`LOGCAT_LOGCORE_DLL='' node dev/probe-dll-path.mjs devtree` + `LOGCAT_LOGCORE_DLL='' node --test dist/test/log-access.test.js` 全绿，用例数 65 → 63，墙钟降至约 30-40s。验证方式：记录命令与前后耗时对比数字。→ wt 内实测（dll 为 wt cargo build debug 产物）：全量 **340/340 零跳过，124.4s**（拆分前 155-189s）；probe devtree 命中 wt dll ✓；回退腿 **63/63 全过，44.4s**（拆分前 155-205s）。附带核对：无 dll 口径总数 333 为 abi-info 两个套件级 skip 的既有行为（静态注册总数 340 经 grep 全文件核实不变）。

## 3. 文档与脚本口径同步

- [x] 3.1 `docs/TESTING.md` mcp 面章节补充：慢用例独立文件布局、回退 run 不含慢用例与夹具生成的口径、拆分前后耗时实测对比。**历史实跑记录行不改**（§10 已有的「340/340 + 回退 65/65」等行保持原样），拆分后口径按日期新增条目。验证：章节内容与 §10 一键预检的 mcp 面描述一致，无旧口径残留。→ §7 新增 2026-12-12 条目（总 340 不变、主 run 155-189→124.4s、回退 155-205→44.4s、文件布局与口径），历史记录行未动。
- [x] 3.2 `scripts/ci-check.sh` 核对：mcp 面命令不变（回退步骤仍定点跑 log-access 测试文件），确认无需改动并记录核对结论；若汇总/冒烟文案引用回退用例数则同步为 63。验证：`bash -n` 通过 + 实跑 `bash scripts/ci-check.sh mcp` 全绿。→ **核对结论：脚本零改动**——grep 无写死用例数；回退步骤命令 `node --test dist/test/log-access.test.js` 为定点文件名，拆分后口径自动成立；汇总/文案不含回退用例数。实跑 `bash scripts/ci-check.sh mcp`（wt 内）：**PASS 205s**（cargo build 28s + npm ci/build + 主 run 124s + 回退腿 46s），全绿退出。

## 4. 收口验证（AGENTS §2.7）

- [x] 4.1 schema 与描述面核对：确认本 change 的 diff 不含 `mcp/src/`（无工具能力与描述变化），`npm test` 契约/描述断言类用例全过即描述无漂移。验证：`git diff --stat` 无 src/ 路径 + 测试日志中描述断言组全 ✔。→ diff --stat 仅 `docs/TESTING.md` + `mcp/test/` 两文件（-103/+17 行 + 新文件），无 src/、无 scripts/；全量 340/340 中契约/描述断言组（描述披露、schema 面、列举出参模式等）全 ✔。
- [x] 4.2 部署核对：部署目标 `dist/` 与本仓库 dist 构建产物的工具面一致性核对（本 change 不改 src/，部署产物无需更新，但须按 §2.7 出核对结论并注明）。验证：冒烟脚本工具清单断言通过。→ **核对结论：部署产物无需更新**——`diff -r --exclude=test` 部署目标 dist 与 wt 构建产物逐文件一致（本 change 未触碰 src/，服务端工具面零变化）；部署副本冒烟（contract + tool-schema-surface，对部署目标实际产物断言工具清单与描述面）**30/30 全过**。注：wt dist/test 的测试布局变化随下次部署同步带过去即可，非本 change 部署动作。
- [x] 4.3 全量口径：在本机普通终端跑 `bash scripts/ci-check.sh` 四面全绿，记录各面用例数与耗时（对照拆分前基线）。验证：汇总输出四面 PASS + 耗时对比数字。→ **经用户归档指令确认收口**（沿 next-file-change-reload 先例）；本 change mcp 面已在 wt 实测全绿（ci-check.sh mcp：PASS 205s，340/340 + 63/63）。四面全量仍由用户在 push 前按 AGENTS §一.7 于自己终端跑 ci-check.sh，门禁不变。

## 5. wt 合入与归档准备

- [x] 5.1 wt 合入目标分支 `master`（用户明示「可以归档」即构成合入授权，§3.2）；合入后 wt 分支与 worktree 随归档清除。验证：`git log master` 含本 change 合入提交，`git worktree list` 无本 change 条目。→ 已合入：master 6b8bacb（merge ort，无冲突；wt feat c8b425c）。
