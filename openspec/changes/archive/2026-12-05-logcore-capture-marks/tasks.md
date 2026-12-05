# Tasks

> 实施标识：分支 `wt/logcore-capture-marks`，worktree 路径以 `git worktree list` 定位（禁写本机绝对路径）。合入目标分支：`master`。
> 范围硬约束：范围甲。**不改 `logcore/live-filter`**、不改 `mcp/`、不做 `.lcm` 落盘、不做「仅看标记」采集过滤、不做标记行采集期导出。

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/logcore-capture-marks`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施；`git worktree add` 需当轮授权
- [x] 1.2 确认基线：`cargo build` + Rust UT 全量通过并记录口径数字；`dotnet test`（或 tstrun）Next 侧基线记录；确认 `mcp/` 工作区无改动

## 2. core 状态矩阵与行数路径（design D2 / D3）

- [x] 2.1 状态矩阵：七个标记操作在 `Running` / `Stopping` / `Stopped` 放行，`Failed` / `Closed` / `Poisoned` / 未装载态维持既有错误码。同步更新既有反例：`source_tests.rs::capture_query_and_marks_still_rejected` 改为断言标记放行（保留查询快照被拒断言）、`state.rs::state_capture_states_allow_row_count_and_page` 移除「标记仍拒」断言并保留行数 / 取页断言。验证用例 `state_capture_states_allow_mark_ops`（新增，逐态覆盖七操作）、`state_matrix_marks`、`state_matrix_matches_d23`
- [x] 2.2 实时行数路径：标记/取消标记/批量读取的越界与范围判定在采集态取已发布行数，文件源取文档行数；验证用例 `capture_mark_bounds_use_published_rows`、`capture_mark_unpublished_row_rejected`
- [x] 2.3 采集追加不改已标记行行号：追加新批次后既有标记行号与计数不变；验证用例 `capture_mark_rows_stable_on_append`

## 3. core 标记集合生命周期与提升（design D4 / D5）

- [x] 3.1 采集启动集合为空；运行 / 停止收尾 / 已停止未提升可增删清；清空重开、失败与关闭丢弃集合；验证用例 `capture_marks_empty_on_start`、`capture_marks_dropped_on_reopen`、`capture_marks_dropped_on_failure`
- [x] 3.2 停止提升后集合保留：`promote()` 前后标记行号与计数一致；采集源不写标记文件；验证用例 `capture_marks_retained_after_promote`、`capture_marks_no_sidecar_written`
- [x] 3.3 采集页标记位与查询页口径：采集查询页仍恒未标记，批量标记状态读取返回实时标记；验证用例 `capture_page_marks_per_live_filter`、`capture_mark_bits_reflect_live`

## 4. next 宿主门控（design D6 / D7）

- [ ] 4.1 标记入口放开：`MarksEnabled` 去掉采集进行中排除；`ToggleMark` 与 `MainWindow` 的 M 键处理去掉采集态早退；`AttachCaptureView` 用 `session.Source` 建立标记控制器（源为空时保持无标记）；`MarkedOnlyEnabled` 显式改为 `MarksEnabled && !CaptureActive && !ExportActive`，`CanExportMarked` 仍在采集期禁用；同步把既有 `CaptureAvailabilityTests.CaptureDisablesMarksAndSaveAs` 改为断言采集期 `MarksEnabled` 可用（另存为仍禁用）；采集期按 `M` 与双击行号列可标记；验证：宿主用例 `Capture_Mark_Toggle_Available`、`Capture_MarkedOnly_StillDisabled`
- [ ] 4.2 采集页标记视觉与导航：采集页按实时标记位渲染标记视觉；采集全量视图 `F2` / `Shift+F2` 可用，采集过滤视图仍禁用导航并提示；验证：宿主用例 `Capture_Mark_Visual_FromBits`、`Capture_Mark_Navigation_FullView_Only`
- [ ] 4.3 提升后保留：采集停止提升后标记视觉、计数与导航保持；验证：宿主用例 `Capture_Marks_Retained_After_Promote`

## 5. 规范与文档

- [x] 5.1 核对 delta 三处：`logcore/marks`（状态矩阵 + 采集期集合读取与生命周期）、`next/adb-capture`（采集期可用性约束）、`next/log-marks`（采集期标记 + 生命周期排除采集态）；确认 `logcore/live-filter` 未被改动
- [x] 5.2 归档时同步更新 `logcore/marks` 主规范 Purpose：去掉「本代只覆盖文件源」，写明覆盖文件源与采集源（Purpose 不由 delta 合并，须在归档步骤手工处理）
- [x] 5.3 如 README 描述采集期标记受限，同步核查并更新；无则记录「无需改动」（已核查：README.md / README.zh-CN.md 无采集期标记受限描述，无需改动）
- [x] 5.4 用例数变化后更新 `docs/TESTING.md`（基线数字与 change 日志），并按联动核查 README 徽章
- [x] 5.5 归档时同批将该 change 的探索笔记 `openspec/notes/BACKLOG-CAPTURE-MARKS.md` 移入 `openspec/notes/archive/`（`git mv` + 归档日期前缀）

## 6. 回归与收口

- [x] 6.1 `cargo build` + Rust UT 全量通过并报告口径数字（相对基线无新增失败）；Next 侧全量通过；双语各跑一遍（`LangScope.InZh` / `InEn`）；确认 `git status` 显示 `mcp/` 与 `logcore/live-filter` 无改动
- [x] 6.2 wt 合入目标分支：`git merge wt/logcore-capture-marks` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`）；验证：master 上测试通过、合入提交在位

## Workflow follow-up

- 范围乙（「仅看标记」参与采集过滤）与范围丙（采集期 `.lcm` 持久化）待甲的验收结果与实际需要再议，届时另立 change 并重定义冻结语义 / 持久化身份规则。
- `promote()` 是否补装 `.lcm` 写入器（D8）为可选后续；若要做，须独立评估提升后立即落盘的身份与复验规则，不得在本 change 夹带。
