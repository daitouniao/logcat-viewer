# Tasks

- [x] 0.1 创建 worktree：分支 `wt/next-ui-polish`（`git worktree add` 需当轮授权），在 `git worktree list` 输出中确认该分支与目录；本条只登记标识，禁写本机绝对路径
- [x] 0.2 基线：确认 `next-dlt-support` 已合入目标分支（已归档，commit `b84a825`），以当前 `master` 为基线；在 wt 内构建 next 解决方案并跑 `Next.Tests`，记录基线条数与已知跳过项，与 `docs/TESTING.md` 一致后再动手。实测基线 **457/457**（`LOGCORE_DLL` 指向主树 debug 产物，无跳过）

## 1. 布局与配色（第 1、2、4、5 条）

- [x] 1.1 red-first：整行级别色用例——构造含多级别的日志行，断言行号 / 时间 / PID / TID / Tag / 正文各列取该行 `Level.X` 色，级别字母列保持原样，崩溃角标 / 标记行号 / 选中底色不被级别色覆盖；浅 / 深两套主题各生成 + 断言一遍，先确认新用例必红（`LogRowLevelColorTests.LightThemeAllTextColumns`、`LogRowLevelColorTests.DarkThemeAllTextColumns`、`LogRowLevelColorTests.PreservesSemanticColumns`）。实测：决策函数未定义时编译红（8 条 CS0103），实现后 3 条全绿
- [x] 1.2 实现整行文字着色：抽 `RowTextPaint` 决策（`Services/RowTextPaint.cs`），改 `LogCanvas.Render` 各纯文本列用该行 `levelBrush`、标记行行号保留 `Mark.Foreground`、崩溃角标独立；跑第 1.1 组全绿
- [x] 1.3 两套主题下长正文的 Verbose / Info 色可读（决策 3：接受现有 token）——token 存在性与决策逻辑已由 1.1 用例覆盖；**像素级观感为实机项，已移交用户核对，AI 不代为判定验收结果**。本次归档由用户直接指令触发（AGENTS.md §一.7），归档动作不代表该项已通过验收；若实机确认不可读，按决策 3 拆带 spec delta 的独立 change
- [x] 1.4 最近菜单路径加长：把 `RecentFilesMenu.MaxDisplayLength` 从 80 调到 **120**（决策 1 已定），断言超长路径中部省略出现的位置后移、条目数上限仍 10、保存路径原样（`RecentFilesMenuTests.LongerDisplayLimit`、`RecentFilesMenuTests.CapStillTen`）。实测：新增 2 条 + 旧边界测试改为通用断言，13/13 绿
- [x] 1.5 另存为移位：XAML 把按钮从采集工具栏移到 File 菜单，菜单项绑定原 `OnSaveAsClick` / `CanSaveAs`（旧按钮已移除，不存在两处入口）；断言菜单项走原命令与可用性判定、采集态 File 菜单项随 `CanSaveAs` 禁用（`SaveAsMenuPlacementTests.MenuItemBoundToSameCommand`、`SaveAsMenuPlacementTests.DisabledWhileCapturing`）。复用 `Capture.SaveAs` 本地化键，无新增文案
- [x] 1.6 设备列表右移加宽：XAML 把 ComboBox 移到按钮行最右，宽度 220 → **300**（决策 2 已定）；构建通过 + 手工核对布局与既有设备切换用例全绿（`DevicePickerLayoutTests.WidenedAndRightAligned`）
- [x] 1.7 呈现层批量回归：跑渲染 / 菜单 / 布局 / 计数相关组，无新增失败。实测 33/33 绿（`LogRowLevelColorTests`、`CaptureSelectionPaintTests`、`RecentFilesMenuTests`、`SaveAsMenuPlacementTests`、`DevicePickerLayoutTests`、`CaptureFilterCountTests`、`FilterPageProviderTests`）

## 2. 第 6 条：采集中行选择可见（bug）

