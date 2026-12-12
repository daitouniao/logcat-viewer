# Tasks

## 1. 实施方式

- [x] 1.1 用户当轮明确指令「不开 worktree，开始实施」，覆盖 AGENTS §2.3 的 worktree 约定：未建 `wt/ci-precheck-parallel-rust`，改动直接落在 `master` 工作树。→ 已按指令执行；无 wt 分支，故第 9 组「wt 合入」相应改写为不适用。
- [x] 1.2 实施前基线：`bash scripts/ci-check.sh` 默认模式实测四面耗时与墙钟（2026-12-12：rust 64s 先独占 → cs 51s / next 22s / mcp 64s 并发，墙钟约 2m24s；`--serial` 约 3m21s），作为收口对比基准。

## 2. 脚本：原生库快照与环境注入

- [x] 2.1 `scripts/ci-check.sh` 步骤 0 在 `cargo build` 成功后新建 `.tmp-test/ci-native/<运行戳>/`，复制 `logcore/target/debug/logcore.dll` 与 `logcore-test-proxy.exe`，任一步失败即退出。验证：全量运行日志出现「=== [build] 原生库快照 → .tmp-test/ci-native/20261212-223911/ ===」，目录内两个文件与源文件同名同源。
- [x] 2.2 三面统一指向快照：cs 与 mcp 用 `LOGCAT_LOGCORE_DLL`，next 用 `LOGCORE_DLL`，都置为快照 dll（`cygpath -m` 转 Windows 形态，避免 MSYS 路径交给 .NET / Node 时歧义）；回退验证子 shell 内清空 `LOGCAT_LOGCORE_DLL`。验证：负向探针——`LOGCAT_LOGCORE_DLL` 指向不存在路径时 cs IT 报「缺少 D:\no-such-dir\logcore.dll」；`LOGCORE_DLL` 指向只含 dll 的目录时 next e2e 报「缺少测试代理：…\probe-dllonly\logcore-test-proxy.exe」，两处均证明变量被真实读取。

## 3. 脚本：四面并发与回退验证前移

- [x] 3.1 默认模式改为四面同时启动（删去「rust 先独占」特判），心跳 / 汇总 / 失败尾部打印沿用既有并行实现；`--serial` 保持 rust→cs→next→mcp 与 `--fail-fast` 语义。验证：全量日志「===== 并行模式：4 个面同时启动 =====」，rust / cs / next / mcp 四面全部 PASS；`--help` 文案已同步。
- [x] 3.2 发现链回退验证挪到并行阶段之前，输出进主日志并带分隔标记；mcp 面只保留主 run。验证：主日志中「--- 发现链回退验证 ---」出现在「并行模式：4 个面同时启动」之前，回退段 `ℹ pass 1 / fail 0`（duration 984ms）。
- [x] 3.3 并发竞态核对：默认模式全量中 rust 面无 `LNK1104`，三面无 dll 装载失败。验证：rust 面日志 `cargo test` 各 target 全 `ok`；cs 935/935、next 905/905、mcp 340/340 零跳过。

## 4. 脚本：防重入锁与每面超时

- [x] 4.1 启动时 `mkdir .tmp-test/ci-check.lock` 写 PID；锁存在且 PID 存活则拒绝启动，PID 已死则清理后继续；`trap` 覆盖正常退出与中断。验证：同机起两份运行，第二份输出「已有 ci-check 在跑（PID 537…）」并以退出码 2 结束，第一份正常 PASS；运行结束后锁目录已删除。（陈旧锁清理路径在收口中单独验证。）
- [x] 4.2 各面受 `timeout ${CI_CHECK_TIMEOUT:-1800}s` 约束，超时按 `TIMEOUT` 记录并打印该面日志尾部。验证：`CI_CHECK_TIMEOUT=1 bash scripts/ci-check.sh next` 汇总 `next TIMEOUT（1s）`、退出码 1；`command -v timeout` 缺失时脚本自动关闭超时并提示。

## 5. 消费者侧口径（仅测试装配）

