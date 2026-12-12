# Proposal — ci-precheck-parallel-rust

## Why

发版 / push 前的本地 CI 预检（`scripts/ci-check.sh`）默认全量实测约 **2 分 24 秒**（2026-12-12），其中 rust 面以「先独占、再并发其余三面」的方式串行占掉约 60 秒——接近总墙钟的一半。独占的唯一原因是 `cargo test` 会重链 `logcore/target/debug/logcore.dll`，与其它面正在加载的同一份 dll 相撞（`LNK1104`，上一 change apply 实测）。该冲突有解：让 cs / next / mcp 改读「本次运行的 dll 快照」而不是 `target/debug` 里的原件，rust 面就可以与其余三面同时跑，而无须改动任何产品代码或 CI 命令形态。

同时，把三面从「受哄抢源」变成「并发主体」后，原本被串行掩盖的稳定性隐患会浮上台面：并发运行没有防重入、单面挂死没有超时、以及一条已在上轮全量中偶发失败的单实例互斥量用例（同进程内两个测试类互抢同名互斥量）。本轮一并收口。

## What Changes

- **原生库快照 + 环境变量注入（核心）**：步骤 0 `cargo build` 之后，把 `logcore/target/debug/` 下的 `logcore.dll` 与 `logcore-test-proxy.exe` 复制到 `.tmp-test/ci-native/<时间戳>/`；cs / next / mcp 三面通过环境变量读快照（mcp 已有 `LOGCAT_LOGCORE_DLL`，C# IT 与 Next 补同一口径），rust 面继续独占地重写 `target/debug` 里的原件。四面因此可以同时启动。
- **发现链回退验证前移**：该验证的语义就是「清空环境变量后经开发树解析到 `logcore/target/debug` 的真实 dll 并读取一次」，与 rust 面的 dll 重写天然冲突。改为在并行阶段之前串行执行（实测约 1.2s），mcp 面只剩主 run。
- **并发防重入**：脚本启动时用 `mkdir` 原子锁登记运行中标志；已有存活运行时拒绝启动并提示，避免两次运行互相踩 target 目录、临时根与日志。
- **每面超时**：各面统一受 `CI_CHECK_TIMEOUT`（默认 1800s）约束，超时按 FAIL 记录并打印该面日志尾部，不再无限等待。
- **单实例用例竞态修复**：`SingleInstanceTests` 与 `SingleInstanceNameTests` 并入同一个禁用并行的 xunit collection，消除同进程内两个测试类互抢 `Local\logcat-viewer-single-instance` 导致的偶发失败（上轮全量已观测到一次）。
- **文档同步**：`docs/TESTING.md` §10 的脚本行为、用法与实跑数字按新口径重写；§3.7 补快照与环境变量的说明。

**BREAKING（仅限本地工具行为）**：`ci-check.sh` 默认从「rust 先独占、其余三面并发」改为「四面全并发」；需要逐面看日志或复现历史顺序时用 `--serial`。四面并发下 CPU 争用会让个别面耗时略升，墙钟仍显著优于串行。

预期收益（以 2026-12-12 实测为基线，apply 后实测）：默认全量 **2m24s → 82s**（步骤 0 准备约 6s + 四面中最慢者 mcp 73s；不加 mcp 并发上限时为 105~107s，因 I/O 争用把 rust 面拖慢）；`--serial` 口径不变。

## Capabilities

### New Capabilities

（无——本 change 不改变任何运行时行为契约）

### Modified Capabilities

（无——改动全部落在预检脚本、测试装配与文档：工具行为、错误码、取消语义、发现链解析等产品契约均不变。故以 `skip_specs: true` 走无 spec delta 流程。）

## Impact

- **脚本**：`scripts/ci-check.sh`（快照生成与环境注入、四面并发、回退验证前移、防重入锁、每面超时、头注释与 `--help`）。
- **测试装配（仅测试代码，不改产品代码）**：`tests/logcat.Tests/LogcoreTestSupport.cs`（dll 与环境变量口径）、`logcat-next/Next.Tests/FileProxyIntegrationTests.cs`（代理 exe 口径）、`tests/logcat.Tests/SingleInstanceTests.cs` 与 `tests/logcat.Tests/SingleInstanceNameTests.cs`（同一 collection）。
- **文档**：`docs/TESTING.md` §10（脚本行为 / 用法 / 实跑数字）、§3.7（快照与变量说明）。
- **CI**：`.github/workflows/ci.yml` **零改动**（CI 的四个作业面本就分机器并行，不存在 dll 争用；环境变量在 CI 未置位时行为与历史一致）。
- **产品代码**：零改动；`mcp/src/` 不触碰 → 按 AGENTS §2.7 部署核对退化为确认 diff 不含 `mcp/src/`。
- **非目标（out of scope）**：不改 rust 面的 `--test-threads=1`（CI 契约）；不拆 mcp 慢用例文件（`log-access-slow` 拆分仅能把 mcp 面压到约 45~50s，仍高于 rust 面，墙钟零收益）；不动 `--serial` / `--fail-fast` 既有语义；不加「按改动面选择性跑」；不改 CI 矩阵与 Node 版本口径。