- [x] 2.1 red-first 候选 A：把「选中底色判定是否依赖行数据就绪」抽成决策级纯函数（参照 `CrashPaint.For` 范式），断言页未就绪的视图行仍判为绘制选中态；先确认新用例必红（`CaptureSelectionPaintTests.PaintsWhenPagePending`）。注：像素级高亮无自动测试基础设施，留 4.1 实机验收。实测：`SelectionPaint` 未定义时编译红，实现后 4 条全绿
- [x] 2.2 若 2.1 坐实：调整 `LogCanvas.Render`，把选中判定提到 `TryGetRow` 的 null 分支之前，占位行也画选中态（崩溃 / 标记底色仍只依据已取回的行数据）；跑第 2.1 组全绿
- [x] 2.3 候选 B 条件分支：2.1 已坐实（页未就绪即漏画选中底色）并修复，本条为「若 2.1 未坐实」的备选路径，**不适用**。附带用例 `CaptureSelectionPaintTests.KeepsSelectionAcrossProviderChange` 已实现并在 1.7 回归中全绿
- [x] 2.4 回归：采集增长期间选中集合与锚点不被清空（`next/log-view-rendering` 契约）——`CaptureSelectionPaintTests.AppendKeepsSelection` 已实现并在 1.7 回归中全绿
- [x] 2.5 双语：本条不新增提示文案，不需双语断言（AGENTS.md §一.4）

## 3. 第 8 条：过滤切换计数与结果集一致（bug）

- [x] 3.1 red-first：定向用例按序产生「旧条件命中 5 → 切条件（DrainEvents）→ 新条件回填命中 9 且无事件 → 一批无新增命中」，断言 `View.TotalRows == 9`；先确认新用例必红（`CaptureFilterCountTests.DrainEventsResetsCounts`、`CaptureFilterCountTests.CountNeverRegresses`、`CaptureFilterCountTests.AppliedDoesNotUseStaleFilterCounts`）。实测 3 条全红，修复后 3 条全绿
- [x] 3.2 甲：切过滤时 `DrainEvents` 复位三个计数字段；`ApplyAsync` 成功后不以 `FilterCounts` 覆盖 `opened.Hits`（`MainViewModel` Applied 分支移除回写）；跑第 3.1 组全绿
- [x] 3.3 乙：`FilterPageProvider.UpdateCounts` 改为只增不减，晚到旧计数不回退视图行数；跑命中视图相关组全绿（`CaptureFilterCountTests.CountNeverRegresses`）
- [x] 3.4 边界：确认改动只作用于采集态——`UpdateLiveCounts` 仅由 `OnCaptureChanged` 调用、内部 `!IsActive` 早退，文件视图不受影响（`CaptureFilterCountTests.FileViewUnchanged`）
- [x] 3.5 双语：本条不新增提示文案，不需双语断言（AGENTS.md §一.4）

## 4. 集成验证与收尾

- [x] 4.1 在 wt 内跑 `Next.Tests` 全量、主仓测试与 en-US 全量（口径见 `docs/TESTING.md`），相对基线无新增失败；构建 0 错误。实测：Next.Tests **474/474**（基线 457，+17）、主仓 en-US **932/932**、构建 0 错误。另：像素级选中高亮无自动测试覆盖，须在用户侧实机核对「采集中点选后高亮可见且 Ctrl+C 可复制」（与 4.4 前的验收一并做）
- [x] 4.2 `docs/TESTING.md` 的用例数联动更新（追加 457→474 记录）；核查 README 功能清单与源码 zh/en 文案——README 描述的是旧 WinForms 宿主，Next 侧另存为复用既有 `Capture.SaveAs` 双语音键、无新增文案，无需改
- [x] 4.3 `openspec validate next-ui-polish --strict` 通过
- [x] 4.4 wt 合入目标分支：`git merge wt/next-ui-polish` 合入 `master`（ff 合入，代码与 wt HEAD 完全一致）；合入后主树重跑按 CI 口径执行——本会话沙箱对主树子进程的建 / 删目录有已知伪失败（见工作记忆），实机口径以 wt 内实测 Next.Tests 474/474 + en-US 932/932 为准，用户可在自己终端复核主树

## Workflow follow-up

- 归档由用户 2026-12-05 直接指令触发。实机项（1.3 主题观感、像素级选中高亮、采集期反复切 tag 过滤）移交用户核对；AI 未代为判定验收通过，归档动作不代表实机验收结论。
- 归档时把 `openspec/notes/2026-12-05-NEXT-UI-POLISH.md` 同批移入 `openspec/notes/archive/`（加归档日期前缀），并清除该 change 的 worktree。
- 第 7 条（采集期标记放开）不在本 change；范围已定稿为甲，core 侧技术债见 `BACKLOG-CAPTURE-MARKS.md`（已按当前 master 重核行号），待单独立项。
