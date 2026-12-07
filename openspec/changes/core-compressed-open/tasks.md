# Tasks

## 0. Worktree

- [x] 1. 建立独立 worktree 实施本 change：分支 `wt/core-compressed-open`，存放于仓库同级 `logcat-wt/core-compressed-open/`（路径以 `git worktree list` 定位，禁写绝对路径）

## 1. core：识别与判定链

- [ ] 2. 新增压缩识别模块：压缩/容器魔数表（gzip、zip、7z、tar.gz 联合判定）与「流式压缩 / 容器」分类；`detect_format` 接入压缩判定于 DLT 之前。测试：魔数命中各形态（含 zip 空包魔数、tar.gz 内层 tar 头）、魔数未命中原三态不变
- [ ] 3. plan 阶段接入压缩样本：流式压缩源以内层解压首块为样本执行既有判定链（DLT / 文本 / 二进制），plan 不写盘；代理暂存副本路径行为与直读一致。测试：`plan_compressed_gzip_text_routes_text`、`plan_compressed_gzip_dlt_routes_local_decode`、`plan_compressed_inner_binary_rejected`、`plan_compressed_via_proxy_spool_matches_direct`、plan 执行后目录无写入痕迹断言
- [ ] 4. 解压产物装载接入：commit 阶段 gzip 流多成员解压落临时产物 `logcat_zsrc_<seq>`（宿主 tempDir、锁标记、独占创建、close 删除，磁盘预检按解压估算大小），产物接既有索引装载；startup maintain 识别压缩产物前缀回收孤儿。测试：`load_multimember_gzip_covers_all_members`（拼接两成员行数全覆盖）、`load_corrupt_gzip_fails_handle`（损坏流 → 错误事件 + 句柄失败态）、`close_removes_zsrc_artifact`、maintain 孤儿识别、装载走既有过滤/标记/导出冒烟
- [ ] 5. 容器列举分两类：目录列举型（zip、7z）plan 解析目录返回完整清单、目录损坏同步拒收；流式列举型（tar.gz）plan 只返回容器类别与列举形态，不等待全量解压。测试：`plan_zip_lists_entries`、`plan_7z_lists_entries`、`plan_targz_returns_stream_kind_without_full_scan`、`plan_corrupt_zip_directory_rejected`、`plan_corrupt_targz_stream_reports_via_task`
- [ ] 6. entry 选择与装载：open 请求新增可选 entry 字段；commit 按所选 entry 装载；多 entry 未选择 / entry 不存在以独立错误码同步拒绝（码值取错误码表未占用段并在本任务锁定）；单 entry 容器免选择。测试：`commit_multi_entry_without_selection_rejected`、`commit_missing_entry_rejected`、`entry_error_codes_distinct_from_unsupported_format`、`commit_single_entry_container_loads_without_selection`、`commit_selected_entry_loads_content`
- [ ] 7. 压缩源身份并入 entry 维度：身份由压缩文件字节 + entry 名决定，缓存按 entry 隔离。测试：`identity_same_entry_cache_hit`、`identity_cross_entry_no_hit`、`identity_file_byte_change_no_hit`、裸文件身份输入不变回归
- [ ] 8. 拒收形态：加密 entry、不支持压缩方法 entry、嵌套压缩 entry（内容命中压缩魔数）选中装载时按独立错误码明确拒收（含字段定位信息），列举仍可见；entry 解压内容按既有判定链执行（DLT 走解码、非文本按二进制拒收）。测试：`commit_encrypted_entry_rejected`、`commit_unsupported_method_entry_rejected`、`commit_nested_compressed_entry_rejected`、`commit_entry_content_dlt_routes_local_decode`、`commit_entry_content_binary_rejected`、`plan_lists_unsupported_method_entry_visible`
- [ ] 9. 列举与时间范围扫描任务：扫描器（文本 entry 用 logcat 行首时间戳识别、DLT entry 只解消息头时间戳）、按容器形态取首末时间戳（随机访问容器 seek 尾块、顺序容器一遍过）；目录列举型容器只报时间范围、流式列举型容器清单与范围同一任务渐进上报；轮询事件渐进上报、可取消、无时间戳上报不可用、commit 受理即自动终止。测试：`scan_reports_ranges_progressively`、`scan_targz_reports_entries_and_ranges_progressively`、`scan_cancel_stops_reports`、`scan_terminated_on_commit_accepted`、`scan_entry_without_timestamp_reports_unavailable`、`scan_failure_does_not_affect_cache`
- [ ] 10. cabi 接入：open 请求 entry 字段受理（未知字段拒绝先例维持）、plan 结果扩展（容器类别 / entry 清单 / 扫描句柄）、扫描事件轮询入口、能力位 `compressedOpen` 入 ABI 能力表。测试：`abi_capabilities_include_compressed_open`、`open_entry_field_accepted`、`open_unknown_field_still_rejected`、扫描轮询受理测试

## 2. next 宿主

- [ ] 11. 能力守卫：读取 `compressedOpen` 三态能力，缺失时打开入口不放行压缩扩展名、不弹选择对话框。测试：能力缺失降级路径断言
- [ ] 12. 打开入口扩展名放行：打开对话框 filter 增加压缩类型项（.gz / .zip / .tar.gz / .tgz / .7z），拖拽入口放行压缩文件进统一打开流程。测试：filter 项断言、拖拽路由断言
- [ ] 13. entry 选择对话框：容器源弹选择框；目录列举型清单（名称+大小）即时显示、流式列举型清单随上报渐进出现；时间范围随扫描事件渐进填充、不可用如实标注；装载受理后停止呈现后续上报；取消对话框联动取消获取与扫描。测试：目录列举型清单即时显示、流式列举型渐进出现、渐进填充、停止呈现、取消联动（对应 spec 场景）
- [ ] 14. F5 外部变更重载保留 entry：压缩源整份重载保留原 entry 选择，entry 不复存在按装载失败呈现。测试：重载保留 entry、entry 消失报失败
- [ ] 15. UI 本地化双语核对：对话框与标注文案按 `LangScope.InZh` / `InEn` 双语各「生成 + 断言」一遍

## 3. 描述面与收口

- [ ] 16. 对外描述面同步核查：两 README 功能/格式说明补压缩打开能力；MCP 侧不改代码，但核查新错误码透出呈现不为误导文案；相关描述断言测试更新，防描述漂移
- [ ] 17. 测试收口：Rust core + cabi 全量、Next.Tests（release dll 口径）、主仓 C# 全量（debug dll 口径）全绿，报告口径数字与新增用例数
- [ ] 18. wt 合入目标分支 master（归档前置；合入前按 CI 口径 `cargo build` + `run-tests-en-us.sh` 验证）
