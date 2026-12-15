# Tasks — dlt-tmtimestamp-index-copy-align

## 1. Worktree 与取证

- [x] 1.1 本次 apply 按用户当轮明确指令豁免 worktree，在主工作树直接实施（分支 master）
- [x] 1.2 tm 取证探针：`testdata/1.dlt`（htyp=0x31，WTMS 置位）tm 大端解读单调递增（835225→895221，每 10000 计数 = 1 秒，与存储头墙钟同步）；`testdata/mobi-sens-queue.dlt`（htyp=0x15）BE 值同样合理。结论：tm 为大端 0.1ms 相对计数，与 dlt-viewer Timestamp 列同源（835225 → 83.5225s → `1:23.52`）。附带修正换算公式笔误：百分秒 = ⌊(tm%10000)/100⌋（1 百分秒 = 100 计数），proposal/design/mcp delta 已同步修正

## 2. logcore：tm 解码与侧车

- [x] 2.1 `decode.rs`：WTMS 置位时从 extra 段以大端读出 tm 计数，随 DLT 元数据传递；WTMS 未置位时无值
- [x] 2.2 `sidecar.rs`：DLT 元数据追加 `tm` + 存在标志（ts_secs/ts_micros 保留给外部导出文本通道，design D3）；文本直读通道存在标志恒无；同步调整既有字段消费方
- [x] 2.3 单测：新增 `dlt_row_carries_wtms_relative_timestamp`（WTMS 置位取原值）、`dlt_row_wtms_absent_yields_no_timestamp`（未置位无值，MUST NOT 折算补值）、`dlt_tm_read_big_endian`（大端字节序锁定）、`dlt_tm_extra_bit_order_with_weid`；同步修正既有 ts_secs/ts_micros 相关用例

## 3. logcore：页布局 v4 与导出

- [x] 3.1 `page.rs`：布局版本升至 4，行尾原 4 字节填充槽改承载「tm u32」、行标志 byte bit3 承载存在标志（零步长变更，行记录仍 96 字节，旧 WinForms 外壳不受影响）；页头与既有列字段偏移不变；合成页夹具随 v4 重建
- [x] 3.2 单测：页 v4 编解码往返用例 `page_v4_roundtrip_tm_presence`、版本不符仍按读取失败（沿用既有版本门用例）；涉及解析面的既有用例名随改动同步（`page_v3_*` 系列改名或重写，不保留 v3 双轨）
- [x] 3.3 `export.rs`：导出文本的时间戳列按 D2 换算公式呈现 `分:秒.百分秒`，存在标志为无时输出空；单测 `export_dlt_timestamp_formats_tm`

## 4. next：呈现层

- [x] 4.1 序号 0 基：`CrashPaint.NumberLabel` 与画布 `#` 列显示 ord 原值（含标记 `● ` 前缀形态）；完整记录窗口标题随 `#` 列取值
- [x] 4.2 时间戳列渲染：`LogcorePageDecoder.DecodeTimestamp` 按 D2 公式显示 `分:秒.百分秒`，存在标志为无且数值时间戳缺省时留空；分超 59 原样呈现
- [x] 4.3 复制合并：`CopySelectionCoreAsync` 单链路走可见列拼装（分隔符 `;`、行首 0 基序号）；删除整行拼装函数；右键菜单两项复制合并为单一「复制」；双语菜单与状态栏文案同步
- [x] 4.4 焦点判定：条件输入框集合提升为共享字段 `_conditionBoxes`（13 框，含 DLT 八框），`IsFilterControlFocused` 隧道绑定与判定共用；4.5 补 Next.Tests 断言
- [x] 4.5 Next.Tests：序号 0 基（`NumberLabelIsZeroBased` 首行 `0`、`LinesAreAscendingWithZeroBasedNumbers`、`ExplicitEncodingOpenIT` 窗口行号 0 基）、复制格式（TableCopyBuilderTests / TableCopyHiddenColumnsTests / ClipboardCopyTests 改 `;` 分隔 + 行首 0 基序号 + 隐藏列不输出 + DLT 可见列集）、时间戳 mm:ss.ff 形态与空值留空（`DecodePage_v4_dlt_row_tm_mm_ss_ff` / `tm_minutes_unbounded` / `no_tm_no_ts_blank` / `tm_slot_ignored_without_flag`）、DLT 条件框聚焦快捷键不触发（`FilterFocusGuardTests` 源码解析防回归）；菜单合并联动更新（RowMenuLayoutTests / LocalizationTests）；`docs/TESTING.md` 用例数联动（rust 1174 / next 961 / mcp 383）

