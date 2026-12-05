# Tasks

> 实施标识：分支 `wt/mcp-cache-maintenance`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 本轮范围硬约束：**不改 `crates/` 下任何文件**（core 侧维护原语已就位；design D1/D3）。
> 口径提醒：MCP 当前基线 **184 条**（本次实测），`docs/TESTING.md` 仍写 168，属既有文档滞后；本 change 结束时按实际数字更新。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-cache-maintenance`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：worktree 内 `npm --prefix mcp ci` + `npm --prefix mcp run build` + `npm --prefix mcp test` 全绿并记录口径数字（基线 184；worktree 内无 `logcore/target`，引擎 e2e 门控跳过 52 条）；确认 `crates/` 工作区无改动
- [x] 1.3 核对设计前提：`mcp/src/logcore/binding.ts` 的必需符号清单与 core 导出对齐；确认 `logcore_startup_maintain` 在真实 dll 中可绑（本机实测：koffi 缺失符号在**绑定期**抛错，故可选符号以 try/catch 落地）

## 2. 存储根解析（design D1 / D6）

- [x] 2.1 新增 `mcp/src/logcore/storage-roots.ts`：解析缓存目录、配置目录、临时产物目录——缓存目录优先取部署目录（承载 `package.json` 的目录）下的 `cache/` 子目录，该处不可写时回退 `%LOCALAPPDATA%\logcat-mcp\cache`；配置目录为部署目录；临时产物目录固定在系统临时目录下（`%TEMP%\logcat-mcp`）；解析结果在进程内缓存一次（对应 spec「解析结果在同一次进程运行内保持稳定」）
- [x] 2.2 同上：部署目录定位复用 `discovery.ts` 既有「自模块向上找 `package.json`（name=logcat-mcp）」判据（提取为 `logcore/package-root.ts` 供两处共用，不另立一套）；可写性判定用「能否创建目录 + 写探针文件」，与 `next` 侧 `StorageRootResolver` 口径一致
- [x] 2.3 `mcp/src/server.ts`：`resolveStorageRoots()` 改为消费新解析结果（现口径写死在 `%LOCALAPPDATA%\logcat-mcp\cache`）；既有 list/search/rows 用例的缓存隔离改由 `LOGCAT_MCP_CACHE_DIR` 注入（`LOCALAPPDATA` 注入在新口径下不再决定缓存落点），兜底分支由新增单元用例覆盖

## 3. 配置文件（design D2）

- [x] 3.1 新增 `mcp/src/logcore/config.ts`：从配置目录读取 `config.json`，支持 `cacheDir`（绝对路径）、`entryLimitBytes`、`dirLimitBytes`（正整数）；文件缺失或 JSON 无法解析时整体回落默认值并记诊断
- [x] 3.2 同上：单字段非法时该字段单独回落默认值，不影响同文件其它字段；默认值口径见 design D2（单条目上限 1 GiB、目录总量上限 1 GiB）；导出纯函数便于单测
- [x] 3.3 同上：`cacheDir` 为相对路径或非字符串时视为未提供（回落默认），并在诊断中说明；验证：单测覆盖缺失 / 合法 / 内容非法 / 单字段非法四种情形

## 4. 引擎维护入口（可选符号，design D3 / D5）

- [x] 4.1 `mcp/src/logcore/binding.ts`：引入可选符号表——`logcore_startup_maintain` 绑定失败时置为不可用而不抛错（koffi 在绑定期即抛，try/catch 即可），其余必需符号维持现有硬绑口径；缺必需符号仍使 MCP 整体不可用
- [x] 4.2 同上：新增维护调用方法，请求体 `{cacheDir, tempDir, entryLimitBytes?, dirLimitBytes?}`，返回 core 的统计结构 `{status, removedCorrupt, removedTempWrites, removedOrphans, skippedInUse, evicted, kept, freedBytes}`（形状照 C# 侧 `LogcoreMaintenance`）
- [x] 4.3 `mcp/src/logcore/engine-worker.ts`：新增维护操作分发；`mcp/src/logcore/engine.ts`：新增维护门面方法（走既有 worker 通道，design D5）；验证：worker 通道单测通过

## 5. 维护的触发与降级（design D4）

- [x] 5.1 `mcp/src/docs/manager.ts`：首次数据访问（打开文档）之前执行一次启动维护，同进程至多一次；维护在打开动作内部等待，不与打开并发
- [x] 5.2 同上：维护失败（引擎报错 / 符号缺失 / 目录不可写）一律吞掉并记标准错误诊断，打开动作照常完成，不向调用方返回因维护导致的错误
- [x] 5.3 同上：维护结果写标准错误诊断，含状态、各项统计与耗时（design D7）
- [x] 5.4 同上：维护的目录与上限取自本次运行的解析结果与配置文件；验证：断言维护发生在 plan 之前、重复打开不重复维护

## 6. 测试（design D9）

- [x] 6.1 `mcp/test/cache-maintenance.test.ts`：新增纯单元用例——存储根解析三分支、配置文件四种情形、容量上限取配置覆盖值
- [x] 6.2 `mcp/test/cache-maintenance.test.ts`：新增维护执行器的降级用例（引擎缺少维护入口 → 跳过；调用失败 → 收敛为失败结果；均不抛错）
- [x] 6.3 `mcp/test/maintain.e2e.test.ts`：新增引擎 e2e（真实 dll 门控）——预置损坏条目与 `.tmp-` 残留，断言维护后被清理且统计项与释放字节数为正
- [x] 6.4 `mcp/test/maintain.e2e.test.ts`：断言重复打开不重复维护；断言维护诊断写标准错误且不出现在标准输出
- [x] 6.5 `npm --prefix mcp test` 全量通过并报告口径数字（**201 条，201 通过 / 0 失败 / 0 跳过**，基线 184 +17；`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）；`git status` 确认 `crates/` 无改动
- [x] 6.6 CI 同口径验证：`cargo build` 通过；`bash scripts/run-tests-en-us.sh` → C# 主仓 **932/932**；Next.Tests **457/457**；Rust 侧零改动

