# Tasks

- [x] 0.1 创建 worktree：分支 `wt/next-capture-live-filter`（`git worktree add` 需当轮授权），在 `git worktree list` 输出中确认该分支与目录；本条只登记标识，禁写本机绝对路径
- [x] 0.2 基线：在 wt 内构建 next 解决方案并运行 `Next.Tests`，记录基线条数与已知跳过项，与 `docs/TESTING.md` 记录一致后再动手

## 1. 互操作层：事件解析与采集刷新

- [x] 1.1 red-first：事件解析补 `filter_appended` 用例——命中新增数、命中总数、文档总行数三字段正确，未知类型仍被忽略；先确认新用例必红（`LogcoreEventTests.FilterAppendedFields`、`LogcoreEventTests.UnknownTypeIgnored`）
- [x] 1.2 实现事件解析分支，跑 `LogcoreEventTests` 全绿
- [x] 1.3 采集刷新轮询事件：每批刷新轮询一次事件流，消费 `appended` 与 `filter_appended`；用假会话验证每批取空队列、命中计数来自事件（`CaptureEventPollingTests.PollsEachBatch`、`CaptureEventPollingTests.FilterAppendedUpdatesHits`）
- [x] 1.4 采集刷新行数分支：过滤激活时视图行数取命中数，未激活取文档行数，覆盖采集中与提升完成两处（`CaptureRowCountBranchTests.FilteredUsesHits`、`CaptureRowCountBranchTests.UnfilteredUsesDocRows`）

## 2. 过滤控制器：采集态切换与防抖

- [x] 2.1 red-first：采集态切换顺序用例——先释放旧实时查询再开启新查询、同一时刻只有一个活动结果集、失败回到全量采集视图；先确认新用例必红（`CaptureFilterSwitchTests.ReleasesBeforeOpen`、`CaptureFilterSwitchTests.SingleActiveResult`、`CaptureFilterSwitchTests.FailureFallsBackToFull`）
- [x] 2.2 实现采集态 release-then-open 分支与切换进行中状态，跑第 2.1 组全绿
- [x] 2.3 采集态防抖：固定约 1 秒、回车立即生效并取消待生效、回填期间到期只补一次（`CaptureFilterDebounceTests.UsesLongerDelay`、`CaptureFilterDebounceTests.EnterBypassesDelay`、`CaptureFilterDebounceTests.CoalescesWhileFiltering`）
- [x] 2.4 生命周期清理：开始采集清空过滤与待生效、进入停止收尾取消待生效、零行停止重置过滤、停止等待在途切换完成（`CaptureFilterLifecycleTests.StartClearsFilter`、`CaptureFilterLifecycleTests.StoppingCancelsPending`、`CaptureFilterLifecycleTests.EmptyStopResetsFilter`、`CaptureFilterLifecycleTests.StopWaitsForInFlightSwitch`）
- [x] 2.5 旧事件排空：释放旧实时查询后先轮询丢弃残留事件再开启新查询，避免旧条件计数污染新结果（`CaptureFilterSwitchTests.DrainsStaleEventsBeforeOpen`）

## 3. 命中视图供给：结果集增长

- [x] 3.1 red-first：命中增长后可继续取尾部页（前向终止被清除）、已缓存页保持有效、文档行数更新后任意跳转仍正确；先确认新用例必红（`FilterPageProviderLiveTests.TailFetchableAfterGrowth`、`FilterPageProviderLiveTests.CachedPagesStayValid`、`FilterPageProviderLiveTests.DocRowsUpdatedForJump`）
- [x] 3.2 实现命中数与文档行数可更新及增长通知，跑第 3.1 组与既有 `FilterPageProviderTests` 全绿

## 4. 界面门控、跟随与文案

- [x] 4.1 门控：采集中放行过滤输入；启动中与停止收尾禁用；标记、「仅看标记」与另存为维持禁用（`CaptureFilterGateTests.EnabledWhileCapturing`、`CaptureFilterGateTests.DisabledWhileStarting`、`CaptureFilterGateTests.DisabledWhileStopping`）
- [x] 4.2 跟随与锚定：跟随态过滤生效跳尾并保持跟随、暂停态按锚点不动、新命中贴底、无命中不滚动、无命中保持跟随且首个命中跳尾（`CaptureFilterFollowTests.FollowJumpsToTail`、`CaptureFilterFollowTests.PausedKeepsViewport`、`CaptureFilterFollowTests.NewHitsStickToBottom`、`CaptureFilterFollowTests.NoHitsNoScroll`、`CaptureFilterFollowTests.EmptyResultKeepsFollow`）
- [x] 4.3 清除位置恢复：采集态清除过滤，跟随态贴底继续跟随、暂停态按命中首行源行号在全量视图锚定（`CaptureFilterClearTests.FollowClearsToTail`、`CaptureFilterClearTests.PausedAnchorsToHitSourceRow`）
- [x] 4.4 文案与状态：新增过滤进行中、切换失败与提示文案的 zh/en 键，运行时切换即时刷新；采集态切换进行中计数区留空（`CaptureFilterLocalizationTests.ZhEnKeysPresent`、`CaptureFilterLocalizationTests.RuntimeSwitch`、`CaptureFilterStatusTests.PendingSwitchClearsCounters`）
- [x] 4.5 界面构建：过滤行绑定与可用性在采集态按预期生效，构建通过并手工核对各入口状态
- [x] 4.6 选择保持：命中或采集追加不清空选择与锚点，过滤生效或清除才清空（`CaptureSelectionTests.AppendKeepsSelection`、`CaptureSelectionTests.ReplaceClearsSelection`）

## 5. 停止、提升与异常收尾

- [x] 5.1 提升后保留过滤条件与已累计命中结果可读且不再增长；改条件走文件查询路径（`CaptureFilterPromoteTests.KeepsResultAfterPromote`、`CaptureFilterPromoteTests.ChangeUsesFileQuery`）
- [x] 5.2 掉线：自动收尾后过滤结果与提升后的文件视图一致（`CaptureFilterFailureTests.DeviceLostConsistent`）
- [x] 5.3 落盘失败兜底：复制成功后清空过滤与命中视图再打开，不重放旧条件（`CaptureFilterFailureTests.DiskFailureClearsFilter`）
- [x] 5.4 另存为：过滤生效时保存完整采集内容而非命中视图，保存后过滤状态不变（`CaptureSaveAsTests.FilterActiveSavesFullContent`）
- [x] 5.5 长采集事件不积累：模拟多批刷新后事件队列为空且命中计数连续（`CaptureEventPollingTests.NoBacklogAfterManyBatches`）

## 6. 集成验证与收尾

- [x] 6.1 在 wt 内跑 `Next.Tests` 全量、主仓测试与 en-US 全量（口径见 `docs/TESTING.md`），无新增失败；构建 0 警告 0 错误
- [x] 6.2 `docs/TESTING.md` 的用例数与覆盖率数字联动更新；核查 README 功能清单与源码中「采集期过滤禁用 / 随后续 change 接入」类注释、zh/en 文案，描述与实现一致
- [x] 6.3 `openspec validate next-capture-live-filter --strict` 通过
- [x] 6.4 wt 合入目标分支：`git merge wt/next-capture-live-filter` 合入 `master`，合入后在主树重跑全量确认无新增失败（归档前置条件，归档前勾选关闭）

## Workflow follow-up

- 用户验收通过且 tasks 全部关闭后再请求归档；归档时同批清除该 change 的 worktree。
