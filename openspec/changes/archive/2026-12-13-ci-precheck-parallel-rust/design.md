# Design — ci-precheck-parallel-rust

## Context

现状与约束（2026-12-12 实测，日志在 `.tmp-test/ci-check/`；动机见 proposal.md）：

| 面 | 耗时 | 构成 |
| -- | ---- | ---- |
| rust | 60~64s | `cargo build` 增量约 3s + `cargo test --workspace -- --test-threads=1` 约 58s（1058 条串行，CI 契约） |
| cs | 51~55s | build 约 5s + 935 条 39s |
| next | 22~31s | build 约 10s + 905 条 9s |
| mcp | 58~84s | 主 run 约 58s（关键路径单文件）+ 回退验证约 1.2s |

默认模式现状为「rust 先独占跑完 → 其余三面并发」，墙钟 ≈ 64 + max(55, 31, 84) ≈ 2m24s。

关键事实（本轮探针取证，非推测）：

1. **dll 重写是真的**：`cargo build` 后 dll 为 7,928,320 B（`dev` profile）；随后 `cargo test --workspace --no-run` 会重链同一路径的 dll（8,034,816 B，SHA-256 不同，`test` profile 因 dev-dependencies 打开 `logcore_core` 的 `test-support` 特性而不同），第二次 `--no-run` 才是不写盘的 no-op（0.15s）。这就是 `LNK1104` 的成因，也说明「先 `--no-run` 预链，再让消费者用这份 dll」不可行——那是一份与 CI 口径不同的 dll。
2. **独立 target 目录不可行**：`CARGO_TARGET_DIR` 指到新目录时，全新编译在 `bzip2-sys` 的构建脚本上稳定失败（`cl.exe error D8050`，连续两次复现），本机无法冷启动第二份 target；且该目录与现有 `logcore/target`（7.47 GB）同级体量，磁盘与双份增量编译都不划算。
3. **mcp 面的瓶颈是单文件**：28 个测试文件串行合计 185.7s，其中 `log-access-slow` 62.5s（两条 25s 级大样本用例在文件内串行）、`export` 48.8s、`log-access` 33.5s；并行跑时主 run 墙钟 58.8s ≈ 最慢文件。即使把 `log-access-slow` 拆成两个文件（各 25s 级），mcp 也只能压到约 45~50s，仍高于 rust 面的 58s —— **四面并发后 mcp 不再决定墙钟，拆分零收益**。
4. **消费者对 dll 路径的口径不一致**：mcp 认 `LOGCAT_LOGCORE_DLL`；Next 的装载层认 `LOGCORE_DLL`（dll 探测顺序：环境变量 → 应用目录 → 开发树回退）；C# IT 硬编码 `<仓库根>/logcore/target/debug/logcore.dll` 与同名 `logcore-test-proxy.exe`。代理 exe 只有 C# IT（经 `LogcoreTestSupport.TestProxyExe()`）与 Next 的单个 e2e 类在用，mcp 不用。

## Goals / Non-Goals

**Goals：**

- 四面全并发后墙钟 ≈ 步骤 0 构建（10s 内）+ 最慢面，目标 70~80s 量级。
- 消费者加载的 dll 与 CI 口径一致（`cargo build` 的 `dev` profile 产物，而非 `test` profile）。
- 并发下不引入新的竞态（dll 锁、临时根、日志、回退验证）。
- 失败可诊断：任一面失败 / 超时 / 被防重入拦截时给出可直接定位的提示。

**Non-Goals：**

- 不改 rust 面的 `--test-threads=1`，不改 mcp 主 run 的用例内容与夹具。
- 不改 CI 工作流、不改任何产品代码与工具 schema。
- 不做「按改动面选择性跑」、不引入跳过开关。

## Decisions

### D1 原生库快照 + 环境变量注入，让 rust 面独占 target 目录

步骤 0 `cargo build` 成功后，把 `logcore.dll` 与 `logcore-test-proxy.exe` 复制到 `.tmp-test/ci-native/<时间戳>/`，随后：

- cs / next / mcp 三面统一通过环境变量指向快照：`LOGCAT_LOGCORE_DLL`（mcp 已支持，C# IT 新增支持）与本仓库 Next 装载层既有的 `LOGCORE_DLL`（next 面用）；
- 代理 exe 跟随 dll 同目录解析（快照目录含两者），C# 与 Next 各改一处取路径的代码，避免再加一个变量；
- rust 面继续在 `logcore/target/debug` 里随意重链，无人持有该文件。

**为什么不用其它三条路：**

| 备选 | 否决理由 |
| ---- | -------- |
| 步骤 0 改成 `cargo test --no-run` 预链，消费者用其产物 | 预链产物是 `test` profile 的 dll（`test-support` 特性被 dev-deps 打开），与 CI 的 C# 作业加载的 `dev` profile dll 不是同一份，等于把一致性验证换成了另一口径 |
| 给 rust 面单独 `CARGO_TARGET_DIR` | 本机冷编译稳定失败（事实 2）；且多付约 7 GB 磁盘与双份增量编译 |
| 预链后直接用 `cargo test --no-run` 产出的测试二进制跑用例（脚本层） | 需要解析 cargo 的 JSON 消息并自行聚合退出码，rust 面的命令形态从 `cargo test --workspace -- --test-threads=1` 变成自建 runner，与 CI 的「命令同款」信任基础脱钩 |

**快照生命周期**：每次运行新建目录（时间戳命名），随 `.tmp-test/` 一起被 git-ignore；不清理历史目录（与既有日志目录同策，体积为 MB 级）。

