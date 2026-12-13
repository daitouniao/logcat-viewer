# Tasks

## 1. 准备与夹具

- [x] 1.1 ~~创建独立 worktree~~ **经用户当轮明确豁免：在主工作树直接实施**，不建 wt 分支、不做 wt 合入（用户指令覆盖 wt 约定）。本 change 不含 wt 标识
- [x] 1.2 将真实样本 CTXT 帧字节固化为 Rust 测试字面量夹具（沿用 dlt 测试现有「样本不入库、快照字面量进测试」模式）：注册帧（长名+短名+4 个厂商尾随参数）、使用帧（同 ECU/APID、短名命中）、形状不符帧（首参数非 STRG）、使用帧先于注册帧三种排列；验证：现行基线下解码产出 CTID 列为短名（回归 `dlt` 模块既有测试全过）

## 2. 识别与替换（logcore）

- [x] 2.1 verbose 参数解析附带参数类型标记（现仅返回文本），既有 verbose 用例回归不破坏；验证：`parse_verbose_params` 类型标记单测 + dlt 模块既有测试全过
- [x] 2.2 CTXT 注册帧识别与会话映射：日志类 verbose + ctid `CTXT` + 前两参数 STRG 建立键 `(ECU, APID, 短名)`、值长名，同键后写覆盖，长/短名为空或含空白字符不注册；测试用例：`dlt_ctxt_register_builds_mapping`、`dlt_ctxt_register_last_write_wins`、`dlt_ctxt_empty_name_skipped`、`dlt_ctxt_whitespace_name_skipped`
- [x] 2.3 产行替换：注册之后命中记录 CTID 段写长名，未命中原值，注册帧自身保持 `CTXT`；测试用例：`dlt_ctxt_substitution_after_registration`、`dlt_ctxt_no_hit_keeps_short_name`、`dlt_ctxt_registration_row_untouched`
- [x] 2.4 形状不符不注册且不判损坏（无损坏跳过计数、记录照常产出）；测试用例：`dlt_ctxt_malformed_registration_not_corrupt`

## 3. 持久缓存（logcore）

- [x] 3.1 打开源时从宿主缓存目录加载持久映射文件（固定名 JSON），缺失/不可读/损坏一律视为空缓存且不计损坏；测试用例：`dlt_ctxcache_load_missing_empty`、`dlt_ctxcache_load_corrupt_empty`
- [x] 3.2 解码阶段成功完成时合并写回：读现存 + 合并本次新增/更新键 + 原子替换写，既有无关条目保留，取消/失败不写回；测试用例：`dlt_ctxcache_merge_writeback`、`dlt_ctxcache_writeback_preserves_unrelated`、`dlt_ctxcache_cancel_no_writeback`
- [x] 3.3 持久缓存命中替换含注册帧之前的记录（端到端：预置缓存文件 → 解码 → 首行 CTID 即长名）；测试用例：`dlt_ctxcache_hit_replaces_before_registration`

## 4. 描述面核查与文档联动

- [x] 4.1 mcp 描述面核查：逐项核对涉及 DLT 十一列 / CTID 列语义的工具描述与字段文案（含 mcp 描述断言测试）；文案与行为不一致处同步修正，验证：mcp 描述断言测试全过（mcp/ 代码如有改动须按部署冒烟流程处理）
- [x] 4.2 `docs/TESTING.md` 用例数随本 change 联动更新；核查两 README 是否存在 DLT 列语义表述（如有则随打 tag 同步，不在本 change 内改）
- [x] 4.3 宿主缓存目录事实核查：确认 viewer / next / mcp 三宿主打开 DLT 源时的打开配置是否传入缓存目录、三宿主目录取值是否一致；结论记入本 change 备注——一致则维持「宿主零接线」设计，不一致则回报用户决策是否接线，验证：核查结论写入 change 目录备注文件并经用户确认（2026-12-13 随验收通过一并确认）

## 5. 收口

- [x] 5.1 全量测试收口并报告口径数字：Rust 侧 `cargo test`（logcore 串行 UT）+ C# 侧受影响类与全量（`dotnet test` 或 tstrun 口径，按 docs/TESTING.md）；无新增失败方可交付。**收口口径 = `bash scripts/ci-check.sh` 四作业面全绿**（2026-12-13 09:42，日志 `.tmp-test/ci-check/ci-check-20261213-094218.log`）：rust core 1082 + cabi 70 = 1152 过（2 条 `#[ignore]` 不计）；cs en-US Release 935/935；next 905/905；mcp 357 过零跳过 + 发现链回退验证过
- [x] 5.2 ~~wt 合入~~ 不适用：经用户豁免在主工作树实施，无 wt 合入动作（见 1.1）

## Workflow follow-up

- 验收通过后，用户明确指示归档后执行 `openspec archive`（无 wt 清除步骤）。
