# Tasks

## 1. 基线与探针

- [x] 1.1 apply 使用独立 worktree：分支 `wt/rust-core-streaming-load`，路径以 `git worktree list` 定位；在主工作树保持干净的前提下开始后续任务
- [x] 1.2 现状基线：在 `.tmp-test` 下搭一次性探针（不入库），把测试支持的 `sample_gen` 40 MiB 确定性产物顺序拼接成 ≥500 MiB 样本（不入库）；对现状装载测 3 次取中位，记录进程峰值工作集（`PeakWorkingSet64`）与总耗时；另对现有 SMB 共享大文件做一次装载，记录进度推进与总耗时。结果只作记录（无自动化断言）

## 2. 单行喂入抽取

- [x] 2.1 把按行处理（BOM、行尾 `\r`、绝对字节偏移）从 `feed_range` 抽成 `segment.rs` 内的独立单行函数，整份路径与后续流式切行器共用；验证：`cargo test -p logcore_core segment`（`chunked_bom_stripped_on_first_line`、`chunk_boundary_alignment` 全绿）
- [x] 2.2 为切行器补充不接文件的单元用例：`stream_feeder_handles_line_split_across_chunks`、`stream_feeder_crlf_split_across_chunks`（`\r` 在块末、`\n` 在下一块）、`stream_feeder_bom_only_first_line`、`stream_feeder_bom_split_across_two_byte_chunks`、`stream_feeder_trailing_line_without_newline`，全绿

## 3. 流式读取内核

- [x] 3.1 实现「按块定位读 + 切行 + 喂段装配器」的流式装载函数（文件、读取上限、块参数、进度、取消、暂停、每块发布回调；`read_exact_at` 定位读、单缓冲复用、首块读取长度取 `max(首块大小, 3)`）；验证：新增 `stream_load_matches_whole_across_chunk_sizes`（块长 7/5、4096/4096、默认常量三组均与整份逐位一致）、`stream_load_stops_at_expected_size`（文件大于上限时只读上限内）、`stream_load_short_at_eof_is_error`（文件小于上限时返回读取错误）、`stream_load_empty_file_loads_zero_rows`（上限为 0 时成功且 0 行）
- [x] 3.2 本地直读装载切到流式函数并删除 `read_all_handle`；`parse_source` 返回的文档大小改为实际读取字节数；验证：`cargo test -p logcore_core source_tests` 的 `chunked_equals_whole`、`page_after_progressive_load_matches`、`page_spans_chunk_boundary`、`generated_sample_chunk_boundaries` 全绿
- [x] 3.3 代理暂存装载切到同一流式函数（读取上限 = 暂存完成后文件的 `metadata` 大小）；验证：现有代理用例 `sidecar_only_local_direct`、`plan_auto_falls_back_to_proxy_on_open_error`、`proxy_survives_until_last_user_close` 全绿，且装载结果与该文件直读一致

## 4. 进度、取消与读错误

- [x] 4.1 进度用例：`progress_advances_while_reading`（测试暂停钩子 + 多块样本，轮询进度在多个块后均大于零且单调不减，总量恒为装载开始时的大小；单次增量未满 1 MiB 不推进的节流口径不变）
- [x] 4.2 取消与关闭用例：新增 `cancel_during_stream_read_closes_without_terminal_event`（装载中取消 → 已关闭、无终态事件），并确认既有 `state_cancel_during_commit_closes_handle`、`commit_cancellation_releases_resources` 全绿
- [x] 4.3 读错误用例：`load_fails_when_source_shrinks_during_stream`（装载中源文件被截断 → 读取错误事件、失败态、无完成事件，错误文本与现状一致）

## 5. 收口与验证

- [x] 5.1 Rust 全量串行验证：`cargo test --workspace -- --test-threads=1`，如实报告 core / cabi 条数，相对基线无新增失败
- [x] 5.2 C# 全量验证：先 `cargo build` 生成 `logcore.dll`，再跑 `dotnet test` 与 `bash scripts/run-tests-en-us.sh`，931 基线无新增失败
- [x] 5.3 峰值复测：同样本、同探针口径（进程峰值工作集）再测 3 次取中位，记录改动前后峰值与耗时，数字写在本条勾选备注里；另对同一份 SMB 大文件复测一次总耗时。峰值应显著低于基线（记录数字，不设硬阈值）。备注（2026-11-29，同机会话内重测）：本地 520 MiB 样本——改前 7614/8075/7801 ms、峰值 1138.8 MB（中位）；改后 7323/7540/6443 ms、峰值 651.0 MB（中位，−42.9%），行数均 10,658,791。SMB 184.5 MB——改前 21053 ms / 359.3 MB；改后 16496 ms / 183.1 MB（−49.1%），行数均 3,063,982。
- [x] 5.4 用例数变化时同批更新 `docs/TESTING.md` 的 Rust UT 条数与 §6 覆盖率数字（`cargo llvm-cov -- --test-threads=1` 重采；README 徽章或版本数字如包含对应数字则联动）
- [x] 5.5 按 tasks 组切提交（单行抽取 / 流式内核与路径切换 / 进度取消错误用例 / 收口文档），每组结束测试全绿；每次 commit 需当轮授权，不 push
- [x] 5.6 将 `wt/rust-core-streaming-load` 合入目标分支 `master`，确认 tasks 全部关闭

## Workflow follow-up

- 用户验收通过后，按用户明确指示归档本 change，并同批清除对应 worktree。
