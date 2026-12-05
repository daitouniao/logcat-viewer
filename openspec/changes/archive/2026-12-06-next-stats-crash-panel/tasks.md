# Tasks

> 实施标识：分支 `wt/next-stats-crash-panel`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 范围硬约束：只动 `logcat-next/`（Interop / App / Tests）与文档；不改 `crates/`、不改 `mcp/`、不做采集态统计、不做图表化、不做崩溃上下文内嵌。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/next-stats-crash-panel`，本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`cargo build` + Rust UT 全量通过并记录口径；Next.Tests 基线记录（含双语各一遍）；确认 `mcp/` 工作区无改动
  - 口径记录：wt 内 `cargo build` 0 警告 0 错误；Rust UT wt 内 869 条中 12 条为已知沙箱伪失败类别（proxy spawn 写 temp / spool 删目录，本 change 零 crates/ 改动，git status 佐证），用户终端复跑确认通过；Next.Tests zh 全量 512/512，双语断言内嵌于测试（MarkTestSupport 双语字典）

## 2. 互操作与取数服务

- [x] 2.1 引擎符号绑定：`LogcoreLibrary` 新增 `logcore_query_aggregate` / `logcore_query_crashes` 绑定与请求 / 响应模型（JSON 序列化 / 反序列化，含截断标记、去重总数、崩溃项字段与空值）。验证：绑定测试断言两符号可解析；roundtrip 用例以真实 dll 跑通四维聚合与崩溃清单各一例（空条件查询），断言项计数之和等于结果行数、清单按文档行升序
- [x] 2.2 统计取数服务：按口径构造查询载荷（过滤生效取当前过滤条件载荷，未过滤取无条件载荷）→ 开查询 → 取聚合 / 清单 → 释放句柄；失败向调用方传播不抛 UI 异常。验证用例：`StatsQuery_FullScope_UsesUnconditionalPayload`、`StatsQuery_FilterScope_UsesActivePayload`、`StatsQuery_Dispose_OnFailure`（失败路径句柄不泄漏）、解析容错用例（缺字段 / 截断标记）

## 3. 弹窗与主窗口接入

- [x] 3.1 分布统计弹窗区块：四维度切换、Top N 呈现、截断提示（去重总数 + 说明文案）、「元数据缺失」项以「未知」独立呈现、空结果集空态、失败占位。验证用例：`StatsPanel_Dimension_Switch_Reloads`、`StatsPanel_Truncation_ShowsTotalDistinct`、`StatsPanel_Missing_Meta_ShownAsUnknown`、`StatsPanel_Empty_And_Failure_States`
- [x] 3.2 崩溃清单区块：清单呈现（类别 / 异常类型 / 包名 / 进程号 / 线程号，缺失留空）、崩溃总数、展示上限截断提示、按类别多选筛选（已知四类别 + 未知编码按未知呈现并可展示原始编码；未知类别不可作为筛选选项）。验证用例：`CrashList_Columns_And_Total`、`CrashList_KindFilter_MultiSelect`、`CrashList_UnknownKind_ShowsRawCode`、`CrashList_UnknownKind_NotFilterable`、`CrashList_Truncation_ShowsTotal`
- [x] 3.3 菜单入口与门控：主窗口菜单新增入口；未装载 / 装载进行中 / 采集三态禁用并说明原因（仅文件视图可用），文件视图与提升后可用；弹窗非模态与主窗口并存。验证用例：`StatsEntry_Gating`（沿用 `CaptureAvailabilityTests` 门控模式逐状态断言）；双语各「生成 + 断言」入口与提示文案（`LangScope.InZh` / `InEn`）
- [x] 3.4 刷新联动与口径标注：过滤生效 / 清除事件触达已打开弹窗并刷新；弹窗可辨识当前口径（全量文档 / 当前过滤结果）；取数后台执行 + loading 态 + latest-wins 代数丢弃过期结果；文档关闭 / 装载失败自动关弹窗，切换文件按新文件全量刷新。验证用例：`StatsRefresh_OnFilterApplied`、`StatsRefresh_OnFilterCleared`、`StatsPanel_ScopeLabel_FollowsView`、`StatsPanel_InFlight_NonBlocking_LatestWins`、`StatsPanel_DocumentClosed_AutoCloses`、`StatsPanel_FileSwitched_Reloads`
- [x] 3.5 崩溃条目定位：全量视图定位选中并滚动到文档行；过滤视图经查询解析定位最近命中行；解析为 null 时状态栏提示且视图不动。验证用例：`CrashLocate_FullView_SelectsAndScrolls`、`CrashLocate_FilterView_ResolvesNearest`、`CrashLocate_Unresolvable_ShowsStatus`

## 4. 文档与描述面

- [x] 4.1 `docs/TESTING.md` 用例数与 change 日志更新；README 功能清单核查（统计 / 崩溃功能是否列入按 tag 更新的口径），无则记录「无需改动」

## 5. 回归

- [x] 5.1 全量回归：Next.Tests 全量通过（双语各一遍）；主宿主回归口径记录（相对基线无新增失败）；`git status` 确认 `crates/` 与 `mcp/` 无改动
  - 口径记录：Next.Tests zh 全量 512/512（新增 26）；主宿主 en-US（run-tests-en-us.sh，Release）932/932；`git status` 确认 crates/ 与 mcp/ 零改动

## 6. 收口

- [x] 6.1 wt 合入目标分支：`git merge wt/next-stats-crash-panel` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`）；验证：master 上测试通过、合入提交在位
  - 口径记录：CI 口径先行（wt 内 cargo build 0 警告 + run-tests-en-us.sh 932/932）；合入提交 abe8859
