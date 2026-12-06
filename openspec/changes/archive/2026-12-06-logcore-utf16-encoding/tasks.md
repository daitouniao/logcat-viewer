# Tasks

## 1. 准备

- [x] 1.1 在 change 专属 worktree 中实施：分支 `wt/logcore-utf16-encoding`，路径以 `git worktree list` 定位；确认 `cargo test -p logcore_core -p logcore` 基线可跑通。

## 2. 编码轴与判定（crates/core/src/encoding.rs）

- [x] 2.1 扩展 `Encoding` 为 `Utf8` / `Gbk` / `Utf16Le` / `Utf16Be`，补线格式字符串；测试 `encoding_wire_values_utf16` 断言四个取值。
- [x] 2.2 在窗口判定中加入 BOM 与无 BOM 零字节排布识别，并置于 UTF-8 判定之前；测试 `utf16le_bom_judged_utf16le`、`utf16be_bom_judged_utf16be`、`bomless_utf16le_zero_pattern_judged_utf16le`。
- [x] 2.3 处理窗口边界截断：窗口尾部丢弃最多 2 字节后重试，避免代理对被截断造成假阴性；测试 `utf16_window_tail_truncated_surrogate_ok`。
- [x] 2.4 对齐判定窗口起点：起点为奇数时先对齐到偶数再分析，尾部不足一个代码单元的字节按截断容忍；测试 `utf16_window_start_odd_aligned`。
- [x] 2.5 多窗口聚合按「任一 UTF-16 票取该方向、方向冲突以头部窗口为准、任一 `Gbk` 票仍判 `Gbk`」实现；测试 `utf16_window_direction_conflict_head_wins` 与既有 `late_gbk_tail_judged_gbk` 保持通过。
- [x] 2.6 把 `probe_threshold` 传入 `encoding_from_window` / `detect_file_encoding` / `judge`，宽字符可读性使用该阈值；测试 `utf16_low_control_ratio_required`（控制字符超阈值的伪宽字符不判 UTF-16）。
- [x] 2.7 识别 UTF-32LE/BE BOM 并拒绝落入 UTF-16 分支；测试 `utf32_bom_not_utf16`。

## 3. 文本嗅探（crates/core/src/probe.rs）

- [x] 3.1 移除「宽字符特征即非文本」，改为 BOM 即文本、无 BOM 时零字节排布 + 可解码性（无未配对代理、控制字符占比不超阈值）判文本；测试 `probe_utf16_bom_is_text`、`probe_bomless_utf16_is_text`。
- [x] 3.2 保持伪宽字符二进制拒收：`probe_utf16_unpaired_surrogate_is_binary` 与既有 `probe_control_char_whitelist`、`probe_strictly_greater_than_threshold` 通过；`probe_utf8_chinese_still_text` 断言普通 UTF-8 中文不受影响。
- [x] 3.3 删除或改造既有 `probe_utf16_is_binary`，使测试意图与新口径一致，确认无残留矛盾断言。
- [x] 3.4 UTF-32 BOM 判非文本；测试 `probe_utf32_bom_is_binary`。

## 4. 编码感知行切分（crates/core/src/segment.rs）

- [x] 4.1 `LineFeeder` 接收 `Encoding`，UTF-16 时按偶数文件偏移扫 `U+000A` / `U+000D`，行切片保持偶数长度与偶数起点；测试 `utf16le_line_split_keeps_code_units`、`utf16be_line_split_keeps_code_units`。
- [x] 4.2 `feed_line` 的 CR 剥离按编码分支（UTF-8/GBK 单字节、UTF-16 双字节）；测试 `utf16_crlf_stripped_per_encoding`、`utf16_page_text_has_no_trailing_cr`。
- [x] 4.3 首行 BOM 剥离按编码分支：UTF-16 剥 2 字节并把偏移前移 2；测试 `utf16_bom_stripped_offset_shift` 与 `utf16_inner_bom_preserved`（行首合法 `U+FEFF` 不被误删）。
- [x] 4.4 块边界只剩半个代码单元时残行跨块保留，`finish` 对末尾不完整单元按替换字符降级；测试 `stream_load_utf16_matches_whole_across_chunk_sizes`、`utf16_odd_tail_replaced`。
- [x] 4.5 确认 `parse_chunked` / `parse_bytes` 的 UTF-8 路径行为不变，既有分段测试保持通过。

