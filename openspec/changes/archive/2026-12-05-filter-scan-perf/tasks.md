# Tasks

## 1. 实施环境与依赖

- [x] 1.1 在独立 worktree 中实施：分支 `wt/filter-scan-perf`，路径以 `git worktree list` 定位（禁写本机绝对路径）；验证 `git worktree list` 能查到该分支已挂载。
- [x] 1.2 在 `crates/core/Cargo.toml` 显式声明 `aho-corasick = "1"`；验证 `cargo build -p logcore_core` 通过，且 `Cargo.lock` 中该 crate 仍为既有版本、无新增下载。

## 2. 正文匹配器替换

- [x] 2.1 在 `CompiledMsg` 构建期生成自动机：区分大小写用原始关键词 + `ascii_case_insensitive(false)`，忽略大小写用已折叠关键词 + `ascii_case_insensitive(true)`；空词不进入自动机，重复/折叠等价关键词按「pattern id → needle 下标集合」映射计数；保留 `always_true`、空词过滤与 `exclude` 收口；验证 `filter_msg_case_sensitive`、`filter_msg_empty_needle_or_hits_all`、`filter_msg_and_all_empty_hits_all` 通过。
- [x] 2.2 实现 `Or`（`is_match` 提前退出）与 `And`（重叠匹配计数、全中即停）两条匹配入口，单关键词走 `is_match`；验证 `filter_msg_or`、`filter_msg_and`、新增 `filter_msg_and_overlapping_needles`（正文 `aaa`、关键词 `aa` 与 `a` 同时命中）、新增 `filter_msg_and_duplicate_needles`（重复关键词与忽略大小写后折叠相同的 `A` / `a` 均按 needle 集合计数）通过。
- [x] 2.3 非 ASCII 正文改为每行折叠一次并复用扫描上下文缓冲，ASCII 正文直接扫描；验证 `filter_msg_case_insensitive_ascii`、`filter_msg_non_ascii_fold`、`filter_msg_eszett_equivalent`、`filter_msg_kelvin_sign_folds_to_ascii`、`filter_msg_turkish_dotless_i_not_equal`、`filter_msg_accent_not_equal`、`filter_msg_lossy_invalid_utf8`、`filter_substring_chinese_hits_gbk`、`filter_regex_chinese_hits_gbk` 通过。
- [x] 2.4 保留旧滑窗匹配器作为自动机构建失败的回退路径（`contains_bytes` 继续供正则字面量短路使用），确保正则字面量短路路径行为不变；验证 `regex_pure_literal_short_circuit_hits`、`regex_escaped_dot_equals_substring_result`、`regex_all_literal_batch_equals_substring_mode` 与 `filter_msg_scope_ignores_header` 通过。
- [x] 2.5 提供仅测试可见的「强制回退」开关；新增 `filter_msg_automaton_fallback_matches`，验证回退路径与自动机路径在同一文档与条件下结果集完全相同。

## 3. 文件源扫描并行化

- [x] 3.1 实现按行区间分块的扫描调度：`C = min(available_parallelism, 16, row_count)`，每块自建 `ChunkReader`、`ReadStats` 与折叠缓冲，`std::thread::scope` 借用共享只读数据；仅当正文条件存在且非恒真、`row_count >= PARALLEL_MIN_ROWS`（默认 4096）时并行，否则或无正文条件或 `C <= 1` 时走原单线程循环；验证 `filter_chunk_size_does_not_change_result`、`filter_text_spans_chunk_boundary`、`filter_text_sparse_candidates_skip_gaps` 通过。
- [x] 3.2 结果按块索引顺序合并，读取错误取块序第一个且不产出部分结果；验证 `filter_result_rows_ascending_unique`、`filter_text_truncated_returns_io_error`、`filter_text_error_carries_path_and_os_error` 通过，并新增 `filter_parallel_error_is_deterministic`（强制并行下多次执行返回同一错误、无部分结果）。
- [x] 3.3 新增仅测试可见的线程数 / 块长 / 强制并行注入入口（指定线程数时绕过阈值）；验证新增 `filter_parallel_matches_serial`（同一文档与条件在 1/2/3/16 线程、1 字节 / 默认块长下结果集完全相同）。

## 4. 采集快照扫描并行化

- [x] 4.1 让 `scan_live_from` 复用同一分块执行体与并行门控，按段起始行定位块内首行并保留 `from_row` 语义；验证 `live_filter_matches_file_scan_categories`、`live_filter_matches_file_scan_case_exclude`、`live_filter_matches_file_scan_msg_regex` 通过。
- [x] 4.2 新增 `live_filter_parallel_matches_serial`（强制并行），验证采集快照在不同并行度下命中行集合与串行一致。

## 5. 验证与文档联动

- [x] 5.1 按 `docs/TESTING.md` §6 口径运行 Rust 全量测试：`cargo test --workspace -- --test-threads=1`；记录「串行口径 N 条 + 已知跳过类别（2 条 `#[ignore]`）」，验证相对 801/801 基线无新增失败。
- [x] 5.2 先 `cargo build --release`，再按探针口径复跑性能对拍：`.tmp-test/FilterPerfProbe/bin/Release/net10.0-windows/FilterPerfProbe.exe <样本> error 5 <release dll>`（样本 `m_test.log` 37 MB、`big_test.log` 1.1 GB，需本机提供）；验证 37 MB 低于 61 ms、1.1 GB 低于 1375 ms，并将数据记入评审说明。
- [x] 5.3 用例数变化后更新 `docs/TESTING.md` §6 的 Rust UT 数字与口径，并追加本次 change 的历史条目；README 的 932 为 C# 口径、与 Rust UT 互不相加，本 change 不改 README。

## 6. 合入

- [x] 6.1 将 `wt/filter-scan-perf` 合入目标分支 `master`（`git merge wt/filter-scan-perf`），验证 `git branch --contains` 能查到该提交且工作树干净。

## Workflow follow-up

- 验收通过后按用户指示归档本 change，归档时同批清除该 worktree。
- 若本次构建产物用于 MCP 部署，按既有惯例同步 `vendor/logcore.dll` 并注明来源 profile。
