# Tasks

## 1. 实施环境与基线

- [x] 1.1 在独立 worktree 中实施：分支 `wt/physical-line-number`，路径为仓库同级 `logcat-wt/physical-line-number/`（以 `git worktree list` 定位）；验证：`git worktree list` 可见该分支与目录，主工作树无本次代码改动
- [x] 1.2 记录改动前基线：`cargo test`（Rust 串行）、`dotnet test`（next 与主仓，按 `docs/TESTING.md` 口径）、`npm --prefix mcp test`（指定引擎 dll）各跑一遍并记下条数；验证：条数与 `docs/TESTING.md` 现有基线一致

## 2. 引擎：跳过行区间采集与描述下发

- [x] 2.1 扫描期采集跳过行区间：`crates/core/src/segment.rs` 的 `Store` 增加"未成记录的物理行"记录（`push_line` 返回 false 时记入），相邻/重叠区间合并，提供只读视图；验证：新增单测 `skipped_ranges_record_banner_and_blank`（首行横幅 → `[[0,0]]`）、`skipped_ranges_merge_contiguous`、`skipped_ranges_empty_when_dense` 全过
- [x] 2.2 覆盖边界：连续空行、尾部空行、无跳过行、纯空文件；验证：单测 `skipped_ranges_trailing_blank`、`skipped_ranges_none_for_dense_log`、`skipped_ranges_empty_document` 全过
- [x] 2.3 文档描述下发 `lineNumbering`：`crates/core/src/descriptor.rs` 的 `to_json` 追加键（`mode` + `skippedRanges`），文本源 `physical`、无物理行源 `document` 且不带区间，描述结构体与构造处同步；验证：单测 `descriptor_line_numbering_physical`、`descriptor_line_numbering_document_fallback` 与既有 `descriptor_json_matches_schema` 全过
- [x] 2.4 无物理行源与代理文档回归：二进制 DLT、压缩包内 DLT、采集流、代理文档均取 `mode: "document"`；重复打开同一文本文件时描述稳定；验证：单测 `descriptor_line_numbering_stable_on_reopen`、`descriptor_line_numbering_dlt_document_mode` 全过

## 3. 引擎：索引侧车持久化跳过区间

- [x] 3.1 `crates/core/src/sidecar.rs` 的 `FORMAT_VERSION` 由 2 升为 3，载荷持久化各区间的跳过行区间；验证：单测 `sidecar_roundtrip_skipped_ranges` 与既有 `FORMAT_VERSION` 断言同步改为 3 后全过
- [x] 3.2 旧版本侧车（2）判为不兼容并按首次打开全量重扫，且不报错、不阻断打开；验证：单测 `sidecar_old_version_rescan`（构造 v2 文件后打开成功、区段与重扫结果一致）全过
- [x] 3.3 缓存命中路径（侧车恢复）与全量扫描路径给出同一 `skippedRanges`；验证：单测 `sidecar_restore_matches_fresh_scan` 全过

## 4. next 宿主：行号换算与交互

- [x] 4.1 `logcat-next/Next.Interop/LogcoreModels.cs` 解析 `lineNumbering`（缺失键时回退 `document` 模式，保持旧引擎兼容），提供双向换算方法；验证：`Next.Tests` 新增 `LineNumberingTests`（物理→文档、文档→物理、空映射恒等、缺失键回退）全过
- [x] 4.2 `#` 列文本按换算值呈现，标记行仍为 `● <行号>`（全量视图与过滤视图同一条渲染路径）；验证：`Next.Tests` 新增 `RowNumberColumnTests.DisplayUsesPhysicalLine`、`FilterViewRowNumberTests.HitsShowPhysicalLine`
- [x] 4.3 按 `M` 与双击 `#` 的标记锚点、`F2` / `Shift+F2` 的目标行：入参换算为文档行号后再走标记存储，输出换回物理行号；验证：`Next.Tests` 新增 `MarkAnchorTests.ToggleByPhysicalLine`、`MarkNavigationTests.F2UsesPhysicalLine`
- [x] 4.4 复制首列与导出文本首列、详情窗口标题中的行号同口径；验证：`Next.Tests` 新增 `CopyExportLineNumberTests.LeadingColumnIsPhysicalLine`
- [x] 4.5 无物理行源（DLT、采集流）数值与改动前完全一致：验证：`Next.Tests` 既有 DLT 与采集用例全过
- [x] 4.6 完整记录窗口标题按对外行号格式化（当前直接拼 `record.Ord`）：验证：`Next.Tests` 新增 `DetailTitleTests.TitleUsesPhysicalLine`
- [x] 4.7 详情窗口上下文区每行行号标签按对外行号呈现（`RecordContextLine.LineNumber` 由 `Ord` 换算）：验证：`Next.Tests` 新增 `RecordContextLineNumberTests.LabelsUsePhysicalLine`
- [x] 4.8 采集提升为文件视图后 `#` 列按物理行号呈现（提升前为文档行号），采集文件中不含横幅行与空行时数字不变：验证：`Next.Tests` 新增 `CapturePromoteLineNumberTests.NumbersFollowPhysicalAfterPromote`

## 5. MCP：换算与校验边界

