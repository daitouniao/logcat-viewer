# Tasks: dlt-columns-redefine

## 0. 实施环境

- [x] 0.1 apply 在主工作树实施（用户当轮授权豁免 worktree，2026-12-13）：不建 `wt/dlt-columns-redefine`，直接在仓库根改；随之取消「wt 合入目标分支」任务（见 4.4 的替代口径）

## 1. 引擎（crates/core）

- [x] 1.1 列声明：`descriptor.rs` 的 `ColumnDef` 增 `defaultVisible`，DLT 列池改十二列（时间、时间戳、ECU、会话、消息计数、Noar、类型、子类型、APID、CTID、级别、Payload）并给出宽与缺省可见标记；DLT 的正文列文案键改 `column.payload`（logcat 保持 `column.message`）；`validate_columns` 的列 id 顺序与文案键校验同步。用例：`dlt_column_pool_and_default_visibility`、`dlt_payload_column_label_key`、`dlt_columns_wire_shape`、既有列集断言同步
- [x] 1.2 解析：`parse.rs` 从行首时间戳算出 `ts_secs` / `ts_micros`（规范行与外部导出文本两通道），存 `DltLineMeta`；边界（非法日期、缺微秒、超出范围）保持原解析结果不变。用例：`dlt_canonical_timestamp_numeric`、`dlt_export_timestamp_numeric`、`dlt_timestamp_micros_zero_padding`、`dlt_timestamp_invalid_head_no_numeric`
- [x] 1.3 行元数据：`sidecar.rs` 的 `DltMeta` 增 `ts_secs: Vec<u64>` 与 `ts_micros: Vec<u32>`，装载路径按行填充；非 DLT 源不产生该结构。用例：`payload_dlt_timestamp_columns`、`payload_dlt_absent_for_logcat`
- [x] 1.4 页布局：`page.rs` 版本升 3、行记录 80→96 字节并追加两字段，既有偏移不变；编码/解码与版本校验同步（Rust 侧只编码，解码版本校验落在宿主 `PageDecodeTests` 与 MCP `layout-v3` 两侧）。用例：`page_v3_roundtrip_timestamp`、`page_v3_non_dlt_timestamp_zero`、`page_v3_empty`/`page_v3_version`
- [x] 1.5 导出：`export.rs` 列值映射新增 `timestamp`（`秒.微秒` 字符串，与界面同形）；列名行保持列标识（与 logcore/export 契约「列标识表头」一致，宿主导出对话框文案另按列声明文案键取）。用例：`export_dlt_columns_and_types`、`export_dlt_default_all_declared_columns`（在既有用例内补时间戳与列池顺序断言）
- [x] 1.6 引擎测试收口：串行跑 core 全量 UT，记录口径数字与既有跳过类别

## 2. 宿主（logcat-next）

- [x] 2.1 列布局与列声明解析：`ColumnLayout` 增 `timestamp` 列参数（默认宽 / 最小宽），`DltDataColumns` 改为缺省可见八列并另提供列池顺序；`Next.Interop` 的列声明解析认 `defaultVisible`；表头与导出对话框文案改按列声明的文案键取（不再按 `column.{列id}` 拼）。用例：`DltColumnLayout_timestamp_default_width`、`ColumnDefDefaultVisibleParsingTests`
- [x] 2.2 设置层：列宽记录改「列标识 → 宽度」（旧数组按既有列序映射）、新增按源格式的隐藏列集合与 DLT 消息类型四勾选；不升 schema 版本，新键缺失取缺省。用例：`ColumnWidthFormatKeysTests`（改按 id）、`ColumnWidthLegacyArrayMappingTests`、`ColumnVisibilitySettingsTests`、`DltTypeToggleSettingsTests`、`SettingsLegacyMissingKeysTests`
- [x] 2.3 列选择器：仅 DLT 源的表头右键菜单（按列池顺序、勾选态、取列文案键）+ 勾选后重排表头/画布/过滤行并落盘，序号列不可勾选；logcat 表头右键不出现菜单。用例：`DltColumnMenuTests`、`LogcatHeaderMenuAbsentTests`
- [x] 2.4 渲染与入口：`CellText` 增 `timestamp` 取值、DLT 正文列显示 Payload 文案；级别多选入口随级别列显隐在「列位置 / 过滤行行首区」二选一。用例：`DltColumnRenderTests`（时间戳、Payload、隐藏列）、`LevelEntryPlacementTests`
- [x] 2.5 过滤行联动：条件输入按可见列推导、隐藏列控件消失并重排、隐藏维度从已生效条件剔除、级别筛选恒在。用例：`FilterRowVisibilityTests`、`HiddenColumnConditionDropTests`
- [x] 2.6 类型显示筛选：设置菜单四勾选 → 与用户条件交集（`types` 排除语义），即时重建结果集、不重新装载；无类型行保留；logcat 不受影响。用例：`DltTypeVisibilityFilterTests`
- [x] 2.7 表格行复制：按可见列输出，隐藏列不输出。用例：`TableCopyBuilderTests`（期望同步）、`TableCopyHiddenColumnsTests`
- [x] 2.8 双语文案：新增 `column.timestamp` 与 `column.payload`、设置菜单与列菜单文案；DLT 正文列不再复用「正文」；本地化断言按 `LangScope.InZh` / `InEn` 双语各跑一遍
- [x] 2.9 端到端期望同步：`DltFileLoadIT`、`ColumnSetAdoptionTests` 等既有「十一列」期望改为「列池十二列 / 缺省可见八列」，并补时间戳断言
- [x] 2.10 宿主测试收口：Next.Tests 全量（Release），记录数字

## 3. MCP

- [x] 3.1 页解码：`src/logcore/layout.ts` 支持版本 3 并解出 `timestamp`；合成页夹具升到 96 字节行记录。用例：`mcp/test/layout-v3.test.ts`、既有夹具断言同步
- [x] 3.2 行呈现：`docs/manager.ts` 的 DLT 行补 `timestamp`（字符串、缺失不下发），`rows` / `context` 的 schema 同步。用例：`mcp/test/rows-dlt-timestamp.test.ts`、`mcp/test/context-dlt-timestamp.test.ts`
- [x] 3.3 元信息与描述：`list` 的 `columns` 透传 `defaultVisible` 与文案键，`rows` / `context` / `list` 工具描述补时间戳与缺省可见说明，描述断言测试同步。用例：`mcp/test/descriptor-columns.test.ts`、`mcp/test/tool-description-sync.test.ts`
- [x] 3.4 mcp 测试收口：全量测试，记录数字

## 4. 文档与收尾

- [x] 4.1 `docs/TESTING.md` 用例数与口径更新（四面数字以实际跑出为准）
- [x] 4.2 四面全量测试收口：rust UT、cs、next（Release）、mcp；本地化相关断言双语各跑一遍
- [x] 4.3 mcp 部署冒烟：备份 `dist/` 与 `vendor/logcore.dll`，同步产物，断言工具清单与关键文案在位
- [x] 4.4 合入目标分支 `main`：本 change 在主工作树实施（0.1 豁免 worktree），无独立分支可合并；任务改为「在 `main` 上完成提交后即可归档」，归档前须关闭其余任务（已提交 `6e08008`）
