# Tasks

## 1. Worktree 准备

- [x] 1.1 记录本次 apply 的 worktree 标识：分支 `wt/dlt-decode-diagnostics`，路径以 `git worktree list` 定位（apply 开始时经当轮授权创建于仓库同级 logcat-wt/<标识> 目录）。验证：`git worktree list` 可见且主工作树保持干净。

## 2. 解码器诊断事件产出（crates/core）

- [x] 2.1 `parse_verbose_params` 失败原因具化：`Option<()>` 改携带原因的内部枚举（无类型位 / TYLE 非法 / 参数数据不足 / 附加字段不足 / Noar 超出，含控制消息与 non-verbose 长度不足），`decode_record` 出口映射聚合归属（corrupt/truncated），不改既有解码成功路径。验证单测（tests.rs）：`verbose_param_type_miss_maps_to_skip`、`verbose_param_tyle_invalid_maps_to_skip`、`verbose_param_short_maps_to_skip`、`verbose_param_noar_overflow_maps_to_skip` 既有损坏语义不回归且新增原因可达。
- [x] 2.2 `DltDecoder` 感知源文件绝对偏移：`feed` 增加块基偏移参数，失败事件可给出记录起始绝对偏移；头部快照取自内存缓冲（存储头+标准头 20 字节，不足时按实际可得并标注截断），结构字段（声明长度、htyp、ECU、消息计数）从快照解析、不可读以占位表示。验证单测（tests.rs）：`diag_event_carries_absolute_offset`、`diag_event_header_snapshot_20_bytes`、`diag_event_snapshot_truncated_marks_short_record`。
- [x] 2.3 诊断事件结构落地：每失败跳过产出一条事件（offset / 细分原因码 / 结构字段 / 头快照），限流常量 `DETAIL_LIMIT = 100` 内全量细节、超限按细分码累加分桶计数并记各桶首次偏移，payload 默认不记。验证单测（tests.rs）：`diag_events_capped_at_detail_limit`、`diag_bucket_counts_match_total_skips`、`diag_bucket_first_offset_recorded`、`diag_event_no_payload_by_default`。
- [x] 2.4 线格式码 `DLT_SKIP_*` 家族常量落地（design D3 十一码清单）并验证聚合口径两码计数语义不变。验证单测（tests.rs）：`skip_codes_wire_format_constants`、`aggregate_codes_semantics_unchanged`。

## 3. 诊断文件写入与生命周期（crates/core）

- [x] 3.1 DLT 装载路径接入诊断文件：命名 `logcat_dtdiag_<纯数字>` 落在配置临时目录，**不创建锁标记**（不领租约，源关闭/取消/失败收尾均不删除）；文件以元数据头起始（格式版本、解码对象标识、生成时间），事件段顺序行式 UTF-8 写入，收尾三出口（正常完成 / 终态失败 / 取消）同口径写汇总段（总行数、按细分码分桶计数、聚合两码合计、各桶首次偏移；取消时已记录事件照写且汇总段可区分于完整解码）。诊断写入 best-effort：创建/写失败静默丢弃后续事件，不阻断解码、不影响产物与警告计数。验证集成测试（source_tests.rs）：`dlt_diag_file_survives_source_close`、`dlt_diag_header_metadata_present`、`dlt_diag_file_summary_written_on_normal_finish`、`dlt_diag_file_summary_written_on_first_record_failure`、`dlt_diag_summary_written_on_cancel`、`dlt_diag_write_failure_does_not_block_decode`。
- [x] 3.2 maintain 前缀识别接入：`maintain_temp` 新增 `logcat_dtdiag_` 前缀分支（无锁标记即回收，进 `removedOrphans` 口径）。验证单测（maintain.rs 测试模块）：`maintain_reclaims_orphan_diag_file`、`maintain_skips_diag_file_with_marker`。
- [x] 3.3 payload 快照长度选项：打开选项新增可选 `dlt_payload_snapshot`（缺省 0 = 关），透传至解码器，正值按 min(配置值, payload 可得字节) 截取记 hex，不超出记录边界。验证集成测试（source_tests.rs）：`dlt_diag_payload_snapshot_absent_by_default`、`dlt_diag_payload_snapshot_truncated_to_record_bounds`。
- [x] 3.4 终态错误详情附诊断文件路径字段（design D7）：首条失败不打开的 `DLT_DECODE_FAILED` 错误 detail 新增诊断文件路径键值，不进源描述符、显示路径口径不变。验证集成测试（source_tests.rs）：`dlt_diag_path_in_error_detail_on_first_record_failure`、`dlt_display_path_unchanged_with_diag_detail`。
- [x] 3.5 压缩路径诊断覆盖（design D4 偏移锚定）：gzip+DLT 单遍直解与压缩 entry 暂存解码两条路径的诊断文件写入、元数据头解码对象标识与事件偏移锚定（解压流/暂存副本内偏移）。验证集成测试（source_tests.rs，沿 compressed-open 夹具）：`dlt_diag_offset_anchored_to_gzip_stream`、`dlt_diag_written_for_compressed_entry_decode`。

## 4. 警告细分码下发（crates/core）

- [x] 4.1 `WARNING_CODES` 追加 `DLT_SKIP_*` 十一码（只追加语义），`build_warnings` 产出细分码条目（`{ code, count }` 形状不变），聚合两码计数语义保持（`DLT_RECORD_SKIPPED` = 损坏总数、`DLT_TRUNCATED` = 超长总数）。验证单测（descriptor.rs 测试）：`warning_codes_append_only_family`；集成（source_tests.rs）：`dlt_warnings_carry_fine_grained_codes`、`dlt_aggregate_warning_counts_unchanged`。

## 5. 宿主描述面核查（logcat-next）

- [x] 5.1 next 警告文案映射核查：`MainViewModel` 按 code 映射处确认 `DLT_SKIP_*` 未知码回退行为（不阻塞、有通用文案）；如需补映射文案，同步双语断言（`LangScope.InZh` / `InEn` 各一遍）。验证：Next.Tests 既有 `DecodeWarningsViewTests` / `LogcoreWarningsParsingTests` 不回归 + 新增细分码解析用例 `FineGrainedSkipCodeParsing`。
- [x] 5.2 对外描述面核查：`logcore/source-acquire` 警告码描述与行为一致性显式断言在位（spec delta 场景 `细分原因码随描述可读` 对应测试为 4.1 两条集成用例，此处核查 README / TESTING.md 中 DLT 警告相关表述无漂移，如有同步更新）；确认 viewer 主程序不消费 DLT 警告码（全仓无映射点，口径记录进核查结论防漂移）。验证：受影响文档 grep 无旧口径残留，描述断言测试全绿。

## 6. 全量收口

- [x] 6.1 全量测试口径：Rust `cargo test`（core + cabi，Rust 口径）+ C# `dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release` + `logcat-next` Next.Tests（release dll 口径）+ mcp `npm test`（不涉改动，回归口径），相对基线无新增失败；按 docs/TESTING.md 声明测试口径数字。
- [x] 6.2 wt 合入目标分支：`git merge wt/dlt-decode-diagnostics` 合入 **master**（tasks 指定目标分支），合入前按 CI 口径验证（cargo build + run-tests-en-us.sh）。验证：merge 完成且主树全量无新增失败。

## Workflow follow-up

- 用户验收后归档 change（openspec archive，归档前确认 tasks 全部关闭且 wt 已合入 master）。
- 归档时同批清除 worktree（git worktree remove）。
