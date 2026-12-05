# Tasks

## 1. 准备

- [x] 1.1 创建 change 专属 worktree（分支 `wt/logcore-crash-attribution`，路径以 `git worktree list` 定位）并记录标识。说明：主工作树在 apply 前已有未提交的规划/笔记改动（本 change 目录本身未跟踪），本次代码改动全部在 worktree 内完成
- [x] 1.2 记录改动前基线：在 worktree 内按串行口径跑 `cargo test --workspace -- --test-threads=1`，记录用例数与「无失败」。基线：core 743 + cabi 46 = **789 通过**，0 失败，2 ignored（2026-12-05，worktree 内）

## 2. 判据大小写与头行触发

- [x] 2.1 快筛增加 `signal` 的 ASCII 大小写不敏感扫描（按字节找 `s`/`S` 后做 6 字节比较），保留既有四个关键字；验证：新增 `crash_screen_case_insensitive_signal` 覆盖 `signal` / `Signal` / `SIGNAL` 均命中快筛，普通含 `signal` 文本仍进入提取后由反例排除
- [x] 2.2 信号提取的大小写与规范名：关键字与白名单信号名按 ASCII 大小写不敏感比较，命中后返回白名单规范大写名；验证：`crash_extractor_native` 扩充为 `SIGNAL` / `Signal` / `signal 4 (sigill)` 均得 `KIND_NATIVE` 且异常类型为 `SIGSEGV` / `SIGABRT` / `SIGILL`，`SIGFOO` 与普通文本仍不命中
- [x] 2.3 提取改为头行触发：Java 要求首行含 `FATAL EXCEPTION:`、Process 在窗口内；Native 要求首行含 signal，或首行是 Tombstone 头且在窗口内找到 signal；ANR 要求首行以 `ANR in ` 开头；窗口内其它行的标记不得单独决定类别；验证：新增 `crash_extractor_head_only_trigger`、`crash_extractor_window_marker_does_not_reclassify`、`crash_extractor_tombstone_requires_head`，并保留 Process 超窗、ANR 非包名反例
- [x] 2.4 同步 `crash.rs` 模块注释中的判据说明（头行触发、大小写口径、Tombstone 块归属），并删除「判据与 C# `CrashExtractor` 对齐」的旧表述，改为说明 core 侧独立判据、旧壳另立修复；验证：注释与最终行为逐条一致，无「窗口内先见头则归 Tombstone」「与 C# 对齐」等旧表述

## 3. 归属与缓存失效

- [x] 3.1 逐行追加时抑制 Tombstone 块内 signal 行成为新头行，抑制判定必须在 `feed_pending` **之前**完成（第 3 行前瞻会在喂入时定稿并移出待定集合）：当前行消息含 signal、且此刻待定集合存在以 `*** *** ***` 开头且尚未集满前瞻的头行时，不新建待定崩溃；该行随后照常喂入窗口作为信号名证据；验证：新增 `tombstone_block_yields_single_crash`（块内仅头行带摘要）、`tombstone_signal_at_last_lookahead_suppressed`（signal 为第 3 行前瞻仍被抑制）与 `signal_beyond_tombstone_window_stays_native`（窗口外仍为 Native）
- [x] 3.2 侧车格式版本从 1 提升到 2，使旧缓存按版本不识别处理并重建；验证：`sidecar` 既有版本拒绝用例全过，新增 `old_format_version_entry_rejected` 断言版本 1 的中性头部不被识别
- [x] 3.3 更新采集路径断言：Tombstone 块定稿后仅头行携带摘要；验证：新增 `capture_tombstone_block_single_summary`（停止后 signal 行无摘要、头行类别为 3）
- [x] 3.4 更新样本预期：`crash_sample` 的 Tombstone 块由 2 条改 1 条（行号与字典断言同步），`sample_gen` 的 Tombstone 块预期事件数与注释由 2 改 1；验证：`crash_sample_rows_and_dictionaries`、`generated_sample_chunk_boundaries` 全过，断言中不再出现「独立 signal 行 / Tombstone 2 条」
- [x] 3.5 更新解析层对齐用例：文件源整份解析下 Tombstone 块只产生一条崩溃事件；验证：`parse` 中新增 `crash_attribution_tombstone_single_entry`，与分块结果一致

## 4. 全量验证与交付

- [x] 4.1 在 worktree 内跑 `cargo test --workspace -- --test-threads=1`（串行口径）与格式检查。结果：Rust **799/799** 通过（core 753 + cabi 46，2 ignored），相对基线 789 无失败。`cargo fmt --check` 在基线即失败（存量 cabi 与 `SIGNALS` 等未按 rustfmt 格式化，与本次改动无关），未做全仓格式化，新增代码手工保持 rustfmt 风格
- [x] 4.2 更新 `docs/TESTING.md`：Rust UT 789 → 799 与本次变更摘要已写入，数字与实测一致
- [x] 4.3 按 CI 口径验证：Rust **799/799**（串行）、C# `run-tests-en-us.sh` **932/932**、Next.Tests **410/410**、MCP **184/184**（引擎 e2e 指向本 worktree 的 debug dll），全部无失败
- [x] 4.4 检查对外描述面：检索确认「Tombstone 块产出 2 个事件」「独立 signal 行」「与 C# `CrashExtractor` 对齐」「窗口内先见头」均无残留；README 与 MCP 崩溃类别描述不涉及归属语义，无需改动
- [x] 4.5 将 `wt/logcore-crash-attribution` 合入目标分支 `master`；验证：`git merge wt/logcore-crash-attribution` 成功，master 上测试全绿，归档前置条件满足

## Workflow follow-up

- **归档顺序**：先归档纯规范 change `logcore-crash-kind-inheritance`，再归档本 change；本 change 的 MODIFIED 块已并入其新增句与场景。禁止两者并行归档。
- 验收通过且 tasks 全部关闭后，按用户明确指示执行 `openspec archive logcore-crash-attribution`，并同批清除该 change 的 worktree。
- 归档时同批将本次关联的探索笔记（如 `openspec/notes/2026-12-05-OPEN-ISSUES-OWNERSHIP.md`、`2026-12-05-RUST-CORE-DIRECTIONS.md`）移入 `openspec/notes/archive/`。
