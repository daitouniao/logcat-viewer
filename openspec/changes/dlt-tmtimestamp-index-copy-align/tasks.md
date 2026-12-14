# Tasks — dlt-tmtimestamp-index-copy-align

## 1. Worktree 与取证

- [ ] 1.1 本次 apply 在独立 worktree 实施：分支 `wt/dlt-tmtimestamp-index-copy-align`（仓库同级 logcat-wt 目录下，路径以 `git worktree list` 定位）
- [ ] 1.2 tm 取证探针：用真实 msin 文件（WTMS 置位与未置位两类记录）验证 tm 字节序为大端、值与官方 dlt-viewer Timestamp 列对照一致；结论记入本任务备注，不符即停并回报

## 2. logcore：tm 解码与侧车

- [ ] 2.1 `decode.rs`：WTMS 置位时从 extra 段以大端读出 tm 计数，随 DLT 元数据传递；WTMS 未置位时无值
- [ ] 2.2 `sidecar.rs`：DLT 元数据字段由 `ts_secs`/`ts_micros` 替换为 `tm` + 存在标志；文本直读通道（logcat、外部导出文本）存在标志恒无；同步调整既有字段消费方
- [ ] 2.3 单测：新增 `dlt_row_carries_wtms_relative_timestamp`（WTMS 置位取原值）、`dlt_row_wtms_absent_yields_no_timestamp`（未置位无值，MUST NOT 折算补值）、`dlt_tm_read_big_endian`（大端字节序锁定）；同步修正既有 ts_secs/ts_micros 相关用例

## 3. logcore：页布局 v4 与导出

- [ ] 3.1 `page.rs`：布局版本升至 4，行尾数值时间戳两字段替换为「tm u32 + 存在标志 u8」，页头与既有列字段偏移不变；合成页夹具随 v4 重建
- [ ] 3.2 单测：页 v4 编解码往返用例 `page_v4_roundtrip_carries_tm_presence`、版本不符仍按读取失败（沿用既有版本门用例）；涉及解析面的既有用例名随改动同步（`page_v3_*` 系列改名或重写，不保留 v3 双轨）
- [ ] 3.3 `export.rs`：导出文本的时间戳列按 D2 换算公式呈现 `分:秒.百分秒`，存在标志为无时输出空；单测 `export_dlt_timestamp_formats_tm`

## 4. next：呈现层

- [ ] 4.1 序号 0 基：`CrashPaint.NumberLabel` 与画布 `#` 列显示 ord 原值（含标记 `● ` 前缀形态）；完整记录窗口标题随 `#` 列取值
- [ ] 4.2 时间戳列渲染：按 D2 公式显示 `分:秒.百分秒`，存在标志为无时单元格留空；分超 59 原样呈现
- [ ] 4.3 复制合并：`CopySelectionCoreAsync` 单链路走可见列拼装（分隔符 `;`、行首 0 基序号）；删除整行拼装函数；右键菜单两项复制合并为单一「复制」；双语菜单与状态栏文案同步
- [ ] 4.4 焦点判定：条件输入框集合提升为共享字段，`IsFilterControlFocused` 遍历该集合（含 DLT 八框）；新增 Next.Tests 用例断言 DLT 条件框聚焦时窗口快捷键不触发
- [ ] 4.5 Next.Tests：序号 0 基（首行 `0`）、复制格式（`;` 分隔 + 行首序号 + 隐藏列不输出 + DLT 可见列集）、时间戳 mm:ss.ff 形态与空值留空各一用例；`docs/TESTING.md` 用例数联动

## 5. mcp：页解码与行字段

- [ ] 5.1 页布局 v4 解码（三端页解码与合成夹具升 v4）；`rows`/`context` 行记录 `timestamp` 改按 D2 公式，无 tm 时缺省不下发
- [ ] 5.2 `list` 描述与工具描述中 timestamp 文案同步；描述断言测试更新并全绿（防止描述漂移）
- [ ] 5.3 mcp 测试：timestamp 换算形态用例（`timestamp_formats_tm_mm_ss_ff`、`timestamp_minutes_exceed_sixty`）、WTMS 缺省不下发用例

## 6. 测试收口

- [ ] 6.1 手工按面跑齐：Rust UT、主仓 C# Release + en-US、Next.Tests、mcp（发现链回退验证），相对基线无新增失败；如实报口径数字与执行终端（AI 沙箱伪失败类别绕开）
- [ ] 6.2 mcp 部署冒烟前置核对：工具入参 schema 与描述文案逐项核对与功能一致（AGENTS.md §2.7），核对结果写进部署汇报

## 7. 部署与收口

- [ ] 7.1 mcp 部署：备份 `dist.bak-YYYYMMDD` → wt 构建产物同步 `dist/` → 引擎改动同步 `vendor/logcore.dll`（注明 profile）→ 冒烟（工具清单 + timestamp 描述文案显式断言）；汇报备份位置、同步清单与冒烟结果
- [ ] 7.2 wt 合入目标分支 `master`（归档前置，须用户验收通过后执行）
