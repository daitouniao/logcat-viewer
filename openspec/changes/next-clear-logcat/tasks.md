# Tasks

- [x] 0.1 创建 worktree：分支 `wt/next-clear-logcat`（`git worktree add` 需当轮授权），在 `git worktree list` 输出中确认该分支与目录；本条只登记标识，禁写本机绝对路径
- [x] 0.2 基线：在 wt 内构建 next 解决方案并运行 `Next.Tests`，记录基线条数与已知跳过项，与 `docs/TESTING.md` 记录一致后再动手；确认 `next-capture-live-filter` 的「开始采集清空过滤」是否已落地（未落地则 3.x 需同批实现过滤清除，见 design 顺序风险条目）

## 1. 编排核心：采集中清空 = 丢弃重开

- [x] 1.1 red-first：采集中清空编排顺序用例——先取消取流、再关闭采集源（Close 而非 Stop/Promote）、再清设备缓冲、最后走开始采集路径重开（`CaptureClearTests.OrderStopsThenClosesThenClearsThenRestarts`、`CaptureClearTests.UsesCloseNotPromote`）
- [x] 1.2 实现 `CaptureController` 丢弃重开分支：复用既有启动路径重开会话，重开完成发布与开始采集一致的状态与事件（`CaptureClearTests.RestartReusesStartPath`）
- [x] 1.3 间隙口径：取流停止后旧会话不再发布任何行事件，重开后行数从零起算（`CaptureClearTests.NoRowsAfterStreamStop`、`CaptureClearTests.RowCountRestartsFromZero`）

## 2. 失败口径

- [x] 2.1 停流阶段失败：内容未丢弃，按既有掉线收尾提升为文件视图并提示清空未完成，不尝试重开（`CaptureClearFailureTests.StopPhaseFailsKeepsContentAndPromotes`）
- [x] 2.2 关闭点划界：关闭后清缓冲失败不影响重开并如实提示；重开失败回未打开状态（`CaptureClearFailureTests.ClearBufferFailureKeepsCapture`、`CaptureClearFailureTests.RestartFailureReturnsToIdle`）
- [x] 2.3 丢弃不可恢复：关闭及其后的失败分支不出现指向旧采集内容的视图与产物（`CaptureClearFailureTests.NoStaleViewAfterFailure`）

## 3. UI 门控与反馈

- [x] 3.1 门控放宽：`CanClearLog` 改为「有设备 && 非 Stopping && 非重开受理中」，Idle 与 Running 均可用；重开受理期间第二次点击无效（`ClearGateTests.EnabledWhileCapturing`、`ClearGateTests.DisabledWhileStopping`、`ClearGateTests.DisabledWhileRestarting`）
- [x] 3.2 采集态确认交互：确认后走编排、取消后零副作用（不停流、不关闭、不清缓冲、内容不变），非采集态不弹确认（`CaptureClearConfirmTests.ConfirmStartsOrchestration`、`CaptureClearConfirmTests.CancelHasNoEffect`、`CaptureClearConfirmTests.NoDialogWithoutCapture`）
- [x] 3.3 视图重置口径：重开后视图为全量采集视图、跟随恢复、过滤条件与输入清除（依赖 `next-capture-live-filter` 落地则复用其用例口径，否则本条同批实现）（`CaptureClearTests.RestartResetsViewAndClearsFilter`）
- [x] 3.4 文案：确认对话框（含"将丢弃已采集内容"提示）与采集态清空成功/失败反馈的 zh/en 键，运行时切换即时刷新（`ClearLogLocalizationTests.ZhEnKeysPresent`、`ClearLogLocalizationTests.RuntimeSwitch`）
- [x] 3.5 界面构建：按钮可用性绑定与确认对话框在采集态按预期生效，构建通过并手工核对各入口状态

## 4. 集成验证与收尾

- [x] 4.1 在 wt 内跑 `Next.Tests` 全量、主仓测试与 en-US 全量（口径见 `docs/TESTING.md`），无新增失败；构建 0 警告 0 错误
- [x] 4.2 `docs/TESTING.md` 的用例数联动更新；核查 README 功能清单与源码中「采集期间清空禁用」类注释、zh/en 文案，描述与实现一致
- [x] 4.3 `openspec validate next-clear-logcat --strict` 通过
- [ ] 4.4 wt 合入目标分支：`git merge wt/next-clear-logcat` 合入 `master`，合入后在主树重跑全量确认无新增失败（归档前置条件，归档前勾选关闭）

## Workflow follow-up

- 用户验收通过且 tasks 全部关闭后再请求归档；归档时同批清除该 change 的 worktree。
