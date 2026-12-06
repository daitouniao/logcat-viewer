# Tasks

## 1. 实施准备

- [x] 1.1 在 change 专属 worktree 中实施：分支 `wt/page-batch-read-and-row-guard`，路径以 `git worktree list` 定位（本机路径不入库）；记录标识后开始编码

## 2. 取页批量读（R13）

- [x] 2.1 在 `crates/core/src/page.rs` 抽出「升序文档行号 + 定位闭包 → 按序归一文本」的私有读取内核：按连续文档行号分段，每段一次定位读，再按相对偏移切片；文件源 `read_page_bytes` 接入，验证用例 `page_batch_read_contiguous_matches_expected`、`page_batch_read_sparse_runs_match_expected`
- [x] 2.2 采集态 `read_page_bytes_live` 与采集查询结果集 `read_page_bytes_live_doc_rows` 接入同一内核；验证用例 `page_batch_read_live_matches_expected`、`page_batch_read_live_doc_rows_matches_expected`
- [x] 2.3 运行 `cargo test -p logcore_core`，确认分页、查询、采集相关测试无新增失败

## 3. 行数上限守卫（R17）

- [x] 3.1 在 `crates/core/src/source.rs` 增加本代行数上限常量（取 `i32::MAX`）与私有校核函数；为 `Shared` 增加仅测试可见的每句柄行数上限覆盖（默认 `i32::MAX`，setter 模式与 `slow_parse` / `panic_in_loader` 一致）；验证用例 `row_limit_guard_override_is_scoped`
- [x] 3.2 把 `store_result` 改为可失败：写入行数、描述与 `Payload` 前校核，超限返回既有 `FAILED`；三个调用点 `load_local` / `load_proxy` / `load_decode` 以 `?` 传播；验证用例 `row_limit_guard_rejects_oversized_payload`
- [x] 3.3 在 `promote()` 内、`indexer.into_payload()` 之前校核行数：超限时置失败态、发布失败事件、清理采集资源并返回 `FAILED`，不转 `Loaded`、不写 payload；验证用例 `row_limit_guard_promote_rejects_oversized_capture`
- [x] 3.4 验证超限装载的失败语义：句柄进入失败态、发布失败事件、行数不呈现截断值、页读取不返回行；验证用例 `row_limit_guard_fails_without_truncated_rows`
- [x] 3.5 把页装配处的防御性 `debug_assert` 收紧为 `i32::MAX`，确认正常规模页读取路径不受守卫影响；验证用例 `row_limit_guard_allows_normal_payload`

## 4. 集成验证与合入

- [x] 4.1 运行 Rust core 与 cabi 全量测试（`cargo test -p logcore_core -p logcore`），确认相对基线无新增失败，并记录口径数字
- [x] 4.2 按实际用例数更新 `docs/TESTING.md`（Rust UT 记入日期备注；§0 的 932 为 dotnet 口径，不随本 change 变化）
- [x] 4.3 将 `wt/page-batch-read-and-row-guard` 合入目标分支 `master`，确认合入后工作树干净

## Workflow follow-up

- 验收通过且用户明确指示后归档该 change；归档时同步清除本 change 的 worktree。