### D2 发现链回退验证前移到并行阶段之前

回退验证的语义是「清空 `LOGCAT_LOGCORE_DLL` → 解析到开发树 `logcore/target/debug` 的真实 dll → 读一次」。它与 rust 面的 dll 重写在时间上必然重叠（rust 面启动后约 3s 内重链），并发时可能撞上「dll 正被写入」的窗口。故把它从 mcp 面内挪到并行阶段之前的串行片段（实测约 1.2s），mcp 面只保留主 run。

代价是 +1.2s 串行，换来确定性；这也让 mcp 面不再需要面内并发与两份子日志的复杂度（回退输出直接进主日志，带明确分隔标记）。

### D3 防重入用 `mkdir` 原子锁

`mkdir` 在 POSIX 下是原子的，Git Bash 可用且无需 `flock`（本机 Git Bash 无 `flock`，已实测）。锁目录 `.tmp-test/ci-check.lock` 内写 PID；启动时若锁存在且 PID 仍存活则拒绝启动并提示，PID 已死则视为陈旧锁、清理后继续。运行结束（含失败与 `Ctrl-C` 的 `trap`）删除锁。

### D4 每面超时用 `timeout`

Git Bash 自带 `/usr/bin/timeout`（已实测）。各面统一包一层 `timeout <CI_CHECK_TIMEOUT:-1800>s`，超时按 FAIL 记录并打印该面日志尾部。理由：并发后任一面挂死会拖住整轮，而现状只能人工察觉。

### D5 单实例用例并入同一禁用并行 collection

偶发失败（上轮全量观测到一次）的成因是同进程内 `SingleInstanceTests`（默认名构造）与 `SingleInstanceNameTests`（断言注入名可再取）并发布置同名互斥量。两类的语义都是「同进程内互斥量真值表」，彼此无依赖，因此用既有的 xunit `CollectionDefinition(..., DisableParallelization = true)` 模式把两类收进同一个 collection（仓库已有 `LogcoreCollection` 先例）。不改成唯一注入名，是为了保留「缺省构造拿 logcat 现名」这一覆盖意图。

### D6 失败诊断保持「日志落盘 + 尾部打印」

沿用既有形态：各面独立日志 `<时间戳>.<面>.log`，失败 / 超时面自动打印末尾 40 行；汇总行同时给出 PASS/FAIL 与耗时。新增内容仅两条：超时面标注 `TIMEOUT`，被锁拦截时打印锁内的 PID 与 `--serial` 之外的解除方法。

### D7 mcp 面加文件级并发上限（apply 实测新增）

`node --test` 默认按核数起文件 worker（本机数十个 node 进程），与 rust 面的落盘用例抢 I/O：不限并发时 rust 面从 59s 拖到 95~96s、整轮 105~107s；`rust cs` 两面（不含 mcp）只要 62s，证明 mcp 的大样本夹具是主要争用源。故本地主 run 改为 `--test-concurrency=${MCP_TEST_CONCURRENCY:-8}`：mcp 面自身仍由最慢文件决定（约 73s），rust 回到 59s，整轮 **82s**。

CI 不在其列（CI 的 mcp 作业独占机器，用 `npm test` 原命令），因此该参数只存在于本地预检脚本，并在 `docs/TESTING.md` §10 声明为「仅压本地并发争用、不改用例」。

### D8 其余稳定性项保持现状

- 日志保留：`.tmp-test/ci-check/` 每次约 250KB，未加自动清理（与既有的 `.tmp-test/` 口径一致，避免误删排障现场）；
- 不引入重试：失败面重跑一次会掩盖真实竞态，宁可让人看到失败。

## Risks / Trade-offs

- **[四面并发加剧 CPU 争用，可能让时间敏感用例变脆]** → 本机 72 核实测各面耗时上升幅度有限；脚本保留 `--serial` 作为确定性兜底，并在 `--help` 与 `docs/TESTING.md` 写明低核机器优先串行。
- **[快照与真实产物不一致（复制后被改写）]** → 快照在步骤 0 结束后、并行阶段开始前一次复制完成，此后 rust 面才启动；消费者全程只读快照。
- **[rust 面重写 dll 期间恰好有人在用开发树产物]** → 只有脚本内部各面受影响，而它们已改读快照；人工手动跑 `dotnet test` 时不置变量、行为不变。
- **[Next 面改为读环境变量后掩盖「开发树回退」路径]** → 环境变量优先是 Next 装载层既定顺序（生产同款），回退验证仍由 D2 的串行片段覆盖，覆盖不减少。
- **[锁残留导致后续运行被拒]** → 锁内写 PID 并校验存活；陈旧锁自动清理。`trap` 覆盖异常退出。
- **[超时值过小误杀慢机器]** → 默认 1800s 远大于当前最慢面的 84s；可用 `CI_CHECK_TIMEOUT` 覆盖。

## Migration Plan

单次脚本 / 测试装配改动，无数据迁移：

1. 先落脚本（快照 + 注入 + 并发 + 锁 + 超时），单独跑 `bash scripts/ci-check.sh mcp` 与 `rust mcp` 验证；
2. 再落消费者侧口径（C# IT、Next e2e 代理路径），跑 `cs` / `next` 两面；
3. 全量跑默认模式与 `--serial` 各一次，比对四面 PASS 与墙钟；
4. 回滚方式：`git revert` 该次提交即可恢复「rust 先独占」形态（脚本与测试装配无数据副作用）。
