# Tasks

## 1. 准备与夹具

- [ ] 1.1 创建独立 worktree：分支 `wt/dlt-ctxt-longname-cache`，路径按 `git worktree list` 定位（apply 开始时经用户授权创建；本条记录 worktree 标识，禁写绝对路径）。验证：`git worktree list` 出现该分支与目录
- [ ] 1.2 将真实样本 CTXT 帧字节固化为 Rust 测试字面量夹具（沿用 dlt 测试现有「样本不入库、快照字面量进测试」模式）：注册帧（长名+短名+4 个厂商尾随参数）、使用帧（同 ECU/APID、短名命中）、形状不符帧（首参数非 STRG）、使用帧先于注册帧三种排列；验证：现行基线下解码产出 CTID 列为短名（回归 `dlt` 模块既有测试全过）

## 2. 识别与替换（logcore）

- [ ] 2.1 verbose 参数解析附带参数类型标记（现仅返回文本），既有 verbose 用例回归不破坏；验证：`parse_verbose_params` 类型标记单测 + dlt 模块既有测试全过
- [ ] 2.2 CTXT 注册帧识别与会话映射：日志类 verbose + ctid `CTXT` + 前两参数 STRG 建立键 `(ECU, APID, 短名)`、值长名，同键后写覆盖，长/短名为空不注册；测试用例：`dlt_ctxt_register_builds_mapping`、`dlt_ctxt_register_last_write_wins`、`dlt_ctxt_empty_name_skipped`
- [ ] 2.3 产行替换：注册之后命中记录 CTID 段写长名，未命中原值，注册帧自身保持 `CTXT`；测试用例：`dlt_ctxt_substitution_after_registration`、`dlt_ctxt_no_hit_keeps_short_name`、`dlt_ctxt_registration_row_untouched`
- [ ] 2.4 形状不符不注册且不判损坏（无损坏跳过计数、记录照常产出）；测试用例：`dlt_ctxt_malformed_registration_not_corrupt`

## 3. 持久缓存（logcore）

- [ ] 3.1 打开源时从宿主缓存目录加载持久映射文件（固定名 JSON），缺失/不可读/损坏一律视为空缓存且不计损坏；测试用例：`dlt_ctxcache_load_missing_empty`、`dlt_ctxcache_load_corrupt_empty`
- [ ] 3.2 会话结束合并写回：读现存 + 合并本次新增/更新键 + 原子替换写，既有无关条目保留；测试用例：`dlt_ctxcache_merge_writeback`、`dlt_ctxcache_writeback_preserves_unrelated`
- [ ] 3.3 持久缓存命中替换含注册帧之前的记录（端到端：预置缓存文件 → 解码 → 首行 CTID 即长名）；测试用例：`dlt_ctxcache_hit_replaces_before_registration`

## 4. 描述面核查与文档联动

- [ ] 4.1 mcp 描述面核查：逐项核对涉及 DLT 十一列 / CTID 列语义的工具描述与字段文案（含 mcp 描述断言测试）；文案与行为不一致处同步修正，验证：mcp 描述断言测试全过（mcp/ 代码如有改动须按部署冒烟流程处理）
- [ ] 4.2 `docs/TESTING.md` 用例数随本 change 联动更新；核查两 README 是否存在 DLT 列语义表述（如有则随打 tag 同步，不在本 change 内改）

## 5. 收口

- [ ] 5.1 全量测试收口并报告口径数字：Rust 侧 `cargo test`（logcore 串行 UT）+ C# 侧受影响类与全量（`dotnet test` 或 tstrun 口径，按 docs/TESTING.md）；无新增失败方可交付
- [ ] 5.2 将 `wt/dlt-ctxt-longname-cache` 合入 `master`（归档前置条件，归档前勾选关闭）

## Workflow follow-up

- 验收通过后按归档门禁执行：tasks 全关 + wt 已合入 `master`，用户明确指示归档后 `openspec archive` 并同批清除 worktree。