## 5. mcp：页解码与行字段

- [x] 5.1 页布局 v4 解码（三端页解码与合成夹具升 v4）；`rows`/`context` 行记录 `timestamp` 改按 D2 公式，无 tm 时缺省不下发（mcp 发射逻辑本就 string 才下发，null 缺省，无需改动）
- [x] 5.2 `list` 描述与工具描述中 timestamp 文案同步（rows.ts / context.ts / manager.ts 注释）；描述断言测试更新并全绿（防止描述漂移）
- [x] 5.3 mcp 测试：timestamp 换算形态用例（`timestamp_formats_tm_mm_ss_ff`、`timestamp_minutes_exceed_sixty`）、WTMS 缺省不下发用例；mcp 383/383 全绿（含三端夹具升 v4）

## 6. 测试收口

- [x] 6.1 手工按面跑齐（AI 终端，2026-12-15；最终口径以用户普通终端 ci-check.sh 为准）：rust 串行 core 1103 过 + cabi 70 过 + 2 ignored（core 另 1 条 `proxy_spawn_uses_derived_pipe_name` 为沙箱伪失败：子进程 argv 记录直写 %TEMP% 被拦，TMP 区内单跑通过）；cs Release+en-US 925/935（10 条全为目录删除/spool/维护清理伪失败类，本 change 未触碰主仓 C#）；next Release 952/961（9 条全为 §3.7 已知导出清理/维护伪失败类）；mcp 主 run 383/383 全绿 + 发现链回退验证 1/1（探针命中 devtree）。相对基线无新增失败
- [x] 6.2 mcp 部署冒烟前置核对（2026-12-15）：本轮改动面 = 行记录 `timestamp` 字段语义与页布局 v4，涉及 `rows`/`context` 两工具描述与 zod 注释、`manager.ts` presentRow 注释，已逐项与 spec（mcp/log-access delta D2 公式：`分:秒.百分秒`、分不封顶、未携带缺省不下发）对齐；`tool-description-sync.test.ts` 断言钉死文案；其余工具（info/list/search/export/marks/summarize）入参与描述本轮未动，list 列池无涉。核对结论：schema 与描述文案和功能一致，383 条用例含描述断言全绿

## 7. 部署与收口

- [x] 7.1 mcp 部署（2026-12-15）：① 备份原 `dist/` → `dist.bak-20261215`；② 同步 `mcp/dist/` → 部署目标 `dist/`（diff -rq 校验一致，清掉残留的 layout-v3 旧产物）；③ 引擎同步 `vendor/logcore.dll` ← `logcore/target/release/logcore.dll`（**profile = release**，含 v4 页布局，2026-12-15 构建）；④ 冒烟通过：发现链命中 vendor（显式禁用 env 验证回退顺序）、10 工具清单齐全、rows/context 描述文案显式断言（`"minutes:seconds.centiseconds"` / `0.1 ms counts` / `minutes unbounded` / 未携带缺省不下发）、stdio 全链路 `list` 打开 + `rows` 读取成功。汇报：备份于 `D:\06.install\LogcatUse\logcat-mcp\dist.bak-20261215`；同步清单 = dist 全量（src + test）+ vendor dll
- [x] 7.2 wt 合入目标分支 `master`（归档前置，须用户验收通过后执行）（apply 起始经用户豁免 worktree，直接在 master 实施，无 wt 可合——任务按豁免关闭）