## 7. 文档与收口

- [x] 7.1 `docs/TESTING.md`：更新 MCP 用例数（184 → 201，按实测口径）与新增用例的说明；Node 下限口径与 `mcp/package.json` 的 `>=22.6.0` 对齐（原写「≥20」）
- [x] 7.2 `mcp/README.md`：补「缓存与配置落位」小节（部署目录内 `cache/` 与 `config.json`、临时产物在系统临时目录、容量上限与可选项、`LOGCAT_MCP_CACHE_DIR` 覆盖、启动维护行为）
- [x] 7.3 `openspec validate mcp-cache-maintenance --strict` 通过
- [x] 7.4 wt 合入目标分支：`git merge wt/mcp-cache-maintenance` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`；本 change 未动 Rust 代码仍须全绿）；验证：master 上 `npm --prefix mcp test` **201/201 通过**，合入提交 `3b5c528` + 合并提交 `5a9f312` 在位

## Workflow follow-up

- 部署（本 change 改动 `mcp/`，已从 wt 部署，apply 完成后即部署、未等合入）：
  - 备份：原 `dist/` 已备份为部署目录下的 `dist.bak-20261205-202051`（76 个文件）；既有 `dist.bak-20261203` 保留未动。
  - 同步：wt 的 `mcp/dist` 产物已逐文件同步到部署目录 `D:\06.install\LogcatUse\logcat-mcp\dist\`（92 个文件）。
  - 冒烟（显式断言，非仅「进程能起」）：工具清单齐全（7 个：`context` / `export` / `info` / `list` / `marks` / `rows` / `search`）；文档打开成功；维护清理了预置的损坏条目与 `.tmp-` 残留（`removedCorrupt=1 removedTempWrites=1 freedBytes=26`）；维护诊断写标准错误且不出现在标准输出；标准输出仍只有协议消息；配置文件读取生效（合法取值被采用、非法字段单独回落并各记一条诊断）。全部通过。
  - 引擎 dll：本 change 未动 `crates/`，部署**未**同步 `vendor/logcore.dll`（沿用部署副本既有版本）。
- 旧缓存目录：不再使用，不做迁移脚本；用户已手工删除。
- 归档顺序：本 change 归档后，`openspec/specs/mcp/cache-maintenance/` 成为该能力的权威描述；`mcp-crash-stats` 与本 change 无覆盖冲突（前者加分析工具，后者管缓存与维护）。
- core 侧未做项（另记）：core 侧「取消打开仍落盘完整侧车」的泄漏已在 `50d6fb7`（fix(logcore): 取消装载不再落盘完整侧车）修复，与本 change 互补——本 change 的维护负责清理已落盘的残留。
