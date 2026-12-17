# Tasks

## 1. 准备

- [x] 1.1 在 `master` 主工作树直接实施（用户 2026-12-17 当轮决定：**不使用独立 worktree**，实施完成后即归档、提交并清理；本条取代 AGENTS.md §2.3 的常规 worktree 约定）。验证：实施前后 `git status` 除本 change 目录与本 change 涉及的代码/测试/文档文件外无其他改动，主工作树无残留构建产物入库。
- [x] 1.2 确认三处同形实现的现状基线与断言点：Rust `crates/core/src/export.rs` 的 `tm_text`、TypeScript `mcp/src/logcore/layout.ts` 的 `deriveTmTimestamp`、C# `logcat-next/Next.Interop/LogcorePageDecoder.cs` 的 `DecodeTimestamp`；测试断言点为 `crates/core/src/export.rs`（`export_dlt_timestamp_formats_tm`）、`mcp/test/layout-v4.test.ts`、`mcp/test/logcore-layout.test.ts`、`mcp/test/tool-description-sync.test.ts`、`logcat-next/Next.Tests/PageDecodeTests.cs`（`DecodePage_v4_dlt_row_tm_mm_ss_ff` / `..._minutes_unbounded`）。验证：改动前跑一遍上述用例确认当前为旧形态（`0:07.24` / `90:00.00`）。

## 2. 三处同形实现改为四位小数

- [x] 2.1 Rust `crates/core/src/export.rs` 的 `tm_text` 改为 `分:秒.四位小数`：`minutes = tm / 600_000`、`seconds = (tm / 10_000) % 60`、`frac = tm % 10_000`（四位零填充）；**同文件三处注释同批改**——`CellValue::Tm` 变体注释（不再写「按 `分:秒.百分秒` 写出」）、`cell_value` 的 `timestamp` 分支注释、`tm_text` 函数注释（不再写「百分秒两位 / 1 百分秒 = 100 计数」，改写为四位小数与 0.1 毫秒计数一一对应）。验证：`cargo test -p logcore_core --lib -- export_dlt_timestamp_formats_tm` 绿（断言同步改后）。
- [x] 2.2 TypeScript `mcp/src/logcore/layout.ts` 的 `deriveTmTimestamp` 同步改为四位小数，与 2.1 逐字符同形；**同文件类型注释（`timestamp` 字段声明）与函数注释同批改**，`mcp/src/docs/manager.ts` 的 `presentRow` 注释（`分:秒.百分秒` → 四位小数表述）同批改。验证：`npm test`（mcp 目录）中 `layout-v4.test.ts`、`logcore-layout.test.ts` 相关用例绿。
- [x] 2.3 C# `logcat-next/Next.Interop/LogcorePageDecoder.cs` 的 `DecodeTimestamp` 同步改为四位小数，与 2.1 逐字符同形；**其 XML 注释（`时间戳列取值判序` 段，不再写「百分秒两位，1 百分秒 = 100 计数」）同批改**；`FormatTimestamp`（数值时间戳 `秒.微秒` 六位）不动。验证：`dotnet test logcat-next/Next.Tests` 中 `PageDecodeTests` 全绿。
- [x] 2.4 三处一致性固化：每处各带一条同值断言（输入 `tm = 72453` → `0:07.2453`；`tm = 54000000` → `90:00.0000`；`tm = 0` → `0:00.0000`），MUST NOT 出现任一处仍是两位小数。验证：三套测试各自绿，且实现与测试中 `0:07.24` / `90:00.00` 字面量零残留（`grep` 复核；测试用例名如 `timestamp_formats_tm_mm_ss_ff` 语义已变，随之改名）。

## 3. MCP 描述面与契约版本（§2.7）

