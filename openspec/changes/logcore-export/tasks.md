# Tasks

## 1. 准备与基线

- [x] 1.1 在独立 worktree 中实施：分支 `wt/logcore-export`，路径以 `git worktree list` 定位（`git worktree add` 需当轮授权，不写本机绝对路径）；确认 worktree 内 `cargo build`、`cargo test --workspace -- --test-threads=1`、`dotnet test logcat-next/Next.Tests/Next.Tests.csproj`、`dotnet test tests/logcat.Tests/logcat.Tests.csproj` 基线全绿，条数与 `docs/TESTING.md` 现有记录一致。

## 2. core 导出作业

- [x] 2.1 查询句柄的结果集改为 `Arc` 持有（内部字段改动，取页签名仍取引用），行为不变；既有查询与取页用例（`query_*`、`query_page_*`、`cabi_query_*`）全过。
- [x] 2.2 新增导出模块与作业骨架：受理返回作业句柄、工作线程、取消位、事件队列、终态唯一；UT `export_empty_result_creates_empty_file`、`export_writes_rows_in_order`、`export_content_matches_page_text`、`export_keeps_continuation_newlines`、`export_repeated_identical_bytes` 通过。
- [x] 2.3 受理校验：空/相对路径、父目录不存在、目标已存在但不是普通文件（目录/符号链接等）、目标已存在且未声明覆盖、目标与源为同一文件（含硬链接判定）均拒绝且不产生作业；UT `export_rejects_relative_path`、`export_rejects_missing_parent_dir`、`export_rejects_non_regular_target`、`export_rejects_existing_without_overwrite`、`export_overwrites_when_allowed`、`export_rejects_target_same_as_source` 通过。
- [x] 2.4 原子写盘：同目录临时文件、收尾同步、改名前复查未覆盖、失败与取消清理临时文件；UT `export_write_failure_no_partial_target`、`export_cancel_no_target_and_no_temp`、`export_overwrite_failure_keeps_original` 通过。
- [x] 2.5 快照与生命周期：源关闭后仍可发起导出；发起后关闭源/查询句柄、变更标记均不影响导出；写完后的取消不改变完成终态；UT `export_allows_begin_after_source_close`、`export_survives_source_close`、`export_snapshot_ignores_later_marks`、`export_cancel_after_done_is_noop` 通过。
- [x] 2.6 事件面：专用事件类型（不改装载 `Event`）；首条进度、节流进度、跨阈值警示一次且明细在 `params`、完成事件的行数与字节数（字节数等于目标文件最终长度）、终态事件为最后一条且其后无事件、运行期读失败与内部异常均进入错误终态；UT `export_progress_and_done_events`、`export_warning_emitted_once`（注入小阈值）、`export_terminal_is_last_event`、`export_read_failure_reports_io_error`、`export_worker_panic_reports_internal`（测试注入 panic）、`export_cancel_midway_reports_cancelled` 通过。
- [x] 2.7 并发与隔离：同查询并发两个导出、导出期间分页与标记可用；UT `export_two_concurrent_independent`、`export_does_not_block_paging_or_marks` 通过。

## 3. cabi 导出

- [x] 3.1 新增四个导出（发起、轮询事件、取消、释放），统一 `guard`、失败路径先清空输出、字符串所有权沿用既有释放入口；UT `cabi_query_export_roundtrip`、`cabi_export_poll_events_schema`、`cabi_export_cancel_roundtrip`、`cabi_export_begin_clears_out_on_error`、`cabi_export_free_null_safe` 通过。
- [x] 3.2 释放语义按设计实现：先置取消并等待工作线程结束再销毁；UT `cabi_export_free_waits_cancel` 以「大结果集导出中立即释放，返回后目标不存在、目标目录无临时文件」断言释放后的可观察状态。等待本身（销毁前 `join`）由该用例配合代码审查确认，不做耗时断言。

## 4. C# 绑定与集成测试（Avalonia 新壳 Interop）

- [x] 4.1 导出表增加四个委托并新增作业包装（轮询事件、取消、释放、终态读取），查询包装增加发起导出入口；`LogcoreBindingTests` 既有缺符号报错用例仍通过，新导出可被解析。
- [x] 4.2 绑定层集成测试（真实 dll，`[Collection("Logcore")]`）：`Export_writes_filtered_rows`、`Export_events_end_with_done`、`Export_cancel_leaves_no_file`、`Export_rejects_existing_target`、`Export_overwrites_when_allowed`、`Export_survives_source_close` 通过。

## 5. 文档与全量验证

- [x] 5.1 跑 `cargo llvm-cov -- --test-threads=1` 与两套 .NET 测试，按实测同批更新 `docs/TESTING.md`（Rust core / cabi 分列条数与覆盖、C# 用例数）与 README 中的测试数字与徽章（如有）。
- [x] 5.2 全量验证：`cargo build`、`cargo test --workspace -- --test-threads=1`、`bash scripts/run-tests-en-us.sh`、`dotnet test logcat-next/Next.Tests/Next.Tests.csproj`、`dotnet test tests/logcat.Tests/logcat.Tests.csproj` 全绿且无新增失败，记录条数。
- [x] 5.3 `openspec validate logcore-export --strict` 通过；回读四件产物与实现，列出需求 → 用例覆盖对照。

## 6. 合入

- [ ] 6.1 将 `wt/logcore-export` 合入 `master`（`git merge`），合入后在主工作树重跑 5.2 的全部命令并确认结果一致。

## Workflow follow-up

- 用户验收通过后，按归档规范归档 `logcore-export`，并同批清除该 worktree。
- 本 change 不新增探索笔记；`openspec/notes/FILTER-PREFILTER-AND-RUST.md` 为常驻参考，不随本 change 归档。
