# Tasks

## 1. 准备

- [x] 1.1 worktree 标识：分支 `wt/next-filter-selection-pin`，建在仓库同级 `logcat-wt/next-filter-selection-pin/`；本 change 全部实现与测试在该 worktree 进行
- [x] 1.2 确认与在途 change `next-filter-favorites` 的合入先后，若其未合入则本刀后合入并处理 `MainWindow.axaml.cs` 同文件文本冲突（已确认：其未合入，本刀后合入并处理冲突）

## 2. 过滤状态机与视图模型

- [x] 2.1 `FilterController.ApplyAsync` 入参扩展为（锚点文档行号，行偏移）：开启查询后的待执行滚动目标由「命中所页页首」扩展为——偏移大于 0 时取 `Resolve` 解析出的命中视图行号并携带偏移，偏移为 0 时维持页首现状；空命中时滚动目标按既有空命中口径处理。测试：`FilterStateTests` 新增「选中行锚点滚动目标为命中行号加偏移」「无选中维持页首」「空命中滚动目标与收敛目标为空」用例
- [x] 2.2 `FilterController` 新增取走式选择收敛目标接口（模式对齐 `ConsumeScrollRow`）：命中为空、锚点行被滤掉或套用前无选中时为 null，否则返回钉住的命中视图行号；清除过滤路径同样产出（全量视图精确命中行）。测试：`FilterStateTests` 新增「套用后锚点行被滤掉清空收敛目标（视口仍按平距取前落点）」「清除路径收敛目标为源行对应视图行号」用例
- [x] 2.3 `MainViewModel.ApplyFilterAsync` / `SetMarkedOnlyAsync` / 清除路径透传（锚点，偏移）；`ScrollRequested` 携带偏移；跟随贴底分支优先级保持（互斥保证跟随态无选中，收敛目标自然为空）。测试：`FilterMarkedOnlyTests` 回归 + 新增偏移透传断言
- [x] 2.4 跟随与选择互斥接线：恢复跟随的两条路径（「跟随」开关重新勾选、滚动回底部自动恢复）清空选择集合与锚点；选中动作暂停跟随沿用现状；停止采集提升为文件视图后「跟随」开关复位为未勾选。测试：`CaptureSelectionFollowTests` 同文件扩展——「恢复跟随清空选择」「采集暂停态切换过滤选中收敛钉回」「提升后跟随开关复位」用例

## 3. 窗口协同

- [x] 3.1 `SelectionGesture` 新增「收敛到指定行」操作：选择集合替换为该单行并把锚点指向该行；`Reset` 语义不变。测试：选择手势用例新增收敛操作断言（收敛后 `Contains` 与锚点）
- [x] 3.2 窗口锚点捕获扩展：有选中行时按 `MarkTarget.Resolve` 规则取锚点行并计算视口行偏移，复用现有页缓存换算与「页未就绪回退上次锚点」口径（偏移按 0 退化）；无选中行维持 `CurrentAnchorDocRow` 现状。测试：锚点换算单测（选中行、Ctrl 多选锚点不在选择集、无选中三类）
- [x] 3.3 窗口 `Provider` 变化处理分流：先取选择收敛目标——取到则收敛选择与锚点、按（行号，偏移）定位滚动并 clamp 越界；取不到（文件装载、采集清空、命中为空、无选中）维持 `Reset` 清空。测试：窗口协同用例覆盖「过滤后收敛不清空」「装载后清空」两分支
- [x] 3.4 清除过滤路径走同一分流：选中行恢复全量保持选中并回到原偏移；无选中维持现有锚定定位。测试：新增「清除后选中行回到原屏幕偏移」用例

## 4. 回归与收口

- [x] 4.1 `Next.Tests` 全量：按 docs/TESTING.md 现行基线口径执行，相对基线无新增失败（已知沙箱伪失败类别单独列明）
- [x] 4.2 主树 C# 全量回归（`dotnet test tests/logcat.Tests/logcat.Tests.csproj`，执行方式按 docs/TESTING.md 与既有委托口径），无新增失败
- [x] 4.3 描述面核查：核对两份 README 与 `docs/TESTING.md` changelog 锚点中涉及过滤 / 行选择的描述是否需要同步；涉及则中英文同步更新并附断言
- [x] 4.4 UI 冒烟（用户确认）：选中行存活钉回原偏移、被滤掉清空选择并保持视口位置、无选中行为不变、清除过滤恢复选中与偏移、采集跟随贴底例外、恢复跟随（勾选开关与滚动回底）清空选中、打开新文件清空选择
- [ ] 4.5 wt 合入目标分支 `master`（合入前置：4.1–4.3 完成；`cargo build` + `bash scripts/run-tests-en-us.sh` 与 CI 同口径验证按 AGENTS.md push 规则仅在需要 push 时执行）
