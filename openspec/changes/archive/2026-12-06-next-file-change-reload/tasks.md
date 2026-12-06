# Tasks：next 文件文档外部变更检测与重新加载

## 0. worktree

- [x] 0.1 记录本次 apply 的 worktree 标识：分支 `wt/next-file-change-reload`，路径以 `git worktree list` 定位（禁写本机绝对路径）；建立后在本条补记实际路径与基线提交（路径 `logcat-wt\next-file-change-reload`，基线 `64c6ebe`）

## 1. 文件变更监测服务

- [x] 1.1 实现文件戳快照与变化判定（长度、最后写入时间、可读性/存在性），验证用例：`FileChangeMonitorTests.ReportsGrowth`、`ReportsSameLengthRewrite`、`ReportsTruncation`、`ReportsDeletedOrRenamed`、`NoChangeNoReport`
- [x] 1.2 实现轮询调度与单次提示语义（可注入戳读取与调度，避免依赖真实时序），验证用例：`FileChangeMonitorTests.RaisesOnlyOnce`、`StopsAfterDispose`、`RestartUsesNewBaseline`、`StopsAfterDeletedReport`（删除/改名提示后停止）

## 2. 视图模型监测生命周期

- [x] 2.1 装载成功后启动监测、记录被监测路径；换文件/开始采集/文档关闭/重载失败时停止，验证用例：`MainViewModelReloadTests.MonitorStartsAfterLoad`、`StopsOnFileSwitch`、`StopsOnCaptureStart`、`StopsOnDocumentClose`、`StopsAfterReloadFailure`
- [x] 2.2 代次与路径校验：旧监测回调不得对当前文档提示，验证用例：`MainViewModelReloadTests.IgnoresStaleGeneration`、`IgnoresOtherPath`
- [x] 2.3 确认后的整份重载：调用既有装载路径、重置过滤/选中/滚动、失败走既有错误提示，验证用例：`MainViewModelReloadTests.ConfirmReloadsSamePath`、`ReloadResetsFilterAndSelection`、`ReloadFailureShowsExistingError`
- [x] 2.4 手动重新加载入口与门控：存在文件文档且装载完成、非采集、非导出时可用；装载中不可用；无变化也重载，验证用例：`MainViewModelReloadTests.ManualReloadEnabledOnlyForLoadedFile`、`ManualReloadRunsWithoutChanges`、`ManualReloadBlockedDuringCapture`

## 3. 界面接入与文案

- [x] 3.1 复用既有确认对话框模式接入变更提示：确认触发重载、取消后本装载周期静默；验证方式：交互冒烟（追加文件 → 提示 → 确认重载 / 取消后不再提示）
- [x] 3.2 文件菜单新增「重新加载当前文件」并绑定 F5；验证方式：交互冒烟 + `MainViewModelReloadTests` 门控用例
- [x] 3.3 新增提示与入口文案（中英双份 JSON），验证用例：`LocalizationTests` 中新增键在位断言（中英各一遍），且无内部键外泄

## 4. 对外描述面核查

- [x] 4.1 核查 `README.md`、`README.zh-CN.md` 与相关字段注释：确认 F5/增量重载描述仍只指旧壳，next 行为无描述漂移；必要时补充 next 的「整份重载」说明，验证方式：diff 复核

## 5. 全量验证

- [x] 5.1 运行 `dotnet test`（Next.Tests 与主宿主受影响项目）并记录口径数字；相对改动前基线无新增失败
- [x] 5.2 更新 `docs/TESTING.md` 的用例数（如数字变化），并联动 README 徽章 / 测试数字（如该口径覆盖 Next.Tests）
- [x] 5.3 交互冒烟清单交用户确认：外部追加提示、取消后静默、确认重载、F5 手动重载、采集期禁用（无提示）、导出中禁用（无提示）、装载中禁用、中英文案（经用户归档指令确认收口）

## 6. 收口

- [x] 6.1 wt 合入目标分支：`git merge wt/next-file-change-reload` 合入 `master`（归档前置，合入后勾选本条）

## Workflow follow-up

- 用户验收通过并明确指示后执行 `openspec archive next-file-change-reload`，同批清除该 change 的 worktree。
