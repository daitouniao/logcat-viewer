# Design — mcp-e2e-speedup

## Context

mcp 测试面现状（2026-12-12 实测，见 proposal）：主 run（`node --test dist/test/*.test.js`，340 条）墙钟 155~189s，发现链回退 run（`node --test dist/test/log-access.test.js`，65 条）墙钟 155~205s。日志按用例拆解显示：

- log-access 测试文件内两条墙钟用例「大样本打开中途取消」（56~83s）与「携带进度令牌的进度通知」（57~83s）在**同文件内串行**，构成主 run 关键路径；node --test 的并行发生在文件级，文件内用例恒串行；
- 回退 run 按文件名定点运行 log-access 测试文件，把这两条用例连同 500 万行夹具生成完整重跑，而其目的仅是「devtree 发现链 + 一次真实数据访问」；
- 关键实现事实：`bigPath`（`bigLineCount = 5_000_000`，约 350MB）仅被这两条取消用例引用；文件内 L106 注释「约 1.2M 行」已过时；项目 8 个 e2e 测试文件均各自持有 `initialize` / `callTool` / `startServer` 的 helper 副本（共享层只有 `test/helpers/` 的 server-process、raw-client、marks-sidecar）。

## Goals / Non-Goals

**Goals:**

- 回退 run 不再包含两条墙钟用例与 500 万行夹具生成；
- 主 run 中两条墙钟用例获得独立文件，借 node --test 文件级并行与 export e2e 等重叠；
- 用例总数（npm test 通配 340 条）与通过标准不变；CI 步骤与 `ci-check.sh` 命令不变。

**Non-Goals:**

- 不改引擎、不改任何工具行为与描述（无 spec delta）；
- 不做 Rust 串行口径、C#/Next 测试面的提速（体量小且有既有约束，见 proposal）；
- 不引入慢用例跳过开关、不做夹具磁盘缓存（收益小且添契约，见 Decisions）；
- 不动 `docs/TESTING.md` 已记录的「CI runner 装载 500 万行实测 ~18s」等环境事实；
- **不做测试根目录环境变量化**（`TempRoot` / `SpoolPaths.DefaultRoot` 加 env 覆盖以解 AI 沙箱「删工作区目录」伪失败）——已决策另建 change 承接，本 change 不碰 C# 产品代码；
- **不查证 rust `descriptor_readable_after_failure` 间歇失败真因**（疑似引擎装载与测试删除文件的竞态，非沙箱问题）——已决策以探索笔记单独取证，不混入本 change；
- **不做伪失败豁免清单自动化**（ci-check.sh 内置已知伪失败名单自动对照）——已决策不做：白名单腐化会掩盖真回归，沙箱结果不作 push 依据的口径已由 AGENTS.md §一.7 固化。

## Decisions

### D1 拆分而非跳过开关——用一个改动同时达成两处收益

**决策**：新增 `mcp/test/log-access-slow.test.ts`，将两条取消用例的 describe 块连同 `bigPath` 夹具生成整体迁入；log-access 测试文件删除对应内容（含 `bigLineCount`、`bigPath` 声明与生成段）。

**理由**：回退验证步骤按文件名定点运行 log-access 测试文件，拆出后慢用例自动从回退 run 排除——无需 CI 步骤改动、无需新增环境变量契约，一处改动同时拿到「回退去重」与「主 run 文件级并行」两项收益。

**否决的备选**：`LOGCAT_MCP_SKIP_SLOW` 类环境开关 + 回退步骤置位——需要同时改测试文件、ci.yml、ci-check.sh 三处并新增一个环境契约，且主 run 的文件内串行问题（56s+57s）依然存在；开关只解决一半问题还多背一个契约。

### D2 新文件自持 helper 副本，不做共享层抽取

**决策**：新文件照项目既有模式自带 `startServer` / `initialize` / `callTool` / 断言辅助（与 abi-info、export 等 8 个文件一致），共享 helper 抽取不在本 change 范围。

**理由**：与项目现有模式一致（design 规则：优先引用项目现有模式）；抽取公共 helper 会触及 8 个文件，超出本 change 的加速目标且放大回归面。重复成本（约 60 行）是既有模式已接受的。

### D3 夹具随用例整体迁移，行数注释顺带修正

**决策**：500 万行生成循环随两条用例迁入新文件的顶层 `before()`；旧文件删除该生成段；迁移时把「约 1.2M 行」过时注释改为与 `bigLineCount = 5_000_000` 一致的表述（含回退 run 不再生成此夹具的说明）。

**理由**：夹具仅被这两条用例引用（已核实），整体迁移无残留；留在旧文件会产生「生成即弃」的纯浪费。

### D4 慢文件命名与归属

**决策**：命名 `log-access-slow.test.ts`（编译产物 `dist/test/log-access-slow.test.js`），落位紧邻源文件。

**理由**：`npm test` 通配 `dist/test/*.test.js` 自动纳入，无需改脚本；文件名自释「同域慢用例」，与 log-access 的从属关系显式可见，避免后续有人往通配外遗漏或往回退步骤误加。

### D5 收益落点与验证口径

**决策**：验证口径改为——主 run 墙钟约 115~120s（慢文件 ~115s 为新关键路径，与 export e2e ~70s 重叠）；回退 run 墙钟约 30~40s（63 条，无大样本生成）；mcp 面合计约 155s（原 316~401s）。串行全量预期 7m3s → 约 4m30s。`ci-check.sh` 汇总与 TESTING.md 按此更新。

**理由**：node --test 的文件级并发默认随可用核数伸缩；本机 72 核下重叠充分，CI runner（2~4 核）下慢文件与 export e2e 并行仍优于原串行链（130s vs 115s+70s 的取 max），收益方向一致、幅度以 CI 实测为准。

**否决的备选**：进度取消与打开取消各拆一个文件（极限并行，主 run 关键路径可从 ~125s 降至 ~85s，再省约 40s）——收益递减，代价是两份 5M 行夹具（各约 350MB）同时写盘，CI 低核 runner 争用风险升高；本 change 核心收益（回退去重 + 主 run 脱离串行链）单文件案已达成。

## Risks / Trade-offs

- **[CI runner 资源争用]** 慢文件（5M 行生成 + 两次引擎装载）与 export e2e（4M 行生成）并行，低核数 runner 上可能互相拖慢 → 主 run 墙钟按「取最大」结算，并行优于串行链在数学上恒成立；apply 后观察一次真实 CI 耗时再定是否需要错峰（不预设）。
- **[回退 run 验证强度下降]** 回退 run 从 65 条降到 63 条——减去的恰是与回退目的无关的两条墙钟用例，发现链解析、握手、真实数据访问（log access e2e 组 14 条）全部保留 → 验证目的不变。
- **[拆分引入的引用遗漏]** `bigPath` / `bigLineCount` 若在旧文件残留引用会编译失败 → tsc 构建即时暴露，属可即时回退的低风险。
- **[用例计数漂移]** 主 run 总数 340 不变（-2 +2），回退 run 65 → 63；TESTING.md 与冒烟断言同步新口径，防止后续按旧数字误判。

## Migration Plan

纯测试布局调整，无部署影响（§2.7 部署核对在本 change 仅需确认工具 schema 与描述未被触碰——本 change 不改 src/，核对退化为确认 diff 不含 src/）。回滚 = revert 单个 commit。

## Open Questions

（无——实现路径唯一，无待决取舍。）