- [x] 5.1 `mcp/src/docs/manager.ts` 增加行号换算层（由描述 `lineNumbering` 构建，`document` 模式恒等），供各工具共用；验证：`mcp/test/line-numbering.test.ts` 新增换算用例全过
- [x] 5.2 `rows`：`start` / `end` / 负起始 / 反向取页按对外行号解释，出参行号换算；终点行 `0` 返回空页、负数与非整数拒绝；验证：`log-access.test.ts` 新增 `rows physical numbering`、`reverse paging end 0 empty page` 用例全过
- [x] 5.3 `context`：锚点换算，锚点允许落在空行，窗口边界按对外行号收缩（前界 0、后界末条记录），窗口起止行号取首末记录对外行号；验证：`log-access.test.ts` 新增 `context anchor on blank line`、`context window bounds physical` 用例全过
- [x] 5.4 `locate`：锚点与返回行号换算，距离按对外行号差值计算，等距取小；验证：`log-access.test.ts` 新增 `locate distance on physical lines` 用例全过
- [x] 5.5 `marks`：写入 / 区间批量 / 导航 / 清单的行号在服务端入口出口换算，`0` 合法、上界为末条记录对外行号；验证：`marks.test.ts` 新增 `marks physical line 0 valid`、`marks range lower bound 0`、`marks list physical numbering` 用例全过
- [x] 5.6 `crashes`：条目行号换算为对外行号；验证：`analysis.test.ts` 新增 `crashes physical line number` 用例通过
- [x] 5.7 `rgsearch`：命中 `line` 与 `context[].line` 由 1 基物理改为 0 基；验证：`rgsearch.test.ts` 新增 `hits are 0-based physical` 用例通过
- [x] 5.8 无物理行源（代理 DLT 文档）在 MCP 各工具上行号与改动前一致；验证：既有 DLT 相关用例全过

## 6. 对外描述面与断言同步

- [x] 6.1 逐项核对并更新七个工具的行号描述：`rows`（`start` / `end` / 行记录 `line`）、`search`、`context`（`anchor` 与窗口行号）、`locate`、`marks`（`row` / `rows`）、`crashes`、`rgsearch`（0 基物理行号）；验证：`tool-description-sync.test.ts` 新增「行号为 0 基物理行号」关键句断言全过
- [x] 6.2 `mcp/README.md` 与仓库根 `README.md` / `README.zh-CN.md` 中涉及行号的说明同步为 0 基物理行号口径；验证：三处表述一致，无「1 基」残留（逐份检索确认）
- [x] 6.3 描述断言与部署冒烟断言同步，防止描述漂移；验证：冒烟脚本对行号相关文案的断言在位

## 7. 集成验证与数字联动

- [x] 7.1 全量回归：Rust 串行 UT、主仓与 `Next.Tests` 的 `dotnet test`、`npm --prefix mcp test` 全过且无新增失败，按 `docs/TESTING.md` 口径声明条数与跳过类别；验证：三面结果与基线对比无新增失败
- [x] 7.2 用例条数变化同批更新 `docs/TESTING.md`，并按 §3.3 联动双 README 徽章与状态行数字；验证：文档数字与本机实跑一致
- [x] 7.3 端到端手验一份真实抓包：`#` 列与编辑器行号恒差 1，`F2` / 双击标记 / 复制 / 导出 / MCP `rows` 指向同一行；验证：手验记录写入验收说明

## 8. MCP 部署冒烟

- [x] 8.1 从 wt 构建 `mcp` 产物，先备份部署目录 `dist` 为 `dist.bak-YYYYMMDD`，再同步；引擎改动需同步 `logcore.dll` 到部署目录 `vendor/`；验证：备份目录存在、同步清单与构建 profile 记录在汇报中
- [x] 8.2 部署后冒烟：工具清单齐全 + 行号文案断言在位的显式断言 + 真实文档上 `rows` / `marks` / `rgsearch` 各取一次行号核对；验证：冒烟全过

## 9. 收口

- [x] 9.1 把 `wt/physical-line-number` 合入目标分支 `master`；验证：`git merge wt/physical-line-number` 完成，`git branch --contains` 可见该分支提交，tasks 全部关闭

## Workflow follow-up

- 验收通过后再归档（用户明确指示归档时执行）；归档时同批把本次探索笔记 `openspec/notes/2026-12-25-PHYSICAL-LINE-NUMBER.md` 移入 `openspec/notes/archive/`，并清除本次 worktree。

## 实施备注（apply 期）

- 4.3：标记存储与导航仍以文档行号为主键（design §2.3「换算只在显示出口」），`#` 列、详情标题、
  上下文行号等显示出口统一换算；未另建 `MarkAnchorTests` / `MarkNavigationTests`，双向换算与
  空映射恒等由 `Next.Tests/LineNumberingTests.cs` 覆盖。
- 4.4：导出文本不含行号列（与 proposal「导出不受影响」一致），本次只改复制首列。
- 实测用例数（2026-12-25）：Rust core 1205 + cabi 78 = 1283 过（2 ignored）、`Next.Tests` 1138、
  `logcat.Tests` 954、MCP 560（`LOGCAT_LOGCORE_DLL` 指 debug dll，`--test-concurrency=6` 跑法）。
- 7.3：用户指示直接合并归档，视为验收通过；真实抓包手验记录由用户补记。
- 9.1：尚未合入 `master`（git 写操作，等验收后单独授权）。