# Proposal — mcp-e2e-speedup

## Why

本地预检（`scripts/ci-check.sh`）与 CI 的耗时大头都在 mcp 面（串行总时长约 7 分钟，mcp 占 316~401s，约 75%）。其中存在两块可量化的纯浪费：发现链回退 run 把主 run 最贵的两条墙钟用例（大样本打开取消、进度取消，合计约 140~165s）完整重跑一遍，而这些用例与回退验证的目的（devtree 发现链 + 一次真实数据访问）无关；主 run 内两条取消用例位于同一测试文件，node --test 的文件级并行被同文件串行阻塞，无法与 export e2e 重叠。CI 的 mcp 矩阵每个 node 同样支付这两笔成本。实测数据（2026-12-12，`.tmp-test/ci-check/` 日志）支撑以上结论。

## What Changes

- **取消用例拆分独立测试文件**：把「大样本打开取消」「携带进度令牌的进度通知」两条墙钟用例（含 500 万行大样本夹具生成）从 log-access 测试文件拆出到独立文件。发现链回退验证（CI 作业步骤与 `ci-check.sh` 的 mcp 面）固定只运行 log-access 测试文件本身，拆出后慢用例自然从回退 run 排除——`ci.yml` 与 `ci-check.sh` 的步骤与命令均不变，不引入新的环境变量开关。回退 run 仍覆盖：dll 发现链解析、会话握手、至少一次真实引擎数据访问。
- **文档同步**：`docs/TESTING.md` mcp 面说明补充拆分后的文件布局与耗时口径；随用例迁移顺带修正 log-access 测试文件内大样本行数的过时注释。

预期收益（以 2026-12-12 实测为基线）：串行全量 7m3s → 约 4m30s；CI mcp 作业每个 node 省 ~115s；叠加既有 `--parallel` 模式全量墙钟可降至约 3 分钟。

## Capabilities

### New Capabilities

（无——本 change 不改变任何运行时行为契约）

### Modified Capabilities

（无——发现链回退验证是测试/CI 执行面，`specs/mcp/log-access` 等既有 capability 描述的产品行为（取消语义、进度通知、发现链解析）全部不变。故本 change 以 `skip_specs: true` 走无 spec delta 流程。）

## Impact

- **代码**：仅 `mcp/test/log-access.test.ts`（移出两条慢用例、大样本夹具与 500 万行生成逻辑，顺带修正过时注释）与新增 `mcp/test/log-access-slow.test.ts`（自持会话 helper 副本，沿项目既有「每 e2e 文件自带 helper」模式）。
- **CI 与脚本**：`ci.yml` 与 `scripts/ci-check.sh` 的命令均不变（回退步骤本就按文件名定点运行 log-access 测试文件）；mcp 主 run 经 `npm test` 通配仍覆盖慢用例，用例总数与通过标准不变。
- **对外描述面核查**：本 change 不改任何工具能力或行为语义，工具描述 / README 无需核查（如实声明，无描述漂移风险面）。
- **测试口径**：mcp 主 run 用例数不变（340 条）；回退 run 用例数减少（慢用例跳过），`ci-check.sh` 汇总与冒烟断言按新口径更新。
