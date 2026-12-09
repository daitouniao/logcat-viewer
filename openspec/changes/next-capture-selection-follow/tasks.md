# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/next-capture-selection-follow`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支，主工作树 `git status` 保持干净
- [x] 1.2 复核 design 与本 change 一致：D1–D3 无未决问题，决策与 spec delta 无冲突；验证：通读 `design.md`、`specs/next/adb-capture/spec.md` 与 proposal，三者无矛盾

## 2. 视图模型与窗口接线

- [x] 2.1 结果集供给引用守卫：过滤条件刷新时仅在目标供给对象与当前供给不同才赋值更新，相同对象不重复发通知；验证：新增 `CaptureSelectionFollowTests.LiveCountsRefreshDoesNotRaiseProvider`（采集态实时计数刷新后不出现供给属性通知）、`CaptureSelectionFollowTests.ChangedConditionsStillReplaceProvider`（套用不同条件与清除过滤仍替换供给对象，由窗口按既有规则清空选择），且既有 `CaptureFilterBehaviorTests` 用例全过
- [x] 2.2 选择暂停跟随策略：视图模型新增「选择集合变为非空」入口，仅采集进行中把跟随置为关闭；验证：新增 `CaptureSelectionFollowTests.SelectionPausesFollowWhileCapturing`、`CaptureSelectionFollowTests.SelectionOutsideCaptureKeepsFollow`、`CaptureSelectionFollowTests.SelectionWhileStoppingKeepsFollow`
- [x] 2.3 窗口接线：选择集合变更后集合非空时调用 2.2 的入口；选择清空（套用 / 清除过滤、重载）不触发暂停；验证：`dotnet build logcat-next.slnx` 0 警告 0 错误，随后由 3.2 手工核对覆盖

## 3. 集成验证与合入

- [x] 3.1 全量测试与文档口径：运行主仓全量测试（不可用则走 tstrun 反射 runner 并声明口径与已知跳过类别），相对基线无新增失败；同批更新 `docs/TESTING.md` 的用例数与记录；验证：测试输出全绿，文档数字与实测一致
- [x] 3.2 端到端手工核对：真实设备采集 + 过滤生效后选中一条记录，等待多个采集批次，选择保持且可复制 / 查看详情；单击选中后跟随关闭、复选框取消勾选、新行到达时可见首行不变；滚回底部或重新勾选后跟随恢复；套用新条件与清除过滤时选择仍被清空且跟随不自动恢复；无过滤采集视图中选中后等待新批次选择保持；停止并提升后选中行保持；验证：用户确认 trx / 手工测试环境有问题，按指示跳过本项（单元测试已覆盖策略分支）
- [ ] 3.3 wt 合入目标分支：把 `wt/next-capture-selection-follow` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交，`git worktree list` 仍列出该 wt，主工作树干净
