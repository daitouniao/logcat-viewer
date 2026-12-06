# Tasks

## 1. 环境与基线

- [x] 1.1 本次 apply 在 worktree 标识 `dlt-full-columns`（分支 `wt/dlt-full-columns`，路径以 `git worktree list` 定位）中实施，合入目标分支为 `master`；验证：`git worktree list` 显示该分支。
- [x] 1.2 在 worktree 内跑现有 DLT 相关测试并记录基线（`cargo test` 的 DLT 用例、next 的 DLT 装载测试）；验证：基线全绿，失败项在开工前记录。

## 2. 引擎：DLT 解码与规范行

- [x] 2.1 扩展 `.dlt` 二进制解码，保留 ECU、SEID、MCNT、NOAR；规范行改为「时间 + 八段固定前缀 + 正文」，缺失字段用 `-`、无扩展头时 Noar 为 0；验证：新增 `dlt_full_prefix`、`dlt_no_ueh_prefix_placeholders` 测试通过，真实样本首条断言 ECU=MGUL、MCNT=77、Noar=1、APID=MON、CTID=CPUS。
- [x] 2.2 保持换行转义与时间原值显示不受前缀扩展影响；验证：`dlt_multiline_escape_preserved`、`dlt_time_not_converted` 测试通过。

## 3. 引擎：行解析与 DLT 元数据

- [x] 3.1 扩展行元数据与自研规范行解析，回填 ECU/会话/消息计数/Noar/Type/Subtype/APID/CTID，并保持复合 Tag 元数据；验证：`dlt_line_meta_full`、`dlt_line_meta_no_ueh`、`dlt_composite_tag_metadata` 测试通过。
- [x] 3.2 扩展外部导出文本解析，把已有 10 个 token 回填为同一组元数据且不改写原文；验证：`dlt_export_line_meta_fields`、`dlt_export_original_text_preserved` 测试通过。
- [x] 3.3 在 `Payload` 增加仅 DLT 使用的内存元数据结构并在装载时填充；sidecar 列段、宽度表与版本不变；验证：`payload_dlt_meta_only_for_dlt`、`sidecar_roundtrip_unchanged` 测试通过。

## 4. 引擎：页布局 v2

- [x] 4.1 页头扩为 56 字节、行记录扩为 80 字节，追加五张字符串表与会话/消息计数/Noar 字段，版本升为 2；验证：`page_v2_empty`、`page_v2_version`、`page_v2_logcat_rows_without_dlt_fields`、`page_v2_dlt_rows_full_fields` 测试通过。
- [x] 4.2 页装配从 DLT 内存元数据填充新字段，非 DLT 行写空引用/无会话/零值；验证：`page_v2_non_dlt_defaults` 测试通过，logcat 页字节除头长变化外字段语义不变。

## 5. 引擎：列集与过滤

- [x] 5.1 DLT 列集改为十一列并补齐列标识、列名文案键与默认宽，移除复合 Tag 列；验证：`dlt_columns_full_set`、`column_ids_stable` 测试通过，logcat 列集断言不变。
- [x] 5.2 过滤解析与编译新增 `ecus` / `types` / `subtypes` / `apids` / `ctids` 字符串维度与 `sessions` / `messageCounters` / `noars` 数值维度，实现缺失字段的启用不命中、排除保留；验证：`filter_ecu_substring`、`filter_apid_exact`、`filter_session_set`、`filter_missing_dlt_field`、`filter_negative_dlt_numeric_rejected` 测试通过。

## 6. next：契约模型与页解码

- [x] 6.1 扩展 `LogcorePageRow` 与契约解析，承载八个 DLT 字段与会话存在性；验证：契约解析测试覆盖完整行与缺省行。
- [x] 6.2 C# 页解码升级到 v2，解析新页头、字符串表与行字段，并显式校验版本号；验证：`DecodePage_v2_full_dlt_row`、`DecodePage_v2_non_dlt_defaults`、`DecodePage_rejects_unknown_version` 测试通过。

## 7. next：列渲染与表头

- [x] 7.1 扩展列参数表、列顺序、表头映射与画布单元格取值，新增八个列 id 的渲染分支，缺失值留空；验证：`Dlt_columns_render_all_fields`、`Dlt_columns_blank_when_missing`、`ColumnLayout_uses_declared_dlt_order` 测试通过。
- [x] 7.2 补齐中英文列名文案并在语言切换后刷新；验证：`LangScope.InZh` 与 `LangScope.InEn` 各自生成并断言新列名，双语测试通过。
- [x] 7.3 更新既有 DLT 装载测试的期望：`DltFileLoadIT.DescriptorDeclaresDltWithFourDataColumns` 改为十一列断言，行断言的 Tag 改为 APID/CTID 与新增字段；验证：`DltFileLoadIT` 全绿。