## 5. 请求选项与 ABI 描述

- [x] 5.1 `options.encoding` 接受 `Utf16Le` / `Utf16Be`，非法值仍按 `options.encoding` 字段路径报参数错误；测试 `request_encoding_override_accepts_utf16` 与既有 `request_encoding_override_invalid_rejected_with_field`。
- [x] 5.2 确认描述符 `encoding` 透传四个取值、`encodingOverride` 能力标识不新增；测试 `descriptor_encoding_utf16le_for_bom_file` 与既有 `abi_info_capabilities_match_expected`。

## 6. 归一链路（crates/core/src/encoding.rs 与消费方）

- [x] 6.1 `decode` / `normalize` 对 UTF-16 使用显式方向解码器且不做 BOM 嗅探切换，未配对代理归一为替换字符；测试 `utf16_line_normalizes_to_utf8`、`utf16_bom_removed_at_first_line`、`utf16_unpaired_surrogate_replaced`。
- [x] 6.2 集成验证行文本、相邻行边界、消息起始偏移、过滤与导出使用同一归一结果；测试 `utf16_source_lines_readable_in_page`、`utf16_adjacent_lines_do_not_bleed`、`utf16_source_chinese_substr_matches`、`utf16_export_equals_page`。
- [x] 6.3 确认采集源与本地解码源仍恒为 `Utf8`，既有 `capture` / `dlt` 相关测试保持通过。

## 7. 侧车键与标记复验（crates/core/src/sidecar.rs、marks_persist.rs）

- [x] 7.1 编码盐扩展为 `Utf8` 空串、`Gbk` `|gbk`、`Utf16Le` `|utf16le`、`Utf16Be` `|utf16be`；测试 `sidecar_key_utf16_distinct_from_utf8`、`sidecar_key_utf16_directions_distinct`，向 `sidecar_keys.json` 增补 UTF-16 两个向量并断言，既有向量保持逐字节不变。
- [x] 7.2 标记文件键保持不含编码；测试 `marks_name_ignores_encoding` 继续通过。
- [x] 7.3 校验标记恢复按源文件字节坐标复验：`marks_restore_after_encoding_axis_change_same_bytes`（同一字节、编码轴变化，坐标一致恢复、不一致单条丢弃、不报错）、`marks_utf16_write_and_restore`（写入后同路径重载恢复）、`marks_not_restored_after_reencode`（重编码身份变化不恢复且不报错）。

## 8. 描述面与文档

- [x] 8.1 核查 MCP `list` 工具描述/标题、`encoding` 参数描述与 README 编码表述：本期不改 `mcp/` 与 README，记录「MCP 描述中编码取值仅列 `Utf8`/`Gbk`，需后续独立 change 同步」的结论到 tasks 汇报；确认无既有描述断言因本次改动失败。
- [x] 8.2 更新 `docs/TESTING.md`：按实际新增用例数更新 Rust 测试数字（§3.4 的更新时机），写明本次新增覆盖范围。

## 9. 集成与交付

- [x] 9.1 全量测试：`cargo test -p logcore_core -p logcore`，确认相对基线无新增失败，并如实报告通过数。
- [x] 9.2 构建 release 版 `logcore.dll`，同步到 MCP 部署目标的 `vendor/logcore.dll`（部署路径见项目 AGENTS §2.7，产物写入前先备份），用 UTF-16 夹具冒烟：`list` 元信息编码标识为 `Utf16Le`/`Utf16Be` 且正文可读、行边界正确。
- [x] 9.3 将 `wt/logcore-utf16-encoding` 合入目标分支 `master`；确认 `git merge` 成功且工作树干净。

## Workflow follow-up

- 用户明确指示归档后，执行 `openspec archive logcore-utf16-encoding`，并同批清除该 change 的 worktree。
