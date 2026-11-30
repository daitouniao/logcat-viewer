# Tasks

## 1. 准备与取证

- [x] 1.1 在独立 worktree 中实施：分支 `wt/next-filter-auto-apply`，路径以 `git worktree list` 定位（apply 开始时创建，禁止在仓库内平铺）；验证：`git worktree list` 显示该分支及其路径
- [x] 1.2 输入法探针：在 next 过滤正文框用中文输入法输入未上屏拼音，记录绑定文本是否变化、是否触发查询；验证：结论写入 `docs/memory/` 当日日志并回填 `design.md` 的 Open Questions，据此决定 4.4 走哪条分支

## 2. 防抖核心（视图模型与调度）

- [x] 2.1 引入可注入调度器与 300 ms 尾沿防抖：五个文本输入属性变化重置计时，到点按当时全部输入生效；默认不排程；验证：`AutoApplyFiresOnceAfterDelay`、`AutoApplyRestartsOnFurtherInput` 通过
- [x] 2.2 显式提交先取消待生效再执行：回车、Esc（含日志区全局 Esc）、级别面板关闭、仅看标记提交；验证：`EnterCancelsPendingAutoApply`、`ExplicitSubmitCancelsPendingAutoApply` 通过
- [x] 2.3 状态变化取消待生效：装载新文件（过滤重置）、过滤入口因采集被禁用、窗口 `Closed`（当前无订阅，需新增）；验证：`ResetCancelsPendingAutoApply`、`FilterDisableCancelsPendingAutoApply` 通过
- [x] 2.4 300 ms 作为单一常量集中定义，测试以假调度器断言该值；验证：`AutoApplyDelayIs300Milliseconds` 通过

## 3. 查询期间可编辑与补生效

- [x] 3.1 拆分可用性：文本输入可用性改为「有文档且未处于采集」，查询进行中仍可编辑；级别入口与「仅看标记」在查询进行中禁用；XAML 中五个文本输入的 `IsEnabled` 改绑新属性；本 change 不实现采集状态，但判定入口不得写死为仅看 `IsFiltering`；验证：`TextInputsEditableWhileFiltering`、`LevelAndMarkedOnlyDisabledWhileFiltering` 通过
- [x] 3.2 查询期间输入只置脏，本次查询结束（成功或失败）后若输入与已生效条件不同则自动补生效一次；进行中回车不发起并发查询；窗口 `ApplyFilterFromInputAsync` 的守卫从 `FilterEnabled` 改为「有文档且未处于采集」；验证：`BusyInputCoalescedAndReapplied`、`BusyEnterDoesNotStartConcurrentQuery`、`FailureReappliesLatestInput` 通过
- [x] 3.3 自动生效与补生效在归一化条件相同时不重建视图，滚动与选择保持；验证：`SameConditionsDoNotRebuildOnAutoApply` 通过

## 4. 窗口接线、焦点与输入法

- [x] 4.1 在 `MainWindow` 创建视图模型处注入基于 `DispatcherTimer` 的调度器（当前没有 App 组合根），并把到点事件接到窗口生效调用、携带当前过滤锚点；验证：手测「输入后约 300 ms 自动命中」，既有回车/Esc 生效路径行为不变
- [x] 4.2 自动路径以 `auto: true` 调生效入口，跳过 `Scroller.Focus()` 与任何显式聚焦分支：自动清空只恢复视图与位置，显式清空仍交回日志区；验证：手测两场景，且自动路径断言不触发显式聚焦分支
- [x] 4.3 级别面板展开期间挂起自动生效，关闭时文本与级别一并提交；拆分可用性后确认查询开始时面板仍按既有联动关闭；验证：手测「面板展开超过 300 ms 不查询、关闭后统一生效」，Esc 关闭仍放弃勾选
- [x] 4.4 按 1.2 结论处理输入法组合期：若组合期会触发，采用 Key 状态法（`Key.ImeProcessed` 的 KeyDown 置组合态、上屏后清除并重新计时）；验证：手测组合中不查询、上屏后约 300 ms 命中

## 5. 集成验证与收口

- [x] 5.1 跑 Next.Tests 全量与主仓 `logcat.slnx` 全量，确认无新增失败（`dotnet test`；环境不可用时按 `docs/TESTING.md` 走 tstrun 并声明口径）
- [x] 5.2 若用例数变化，按 AGENTS §3.4 更新 `docs/TESTING.md` §8 的 Next.Tests 数字（当前 264 口径）
- [x] 5.3 逐条手测本 change 新增场景：停止输入自动生效、连续输入只一次、回车抢先、组合期不生效、面板展开不生效、自动清空不抢焦点、查询失败后补生效、装载取消待生效、采集禁用取消待生效；验证：每条场景有记录
- [x] 5.4 确认文档无需同步：README 过滤章节描述旧壳且本次不改旧壳，next 无独立 README；验证：核对 README 无 next 过滤描述
- [x] 5.5 将 `wt/next-filter-auto-apply` 合入目标分支 `master`（归档前必须关闭）；验证：`git log` 可见该次合入，`git branch --merged master` 含该分支

## Workflow follow-up

- 用户验收通过且明确指示「归档」后，执行 `openspec archive next-filter-auto-apply` 并同批清除该 worktree。
- 本次探索未产出 `openspec/notes/` 文档，归档时无笔记需要移动。
