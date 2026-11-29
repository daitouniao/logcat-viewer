# Tasks

## 1. 环境与依赖

- [x] 1.1 记录本次 apply 的 worktree 标识：分支 `wt/rust-core-encoding-normalize`，路径以 `git worktree list` 定位；后续所有任务在该 worktree 内实施。验证：`git worktree list` 可见该分支目录。
- [x] 1.2 在 `crates/core/Cargo.toml` 新增 `encoding_rs` 依赖并 `cargo build` 通过。验证：`cargo build` 无警告新增、依赖解析成功。

## 2. 编码判定

- [x] 2.1 新增编码判定原语（判定输入为固定 64 KiB 头部窗口样本；嗅探窗口足够大时复用其前缀，否则补读），按 design D2 实现：UTF-8 严格可解（末尾截断前缀不算错）→ `Utf8`；否则 GBK 解码后中日韩统一表意文字（含扩展 A）与中文标点/全角字符数严格大于替换字符数 → `Gbk`，窗口末尾残留单个前导字节产生的替换字符不计入；其余含空窗口 → `Utf8`。先写必失败用例再实现：`utf8_chinese_judged_utf8`、`gbk_chinese_judged_gbk`、`gbk_extended_a_judged_gbk`、`ascii_judged_utf8`、`empty_judged_utf8`、`invalid_without_cjk_judged_utf8`、`window_tail_truncated_multibyte_ok`、`window_tail_partial_leading_byte_ignored`；GBK 样本用固定字节字面量并在断言中写死 UTF-8 期望，不用编码器生成样本（避免同库自证）。验证：`cargo test -p logcore_core encoding` 全绿。
- [x] 2.2 把判定接入获取链：直读源在 plan 用嗅探窗口判定、代理暂存源在暂存完成建文档前判定；plan 窗口不可读时装载开始重读一次（仍不可读按 `Utf8`）；身份复核发现文件已变时编码随身份更新一次；判定结果先于缓存键派生；描述符编码轴下发 `Utf8`/`Gbk`，采集源恒 `Utf8`。用例：`descriptor_encoding_gbk_for_gbk_file`、`descriptor_encoding_utf8_for_utf8_file`、`descriptor_encoding_updates_once_when_file_changed`、`spool_gbk_detected_after_spool`、`capture_encoding_is_always_utf8`、`encoding_recheck_when_plan_window_unreadable`。验证：`cargo test -p logcore_core descriptor` 与相关 source 用例全绿。

## 3. 索引与页归一

- [x] 3.1 实现统一「按源编码取行文本」原语（`Utf8` 零拷贝借用、`Gbk` 解码为 owned UTF-8），索引路径经它取文本：列解析、tag 字典、消息起始偏移、崩溃扫描均以归一文本为坐标，文件字节偏移不变。用例：`gbk_tag_decoded_to_utf8`、`gbk_moff_points_to_message_in_normalized_text`、`gbk_crash_scan_uses_normalized_text`、`gbk_file_row_count_and_columns`（IT）、既有 `index_*`/`parse_*` 全数不回归。验证：`cargo test -p logcore_core parse`、`cargo test -p logcore_core segment` 全绿。
- [x] 3.2 页装配经同一原语取原文：`Gbk` 源页文本为归一 UTF-8、时间区间与消息起始偏移在归一文本上计算；`Utf8` 源页原文保持源字节。用例：`page_text_gbk_transcoded`、`page_moff_in_normalized_text`、`page_utf8_raw_bytes_preserved`（既有 `page_rows_for_result_uses_doc_row_for_text` 不回归）。验证：`cargo test -p logcore_core page` 全绿。

## 4. 匹配与导出

- [x] 4.1 过滤扫描经同一原语取正文：`Gbk` 源先解码再匹配（子串与正则），`Utf8` 源保持现有 ASCII 快速路径与 lossy 口径。用例：`filter_substring_chinese_hits_gbk`、`filter_regex_chinese_hits_gbk`、`filter_utf8_invalid_bytes_unchanged`；既有 `filter_msg_lossy_invalid_utf8`、正则/子串全量不回归。验证：`cargo test -p logcore_core filter` 全绿。
- [x] 4.2 导出经同一原语取记录原文：`Gbk` 源写出归一 UTF-8 文本，`Utf8` 源写源字节区间；分块读盘与警示阈值口径不变。用例：`export_gbk_rows_written_as_utf8`、`export_matches_page_text_bytes`（与分页原文逐字节一致）。验证：`cargo test -p logcore_core export` 全绿。

## 5. 缓存键

- [x] 5.1 缓存名派生加入编码判别：`Utf8` 判别为空串（键与变更前逐字节一致），`Gbk` 把判别盐并入哈希输入；标记文件键不变。用例：`cache_name_utf8_matches_legacy`（钉死固定期望名）、`cache_name_gbk_differs`、`marks_name_ignores_encoding`。验证：`cargo test -p logcore_core sidecar` 全绿。
- [x] 5.2 缓存读写路径带上编码：`Gbk` 源首次装载写新键、二次打开命中（`loadMode=OneShot`），不命中 `Utf8` 旧条目；升级前 `Utf8` 条目仍命中。用例：`gbk_cached_open_hits_second_time`、`gbk_does_not_hit_utf8_cache_key`、`utf8_legacy_cache_entry_still_hits`。验证：对应 IT 全绿。

## 6. 收口

- [x] 6.1 串行全量 `cargo test --workspace -- --test-threads=1` 全绿，`cargo llvm-cov` 跑出覆盖率；同批更新 `docs/TESTING.md` 的 Rust 用例数与覆盖率，以及两份 README 的测试数字与徽章（与 `docs/TESTING.md` 联动）。验证：命令全绿、文档数字与实际一致。
- [x] 6.2 宿主回归：`cargo build` 产出 dll 后跑 `dotnet test` 全量（C# / Next）与 `mcp` 的 Node 测试，确认相对基线无新增失败（`Utf8` 源行为不变）；并用 MCP 打开一份 GBK 日志目视确认返回文本可读（工具描述文案不要求本批更新）。验证：三个测试面全绿并记录口径数字，MCP 返回文本正常。
- [x] 6.3 `openspec validate --strict` 通过。验证：0 告警。
- [x] 6.4 将 `wt/rust-core-encoding-normalize` 合入 `master`（`git merge`，需当轮授权），合入后在主工作树复跑 6.1 与 6.2 确认结果一致。验证：合并后主工作树全绿、`git log` 可见合并提交。

## Workflow follow-up

- MCP 侧按 `mcp/log-access` 契约更新工具描述中「仅支持 UTF-8」的文案（本批不改其代码，随其自身迭代跟进）。
- 用户验收通过并明确指示后归档 change（`openspec archive`），同批清除 worktree 与分支。
