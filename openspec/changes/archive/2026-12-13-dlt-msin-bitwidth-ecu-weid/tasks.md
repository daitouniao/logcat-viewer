# Tasks

## 1. 准备

- [x] 1.1 本次 apply 经用户当轮授权在**主工作树**直接实施：不建 worktree、不开 `wt/` 分支（用户指令覆盖 AGENTS §2.3 的 worktree 约定）。验证：`git status` 仅含本 change 相关改动，无任务外文件
- [x] 1.2 受影响用例盘点（四面）：Rust `format::dlt` 用例中含 `[error]`/`[warn]`/`[info]`/`[MOBI]`/msin 字节字面量的断言；`logcat-next/Next.Tests/DltFileLoadIT.cs` 与 `mcp/test/analysis.test.ts` 的 msin 组装夹具；`mcp/test/filter-contract-align.test.ts` 与 `mcp/dev/smoke-blackbox-alignment.mjs` 的 ECU 文案断言。验证：清单落在本 tasks 下方备注

## 2. 位宽修正（logcore）

- [x] 2.1 `decode_record` 的 mstp/mtin 提取改官方位宽（MSTP bits1–3、MTIN bits4–7）；`gen.rs` 打包点改 `mtin<<4`——`log_record_ex` 与 `nonverbose_record` 必需、`control_record` 数值不变（注释同步）、`tests.rs` 直接组装 msin 的两处同步；测试用例：MSIN=0x51 → log/debug、MSIN=0x41 → info、保留 MTIN → 级别空（对应 spec 场景）
- [x] 2.2 受影响既有用例期望同步（按 1.2 清单逐条修正并复跑 dlt 模块全量），含 `logcat-next/Next.Tests/DltFileLoadIT.cs` 与 `mcp/test/analysis.test.ts` 的夹具打包改 `mtin<<4`（断言文本与级别值不变）；验证：`cargo test -p logcore_core --lib format::dlt` 全过

## 3. ECU 现值（logcore）

- [x] 3.1 `decode_record` 留存 WEID 字段值，ECU 现值 = WEID 非空优先、否则存储头；行内 ECU 段与 CTXT 映射键统一用现值；测试用例：含 WEID → `NAV`、WEID 空值 → 回退存储头、无 WEID → 存储头、映射键联动命中与跨 ECU 不命中（对应 spec 场景）
- [x] 3.2 CTXT 持久缓存不迁移旧键（design D3，用户拍板），补一条说明性断言或注释；同步缓存用例口径：`seed_ctxt_cache` 键 `MOBI` → `NAV`，`dlt_ctxcache_merge_writeback_on_success` 的夹具改带 WEID `NAV`；验证：重新注册后重建命中

## 4. 描述面与文档联动

- [x] 4.1 mcp 文案全量对齐：`search` / `rows` / `summarize`（`groupBy` 两处）描述中 ECU 来源表述改为现值口径；`filter-contract-align.test.ts` 断言与 `dev/smoke-blackbox-alignment.mjs` 正则同步；核对 `specs/mcp/analysis` delta 与实现一致；mcp 改动按部署冒烟流程收口（§2.7）
- [x] 4.2 `docs/TESTING.md` 用例数联动；两 README 的类型/级别/ECU 列语义表述随打 tag 同步（不在本 change 内改）
- [x] 4.3 注释口径同步：`crates/core/src/parse.rs`（`ecu` 字段说明）、`crates/core/src/format/dlt/ctxt.rs`（映射键注释）、`logcat-next/Next.Interop/LogcoreModels.cs`、`mcp/src/logcore/layout.ts`、`mcp/src/tools/rows.ts`

## 5. 收口

- [x] 5.1 全量测试收口并报告口径数字：`bash scripts/ci-check.sh` 四作业面（与本仓现行收口口径一致）；无新增失败方可交付。本次 AI 终端无法跑一键脚本（`bash` 指向 WSL 存根、`timeout` 被 Windows 同名命令抢占），已按面手工跑齐：rust UT 1087/1087（串行，另 2 条 ignore）、cs UT 935/935（Release + en-US）、next UT+IT 905/905（Release）、mcp 357/357；push 前仍须在普通终端跑一次一键脚本
- [x] 5.2 在主工作树将改动提交到 `master`（本次未建 worktree，无 `wt/` 合入任务；用户当轮指令覆盖 AGENTS §2.3）

## Workflow follow-up

- 验收通过后按归档门禁执行：tasks 全关 + 用户明确指示归档后 `openspec archive`；本次无 worktree，无需 wt 合入与清除步骤。
- 归档顺序依赖已解除：`dlt-ctxt-longname-cache` 已归档，其「上下文注册缓存与长短名替换」需求已在主 specs 中，本 change 直接对其 MODIFY。

## 备注：受影响用例清单（1.2 盘点结果）

- Rust `format::dlt`：直接组装 msin 的 6 处（`tests.rs` 的 `1|(4<<5)` 系、`4u8<<5`、控制记录 `3<<1`）、快照字面量 3 条（`dlt_ctxt_registration_row_untouched`、`decode_real_sample_strg_record`、`dlt_ctxcache_merge_writeback_on_success` 夹具）、CTXT 持久缓存种子键（`MOBI`→`NAV`）。
- 非 Rust 合成夹具：`logcat-next/Next.Tests/DltFileLoadIT.cs`（`mtin<<5`）、`mcp/test/analysis.test.ts`（`mtin<<5`）。
- 文案断言：`mcp/test/filter-contract-align.test.ts`（`storage-header ECU id` 正则）、`mcp/dev/smoke-blackbox-alignment.mjs`（同正则）；文案本体在 `mcp/src/tools/search.ts`、`rows.ts`、`summarize.ts`（两处）。
- 注释口径：`crates/core/src/parse.rs`、`format/dlt/ctxt.rs`、`logcat-next/Next.Interop/LogcoreModels.cs`、`mcp/src/logcore/layout.ts`。