- [x] 3.1 MCP 工具描述与 schema 注释同批改（六处旧形态文案，**必改非可选核对**）：`mcp/src/tools/rows.ts` 的 zod 字段描述（`分:秒.百分秒`）与 rows 工具描述散文（`"minutes:seconds.centiseconds"`、`centiseconds are floor((counts % 10000)/100)`）、`mcp/src/tools/context.ts` 的 context 工具描述散文（`"minutes:seconds.centiseconds"`）、`mcp/src/logcore/layout.ts` 与 `mcp/src/docs/manager.ts` 的注释。验证：全文 `grep` 旧形态字面量零残留。
- [x] 3.2 描述断言同步：`mcp/test/tool-description-sync.test.ts` 断言了 `"minutes:seconds.centiseconds"`（不改必然红），改为四位小数表述并保留其余来源与独立性断言（`0.1 ms counts`、`minutes unbounded`、`absent when the row carries no relative timestamp` 等）。验证：该文件用例绿；断言值与实现输出一致。
- [x] 3.3 MCP 契约版本递增：`mcp/src/contract.ts` 的 `CONTRACT_VERSION` 由 `0.6.0` 改为 `0.7.0`，版本注释追加本变更条目（`timestamp` 字段取值形态变更属不向后兼容变更，判定链见 design D5）。验证：`mcp/test` 中涉及契约版本的用例绿；`info` 工具结果返回 `0.7.0`。

## 4. 规格与文档

- [x] 4.1 核对 `docs/TESTING.md` 与双 README 的用例数 / 徽章数字是否因测试改动而变化，变化则同批更新（README 与 README.zh-CN.md 同步）；本 change 不新增用例则数字应不变，须在完成记录中写明「不变」及依据。验证：数字与实际跑测结果一致。
- [x] 4.2 核对 `mcp/README.md` 是否提及 `timestamp` 形态（有则同批改，无则记「无描述面」）。验证：`grep` 复核并记录结论。

## 5. 部署与冒烟（mcp 面）

- [x] 5.1 从 wt 构建 MCP 产物（`npm run build`）并部署到 `D:\06.install\LogcatUse\logcat-mcp\`：① 先备份原 `dist/` 为 `dist.bak-YYYYMMDD`（同名则追加时间后缀，不覆盖）；② 将 wt 构建产物同步到部署目标的 `dist/`。验证：备份目录存在且内容为部署前版本。
- [x] 5.2 **引擎 dll 同步**（本 change 改了 Rust 引擎，`crates/core/src/export.rs` 编入 `logcore.dll`）：将 `logcore/target/<profile>/logcore.dll` 同步到部署目标的 `vendor/logcore.dll`（先按既有命名惯例备份原 dll），并在汇报中注明 dll 来源 profile。验证：部署目标 dll 为本次构建产物。
- [x] 5.3 部署冒烟：工具清单齐全 + **关键文案断言在位**（描述里已是四位小数表述、旧形态字面量不存在）+ 以 DLT 样本读行，确认 `timestamp` 字段为四位小数形态（`0:07.2453`）。验证：冒烟输出记录在案。

## 6. 合入与收口

- [x] 6.1 本机普通终端跑 CI 同口径验证：`bash scripts/ci-check.sh` 四作业面全绿（Rust 串行 UT、主仓 C# Release en-US、Next.Tests、MCP 含发现链回退验证）；另跑 `cargo test --workspace -- --test-threads=1` 与 `dotnet test` 全量无新增失败。记录各面结果与跳过类别。
- [x] 6.2 提交实施改动：commit message `fix(dlt): 时间戳列改四位小数，保留 tm 计数的 0.1 毫秒分辨率`（含本 change 的 proposal/design/tasks 与 spec delta）。
- [x] 6.3 归档：执行 `openspec archive dlt-timestamp-precision`（delta 合入 `openspec/specs/`，change 移入 `openspec/changes/archive/`），并提交归档产物（commit message `docs(openspec): 归档 dlt-timestamp-precision，沉淀相对时间戳四位小数契约`）。
- [x] 6.4 清理：确认无 worktree 残留（本 change 未使用 worktree，§2.3 的 worktree 清除不适用）；确认部署目标备份已留档、临时文件已清理。