- [x] 5.1 `tests/logcat.Tests/LogcoreTestSupport.cs`：`DebugDll()` 优先取 `LOGCAT_LOGCORE_DLL`（未置位回落 `logcore/target/debug/logcore.dll`），`TestProxyExe()` 跟随 dll 同目录。验证：默认全量 cs 面 935/935 PASS（读快照）；变量指向不存在路径时 IT 报「缺少 …」（负向探针）。
- [x] 5.2 `logcat-next/Next.Tests/FileProxyIntegrationTests.cs`：代理 exe 路径跟随 `LOGCORE_DLL`（未置位回落开发树路径）。验证：默认全量 next 面 905/905 PASS；`LOGCORE_DLL` 指向只含 dll 的目录时用例报「缺少测试代理：…\probe-dllonly\logcore-test-proxy.exe」。
- [x] 5.3 `mcp/test/abi-info.e2e.test.ts`（apply 实测新增）：该文件原先把 dll 路径写死成开发树 `logcore/target/debug/logcore.dll`，四面并发首轮实测 `abi_info_diagnostic_on_stderr` 偶发失败（rust 面重链期间读到半成品 dll，报「文档打开成功」断言失败）。改为与其它 e2e 同款「环境变量 → 开发树回退」查找链，并由门控变量同时驱动 `skip`。验证：`npm run build` 通过；指向快照 dll 单跑 1/1 通过；随后两次默认全量互证。

## 6. 稳定性：单实例用例竞态

- [x] 6.1 `SingleInstanceTests` 与 `SingleInstanceNameTests` 并入同一个 `DisableParallelization` 的 xunit collection（沿 `LogcoreCollection` 既有模式），断言语义零改动。验证：cs 面全量 935/935 PASS；两类源码均带 `[Collection("SingleInstance")]`，`SingleInstanceCollection` 定义带 `DisableParallelization = true`。

## 7. 文档与对外说明同步

- [x] 7.1 `docs/TESTING.md` §10：表格、用法块（新增 `CI_CHECK_TIMEOUT`）、脚本行为（快照与环境变量、四面并发、回退前移、锁与超时）、实跑记录按本次实测重写；「rust 先独占 / `LNK1104` 故串行」旧口径已删除。
- [x] 7.2 `docs/TESTING.md` §3.7：补「消费者读快照、手动跑测试不必设变量」的说明，替换原「cargo 与 dotnet test 不得并行」的旧结论。
- [x] 7.3 对外描述面核查：两 README 只引用 cs 935 条与覆盖率，无脚本耗时 / 并发口径引用 → 无需改动（核查结论：无引用）。

## 8. 收口验证

- [x] 8.1 默认模式全量：四面全 PASS。实测（2026-12-12）**总墙钟 82s**：准备段约 6s + rust 59s / cs 61s / next 31s / mcp 73s 并发；对照「不限 mcp 并发」两次运行 105s / 107s（rust 被 I/O 争用拖到 95~96s），故在 `suite_mcp` 加 `--test-concurrency=${MCP_TEST_CONCURRENCY:-8}`。`rust cs` 两面单独跑 62s（rust 59s / cs 46s）用于定位争用源。连续两次默认全量均全绿。
- [x] 8.2 `--serial` 全量：四面全 PASS（rust 53s / cs 46s / next 20s / mcp 60s），**总墙钟 189s**；回退路径可用（回退验证在步骤 0.5 已跑 1/1）。
- [x] 8.3 与 CI 一致性核对：`.github/workflows/ci.yml` 零改动；rust 的 `--test-threads=1`、cs 的 en-US 钉语言、next 的 Release、mcp 的 `npm run build` + `node --test`（`npm test` 同款命令）与回退探针/定点命令逐条一致；唯一差异仍是 Node 版本矩阵，另加本地 mcp 的 `--test-concurrency`（仅压本地并发争用，不改用例，已在 `docs/TESTING.md` §10 声明）。
- [x] 8.4 AGENTS §2.7 核对：`git diff --stat` 为 `scripts/ci-check.sh`、`tests/logcat.Tests/LogcoreTestSupport.cs`、`tests/logcat.Tests/SingleInstance*.cs`、`logcat-next/Next.Tests/FileProxyIntegrationTests.cs`、`mcp/test/abi-info.e2e.test.ts`、`docs/TESTING.md` 与本 change 目录，**不含 `mcp/src/`** → 工具 schema 与描述零变化，部署产物无需更新。

## 9. wt 合入

- [x] 9.1 **不适用**：用户在 1.1 明确指示「不开 worktree，开始实施」，无 `wt/ci-precheck-parallel-rust` 分支可合入；改动直接落在 `master` 工作树（未提交，提交与否待用户指令）。归档门禁中的「wt 合入目标分支」以本说明关闭。
