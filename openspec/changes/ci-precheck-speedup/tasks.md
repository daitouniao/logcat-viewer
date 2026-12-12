# Tasks

## 1. 实施方式

- [x] 1.1 用户当轮明确指令「不开 wt，直接在 master 实施」，覆盖 AGENTS §2.3 的 worktree 约定：未建 `wt/ci-precheck-speedup`，改动直接落在 `master` 工作树（未提交，待用户指令）。→ 已按指令执行；无 wt 分支，故第 7 组「wt 合入」相应不适用。

## 2. ci-check.sh 并行化

- [x] 2.1 默认模式改为并发：新增 `--serial`（退回全串行），`--parallel` 保留为显式别名；`--fail-fast` 仅在串行生效的既有行为不变；`--help` 改用 awk 打印脚本头注释（不再依赖行号区间）。验证：`bash -n` 通过；`--help` 输出含 `--serial` 与「rust 先独占跑」；`bash scripts/ci-check.sh next` 正常汇总。
- [x] 2.2 mcp 面内主 run 与回退 run 并发：两路子进程分别落 `<时间戳>.mcp-main.log` / `.mcp-fallback.log`，`wait` 后聚合退出码，任一失败则 mcp 面 FAIL 并打印对应子日志末尾 40 行；回退子进程保持 `LOGCAT_LOGCORE_DLL=''`。验证：`bash scripts/ci-check.sh mcp` 全绿（PASS 63s），两份子日志均生成；主 run 340/340 零跳过（58.4s）、回退 1/1（1.2s）。失败分支（打印子日志尾部）经代码走查确认，未做故意破坏验证。
- [x] 2.3 面间顺序约束（apply 实测新增）：四面全并发时 rust 面报 `LNK1104: 无法打开文件 …\deps\logcore.dll`（`cargo test` 重链 dll 与其它面加载相撞）。改为「rust 先独占、其余三面并发」，复跑四面全 PASS。验证：默认全量 rust PASS 60s + 并发 cs 55s / next 31s / mcp 84s。

## 3. 回退验证定点化（CI 与脚本同批）

- [x] 3.1 `.github/workflows/ci.yml` 的「Verify dll discovery fallback (dev tree)」步骤改为 `node --test --test-name-pattern "打开夹具并返回元信息" dist/test/log-access.test.js`，注释说明「探针 + 定点一条真实读取」的理由。验证：命令与 3.2 逐字一致（仅环境变量作用域写法不同：CI 步骤级、脚本子 shell 内）。
- [x] 3.2 `scripts/ci-check.sh` 回退命令同步；头注释同步口径。验证：探针命中 `dll source = devtree`，定点用例 1/1 通过（合计约 1.2s，原 41s）；脚本内无旧的整文件回退命令。
- [x] 3.3 Node 版本兼容核对：`--test-name-pattern` 自 Node 18.17 / 20 起提供，CI 矩阵的 Node 26 / 22 均可用；本机 Node 26.8.1 实跑通过。验证依据：Node 官方 CLI 文档的 flag 引入版本 + 本机实跑；未改 CI 版本口径。

## 4. 大样本夹具瘦身

- [x] 4.1 `mcp/test/log-access-slow.test.ts`：`bigLineCount` 5_000_000 → 2_000_000，文件头与行内注释同步为 200 万行 / 装载约 24s。验证：`npm run build` 通过；`node --test dist/test/log-access-slow.test.js` 2/2 通过，文件墙钟 53.8s（`open progress cancel` 27.5s、`open cancel e2e` 24.8s；改造前 79s）。
- [x] 4.2 `mcp/test/export.test.ts`：`CANCEL_LINE_COUNT` 4_000_000 → 2_000_000，夹具注释与「不缩到 100 万」的边界说明同步。验证：`node --test --test-name-pattern "大样本导出中途取消" dist/test/export.test.js` 通过，用例墙钟 33.6s（改造前 87s）。

## 5. 文档口径同步

- [x] 5.1 `docs/TESTING.md` §7：主 run 340 条不变、回退 run 63 → 1 条、慢用例夹具 200 万行、回退验证说明改写。
- [x] 5.2 `docs/TESTING.md` §10：用法块（默认并发、`--serial`）、脚本行为（rust 先独占、mcp 面内并发、子日志命名）、实跑记录按本次实测数字重写；旧的「7 分 3 秒 / mcp ~320s」口径已替换。
- [x] 5.3 README 数字联动核查：两 README 只引用 cs 的 935 条与覆盖率，无 mcp 用例数 / 回退 run 数字引用 → 无需改动（核查结论：无引用）。

## 6. 收口验证

- [x] 6.1 mcp 面口径：`bash scripts/ci-check.sh mcp` → PASS 63s；主 run 340/340 零跳过、回退 1/1、探针命中 devtree（改造前 186s）。
- [x] 6.2 全量口径：默认模式 `bash scripts/ci-check.sh` → 四面全 PASS，墙钟约 2m24s（rust 60s → 并发 cs 55s / next 31s / mcp 84s）；`bash scripts/ci-check.sh --serial` → 四面全 PASS，合计约 3m21s（64 + 51 + 22 + 64）。
- [x] 6.3 CI 与脚本一致性核对：mcp 主 run 命令、回退探针 + 定点命令、`LOGCAT_LOGCORE_DLL` 取值两处一致；仅剩「CI 跑 Node 26/22 矩阵、本地只跑当前 Node」这一既定差异。
- [x] 6.4 AGENTS §2.7 部署核对：`git diff --stat` 仅 `ci.yml` / `docs/TESTING.md` / 两个 mcp 测试文件 / `scripts/ci-check.sh`，不含 `mcp/src/` → 工具 schema 与描述零变化，**部署产物无需更新**。
- [x] 6.5 观察记录：一次全量运行中 cs 面 `SingleInstanceNameTests.注入名生效_同名互斥_异名并存` 因 `Local\logcat-viewer-single-instance` 被占用失败；单跑 cs 与复跑全量均通过，属既有互斥量测试间 / 外部进程竞态，与本 change 无因果，记录在 design 风险项，不在本 change 修复。

## 7. wt 合入

- [x] 7.1 **不适用**：用户在 1.1 明确指示不开 wt、直接在 `master` 实施，无 `wt/ci-precheck-speedup` 分支可合入；归档门禁中的「wt 合入目标分支」以本说明关闭。改动目前为 master 工作树未提交状态，提交与否待用户指令。
