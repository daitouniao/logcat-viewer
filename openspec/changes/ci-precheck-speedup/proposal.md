# Proposal — ci-precheck-speedup

## Why

发布前本地 CI 预检（`scripts/ci-check.sh`）串行全量实测约 4 分 50 秒（2026-12-12，`.tmp-test/ci-check/` 日志），其中 mcp 面独占 186s（约 65%），且有两块可量化的纯浪费：一是脚本虽有 `--parallel` 却默认串行，本机 72 核下四面完全可以同时跑；二是 mcp 面内「主 run 139s → 回退 run 41s」串行排队，而回退 run 的 63 条用例里有 62 条在主 run 已用环境变量注入路径覆盖过，回退目的（devtree 发现链 + 一次真实数据访问）只需其中 1 条。此外两条取消类墙钟用例使用 500 万 / 400 万行夹具，装载与导出耗时远大于验证取消语义所需窗口。CI 的 mcp 矩阵两个 Node 版本同样支付回退 run 与大夹具成本。

## What Changes

- **默认并行（rust 面先独占）**：`scripts/ci-check.sh` 的默认模式改为并发执行（现状需显式 `--parallel`）：rust 面先独占跑完（`cargo test` 会重链 debug dll，与其它面加载中的 dll 相撞报 `LNK1104`，apply 实测），随后 cs + next + mcp 并发；新增 `--serial` 退回全串行口径；`--fail-fast` 仍在串行模式生效，并行模式下忽略并提示（既有行为）。
- **mcp 面内并发**：主 run（`node --test "dist/test/*.test.js"`）与发现链回退 run 改为两个独立子进程并发执行、各自独立日志，二者都结束后再结算 mcp 面 PASS/FAIL；失败时的日志末尾打印按两个子日志分别输出。
- **回退验证定点化（CI 同改）**：`ci.yml` 与 `ci-check.sh` 的回退步骤一致改为「探针 + 定点单条真实数据访问用例」——探针仍断言命中途径为 devtree，测试步骤用 `--test-name-pattern` 只跑 `log-access.test.js` 中的「打开夹具并返回元信息（行数与编码）」一条；用例数从 63 降到 1，验证目的（发现链解析 + 会话握手 + 一次真实引擎读取）不变。
- **大样本夹具瘦身**：`log-access-slow.test.ts` 的 `bigLineCount` 500 万 → 200 万；`export.test.ts` 的 `CANCEL_LINE_COUNT` 400 万 → 200 万。用例断言、固定等待与「取消后重开 / 重新导出」的验证语义不变，只降低夹具体量。
- **文档同步**：`docs/TESTING.md` §7（mcp 基线、慢用例夹具口径、回退 run 用例数）与 §10（默认并行、`--serial`、实跑数字）按新口径更新；README 徽章与数字按 §3.3 联动核查；`ci.yml` 内解释性注释同步。
- **BREAKING（仅限本地工具行为）**：`ci-check.sh` 默认从串行改为并行，依赖「默认串行」的用法需显式加 `--serial`；四面并发跑时 CPU 争用会让个别面耗时略升（墙钟仍优于串行）。

预期收益（以 2026-12-12 实测为基线，apply 后实测）：串行全量约 4m50s → 默认模式 **2m24s**
（rust 60s 独占 + 并发 cs/next/mcp 的最慢者 84s）；`--serial` 全量 3m21s；mcp 单面 186s → 63~84s。

## Capabilities

### New Capabilities

（无——本 change 不改变任何运行时行为契约）

### Modified Capabilities

（无——改动全部落在测试与 CI/预检执行面：工具行为、错误码、取消语义、发现链解析等产品契约均不变。故以 `skip_specs: true` 走无 spec delta 流程。）

## Impact

- **脚本**：`scripts/ci-check.sh`（默认并行、`--serial`、mcp 面并发、回退命令）。
- **CI**：`.github/workflows/ci.yml` 的 `mcp` 作业回退步骤（命令收窄），其余步骤不变。
- **测试**：`mcp/test/log-access-slow.test.ts`、`mcp/test/export.test.ts` 两个夹具常量；用例数与通过标准不变（主 run 仍 340 条）。
- **文档**：`docs/TESTING.md`（§7 / §10）；README 仅核查数字联动，无功能描述变化。
- **产品代码**：零改动（`mcp/src/` 不触碰，无工具 schema 与描述漂移面；按 AGENTS §2.7 部署核对退化为确认 diff 不含 `mcp/src/`）。
- **范围外**：不做 Rust 面提速（`--test-threads=1` 是 CI 契约）、不做 C#/Next 面提速、不做「按改动面选择性跑」门禁、不引入跳过开关与环境变量契约、不改任何工具行为。
