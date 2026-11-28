# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/next-load-progress`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支（主工作树存在与本 change 无关的未提交内容，经用户确认保持原样，故「主工作树干净」不字面成立）
- [x] 1.2 复核 design 与本 change 一致：D1–D10 无「待拍」标记，design 无未决 Open Questions；验证：通读 `design.md`，决策与 `specs/next/load-progress/spec.md` 无冲突

## 2. 进度纯逻辑与双语文案

- [x] 2.1 进度视图归一（`LoadProgressView`，无 UI 依赖）：五个已知阶段映射到本地化键，未知阶段落到兜底键；`total` 缺失或为 0 时百分比为 null；`value ≥ total` 钳制到 100，其余按整数百分比向下取整；验证：`LoadProgressTests.StageMapsToLocalizationKey`、`UnknownStageFallsBackToGenericKey`、`PercentIsNullWhenTotalMissing`、`PercentIsNullWhenTotalZero`、`PercentClampsAtHundred`、`PercentFloorsToInteger`
- [x] 2.2 刷新去重（`LoadProgressThrottle`）：首个快照必上报；同阶段同整数百分比不上报；阶段变化或整数百分比变化上报；验证：`LoadProgressTests.ThrottleReportsFirstSnapshot`、`ThrottleSkipsSameStageAndPercent`、`ThrottleReportsOnStageChange`、`ThrottleReportsOnPercentChange`
- [x] 2.3 双语文案：中文与英文目录同步新增 `Status.LoadingProgress`（路径 / 阶段 / 百分比）、`Status.LoadingStage`（路径 / 阶段）与 `Stage.Opening`、`Stage.Spooling`、`Stage.Indexing`、`Stage.Capturing`、`Stage.Draining`、`Stage.Unknown`；验证：`LocalizationTests.KeySetsMatch`、`PlaceholdersMatch`、`NoEmptyTranslations` 全部通过

## 3. 装载流程与状态栏接线

- [x] 3.1 装载流程上报进度：`LogFileLoader.LoadAsync` 增加可选进度回调，`Commit` 受理后立即读一次快照上报，之后每轮事件轮询再读一次，经去重后上报；读取失败只忽略 core 业务错误码，不改变装载结果与句柄释放路径；验证：新增 `LogcoreIntegrationTests.LoadReportsProgressBeforeDone`（真实 logcore.dll，断言首个快照早于 `done` 且最终行数正确），既有 `PlanCommitAndReadFirstPage` 仍通过
- [x] 3.2 状态栏进度视图与可测入口：`MainViewModel` 增加可选本地化服务注入（缺省全局实例），保存进度视图（路径、阶段键、整数百分比），`StatusText` 在该状态下按当前语言重建文案，装载开始 / 完成 / 失败 / 顶替时清空；未知或零总量走 `Status.LoadingStage`，已知总量走 `Status.LoadingProgress`；验证：新增 `LoadProgressTests.VmShowsProgressWithPercent`、`VmShowsStageWhenTotalMissing`、`VmClearsProgressOnLoadStart`、`VmReformatsProgressAfterLanguageSwitch`（注入独立本地化实例，断言 `StatusText`）
- [x] 3.3 装载代次守卫：`MainViewModel` 每次装载递增代次，进度回调只在代次仍为当前值时更新状态栏；验证：新增 `LoadProgressTests.LateProgressDoesNotOverrideNewLoad`（旧代次回调不改变新装载的 `StatusText`）
- [x] 3.4 接线复核：`MainWindow` 状态栏仍绑定 `StatusText`，不新增控件；验证：手工打开大文件（建议 100 MB 级），确认装载期间状态栏持续刷新阶段与百分比，完成后显示行数，失败时显示既有错误说明；另在装载中途再打开另一个文件，确认旧进度不再出现

## 4. 集成验证与合入

- [x] 4.1 全量测试：`dotnet test`（不可用则走 tstrun 反射 runner，并声明「tstrun 口径 N 条 + 已知跳过类别」），相对基线 923 条无新增失败；同批同步 `docs/TESTING.md` 的用例数，README 测试数字如有变化一并更新；验证：测试输出全绿，文档数字与实测一致
- [x] 4.2 wt 合入目标分支：把 `wt/next-load-progress` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交，`git worktree list` 仍列出该 wt（主工作树仍有与本 change 无关的未提交内容，经用户确认保持原样）

## Workflow follow-up

- 用户验收通过并明确指示归档后，执行 `openspec archive next-load-progress`，同批清除该 change 的 worktree。