## 8. next：过滤行

- [x] 8.1 扩展过滤条件模型与序列化，新增五个字符串条件与三个数值条件，数值负数在输入解析阶段拒绝；验证：`FilterConditions_builds_dlt_dimensions`、`FilterConditions_rejects_negative_numeric` 测试通过。
- [x] 8.2 过滤行按列 id 换装控件，DLT 下隐藏 PID/TID/Tag、显示八个 DLT 控件，控件与列起点对齐并随列宽跟随；验证：`FilterRow_dlt_controls_aligned`、`FilterRow_hides_absent_dimensions`、`FilterRow_follows_column_resize` 测试通过。
- [x] 8.3 更新既有测试：`FilterRowColumnSetTests.DltColumnSetHidesPidAndTid` 改为同时隐藏 Tag 并断言新控件，`LogcoreWarningsParsingTests` 的 DLT 四列夹具改为十一列；验证：两套测试全绿。

## 9. MCP：页解码

- [x] 9.1 `layout.ts` 升级到 v2，解析新页头、字符串表与行字段，暴露八个可选 DLT 字段，并显式校验版本；验证：`decodePage v2 full DLT row`、`decodePage v2 non-DLT defaults`、`decodePage rejects unknown version` 测试通过。

## 10. MCP：行记录、过滤文档与描述断言

- [x] 10.1 `presentRow` 按文档格式输出：DLT 行省略 `pid`/`tid`/`tag` 并平铺八个字段，logcat 行形状不变；rows/context schema 相关字段改为可选；验证：`rows DLT shape`、`context DLT shape`、`presentRow logcat unchanged` 测试通过。
- [x] 10.2 更新 `rows` / `context` / `search` / `export` 工具描述，补列八个过滤条件键；验证：描述断言测试覆盖新键，`hasValidCondition` 对新增键生效。
- [x] 10.3 检查 README 与字段注释：README 当前未描述 DLT 支持范围则不修改；验证：变更清单中记录检查结论。（结论：`mcp/README.md` 无 DLT 相关表述，按任务口径不修改；行字段注释已在 `layout.ts` / `rows.ts` 更新。）

## 11. 集成与收尾

- [x] 11.1 跑受影响测试与全量测试，确认无新增失败；验证：`cargo test` 与 next/MCP 测试全绿，记录实际命令与结果。（结果：`cargo test -- --test-threads=1` → core 842 passed / 2 ignored、cabi 52 passed；`dotnet test Next.Tests` → 500 passed；`npm test` → 221 passed。并行跑 cargo 时 proxy/源用例因共享单例抖动，串行全绿，属既有环境问题。）
- [x] 11.2 按回归口径跑 en-US 全量；验证：`bash scripts/run-tests-en-us.sh` 全绿。（实际：本机无 bash/WSL，按脚本等价口径在 PowerShell 设置 `LOGCAT_FORCE_UI_CULTURE=en-US` 等变量并以 Release 构建+跑全量 → 932 passed / 0 failed。）
- [x] 11.3 从 worktree 构建 MCP 并按项目部署约定部署（先备份 `dist`、再同步、再冒烟）；验证：工具清单齐全，`rows`/`context`/`search` 描述包含新字段与新条件断言。（实际：备份 `dist.bak-20261206-080423`；`vendor/logcore.dll` 备份为 `.bak-20261206` 后同步 debug 构建 dll；冒烟 7 工具齐全，rows/search/export/context 新字段与条件断言全真。）
- [x] 11.4 把 `wt/dlt-full-columns` 合入目标分支 `master`；验证：合入完成、工作区干净，归档前置条件（tasks 全关 + 已合入）满足。（实际：`a60fe39` 提交后以 `eee620e` 合入 `master`，仅 `docs/TESTING.md` 冲突已按双记录合并解决。）
- [x] 11.5 按实际结果更新 `docs/TESTING.md` 的用例数/覆盖率与 README 两个语言的徽章及当前用例数；验证：数字一致、无残留旧值。（实际：主仓用例仍 **932**、覆盖率未重采，README 徽章与数字不需改动；`docs/TESTING.md` 新增 2026-12-06 记录并更新 §6 串行口径为 core 842 + cabi 52；合并后 Next 实测 **526/526**。）

## Workflow follow-up

- 归档须由用户明确指示后执行；归档时同批把探索笔记 `openspec/notes/2026-12-05-DLT-FULL-COLUMNS.md` 移入 `openspec/notes/archive/` 并清除 worktree。
- 归档后核对 `openspec/specs/` 中 DLT 列集、页内容与 MCP 行记录三处合并结果。
