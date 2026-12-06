# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施本 change：分支名 `wt/logcore-export-formats`，路径以 `git worktree list` 定位；确认主工作树干净、基线测试可跑。

## 2. core 导出选项与默认文本回归

- [x] 2.1 在导出模块引入导出选项（格式、列选择、gzip）并在受理线程完成校验：非法格式、未知/重复/空列选择、文本格式携带列选择、`gzip` 非布尔、请求 JSON 非法或含未知字段均返回参数错误并指明字段；验证单测 `export_invalid_format_rejected`、`export_columns_unknown_rejected`、`export_columns_rejected_for_text`、`export_invalid_gzip_type_rejected`、`export_invalid_request_rejected` 全过。
- [x] 2.2 保持默认文本输出与旧入口逐字节一致；验证单测 `export_default_text_unchanged`、`export_default_text_done_bytes_unchanged` 全过。

## 3. CSV 与 JSON 输出

- [x] 3.1 实现 CSV 写出：声明列表头、按结果集升序、RFC 4180 转义（含 CR/LF）、LF 行尾、UTF-8 无 BOM、空结果集仅表头；验证单测 `export_csv_header_and_rows`、`export_csv_escapes_delimiters_and_quotes`、`export_csv_empty_result_header_only` 全过。
- [x] 3.2 实现 JSON Lines 写出：每行一个对象、键顺序与列选择一致、数值列写数值、缺失值写 `null`、空结果集零字节；验证单测 `export_jsonl_objects_and_types`、`export_jsonl_key_order_matches_columns`、`export_json_empty_result_zero_bytes` 全过。
- [x] 3.3 结构化行值复用分页装配：复用导出既有分块读取与 `page_rows_for` 行装配，默认输出全部声明列、显式子集按选择顺序、消息列取完整正文；验证单测 `export_columns_default_all_declared_order`、`export_columns_subset_order`、`export_structured_columns_match_page_rows` 全过。
- [x] 3.4 未知元数据按缺失输出：进程号/线程号 `-1`、级别 `0`、无法识别的时间戳统一写 CSV 空字段 / JSON `null`；验证单测 `export_missing_metadata_as_null_or_empty` 通过。
- [x] 3.5 DLT 源结构化导出：11 列取值映射（`session`/`mcnt`/`noar` 数值，`ecu`/`apid`/`ctid`/`type`/`subtype` 字符串，缺失为 `null`/空字段），缺省输出全部声明列；验证单测 `export_dlt_columns_and_types`、`export_dlt_default_all_declared_columns` 全过。

## 4. gzip 压缩

- [x] 4.1 在写盘链路内加入 gzip 流：先完成压缩流再原子替换；完成事件与警示使用压缩后字节；验证单测 `export_gzip_roundtrip_matches_uncompressed`、`export_gzip_text_roundtrip`、`export_gzip_done_bytes_are_compressed`、`export_gzip_warning_uses_compressed_bytes` 全过。
- [x] 4.2 覆盖取消与失败口径：压缩导出取消或失败时目标与临时文件均不残留；验证单测 `export_gzip_cancel_leaves_no_file`、`export_gzip_failure_preserves_target` 全过。

## 5. C ABI 与能力标识

- [x] 5.1 新增 `logcore_query_export_with_options` 导出入口，请求 JSON 支持 `path` / `overwrite` / `format` / `columns` / `gzip`，缺省等价旧入口；验证 cabi 用例 `query_export_with_options_defaults_to_text` 通过。
- [x] 5.2 ABI 能力集增加 `exportFormats`（按字典序插在 `encodingOverride` 与 `queryAggregate` 之间），保持 ABI 兼容版本不变；更新既有 `abi_info_capabilities_match_expected` 并新增 `abi_info_reports_export_formats_capability`，两者全过。

## 6. 验证与文档

- [x] 6.1 运行 Rust core 与 cabi 全量测试，记录通过数与已知跳过；受影响类全过且无新增失败。
- [x] 6.2 按实际用例数更新 `docs/TESTING.md` 计数；核查既有导出发起 ABI 与默认文本输出描述未发生漂移（本次预期不变），并核查 README 导出说明与 `logcore/abi-introspection` delta 一致。

## 7. 引擎同步与冒烟

- [x] 7.1 从 wt 构建 Rust 引擎产物，同步 `logcore.dll` 到部署目标 `vendor/`（注明来源 profile），不修改部署目标的 MCP `dist`。
- [x] 7.2 冒烟验证：ABI 能力集含 `exportFormats` 且既有能力标识未丢失；旧导出入口仍按文本格式完成；新入口以 CSV + gzip 导出后解压内容正确；记录同步文件清单与冒烟结果。

## 8. 合入

- [x] 8.1 将 `wt/logcore-export-formats` 合入目标分支 `master`（`git merge`），确认合入后全量测试仍全绿；归档前本任务须勾选关闭。

## Workflow follow-up

- 验收通过后按仓库流程归档本 change，并同批归档关联探索笔记。
- 归档时确认 tasks 全部关闭、wt 已合入 `master`，再清除对应 worktree。
- MCP `export` 参数接入与 next 导出 UI 格式选择属 R6 的消费方部分，需另立 change（本 change 只交付 core 契约）；建议在 core 契约合入后按 MCP → next 的顺序立项，立项前不阻塞本 change 归档。
