# Tasks

- [x] 0.1 创建 worktree：分支 `wt/next-filter-busy-retry`（`git worktree add` 需当轮授权），在 `git worktree list` 输出中确认该分支与目录；本条只登记标识，禁写本机绝对路径
- [x] 0.2 基线：在 wt 内构建 next 解决方案并运行 `Next.Tests`，记录基线条数与已知跳过项，与本仓测试口径（`docs/TESTING.md`）一致后再动手（实测 **564/564 通过、0 跳过**，9s；比 TESTING.md 登记的 526 多出的为归档 change 未及登记增量；dll 口径 = 引擎最后提交一致的主树 debug dll，LOGCORE_DLL 指向；TMP/TEMP 重定向 wt 内 .tmp-test-temp）

## 1. 释放时序收口（竞态根源）

- [x] 1.1 red-first：采集态切换等待释放用例——修订/新增「旧实时查询释放**完成**先于开启新查询」断言（既有 `CaptureFilterSwitchTests.ReleasesBeforeOpen` 若只验证调用顺序未验证完成，须升级为可观察完成事件的可注入假源），先确认新用例在现行 fire-and-forget 实现下必红（验证方式：`dotnet test --filter CaptureFilterSwitchTests`）（实际：既有用例为 `CaptureFilterBehaviorTests.ReleasesBeforeOpenAndSingleActive`，升级改名 `ReleaseCompletesBeforeNextOpen`——假 Query 的 Dispose 记入 opener 日志并注入 100ms 释放耗时，断言 Log 顺序 `open1→dispose1→open2`；实测现行实现下必红，集合顺序不符）
- [x] 1.2 实现：`ApplyAsync` 采集态分支等待旧查询释放完成后再开启（`await` 释放任务替代 fire-and-forget），保持 `IsFiltering` 进行中反馈不变；跑 1.1 用例与既有 `CaptureFilterSwitchTests` 全绿（实现为 `OpenAfterPendingRelease` 前置等待登记释放任务；相关用例组 12/12 绿）
- [x] 1.3 pending-release：`Clear` / `Reset` 保持同步签名与既有行为，仅把释放任务登记为「待释放」；red-first 用例——采集态清除后立即套用新条件，`ApplyAsync` 开启前等待待释放任务完成（假源注入可观察完成时序），先确认现行 fire-and-forget 下必红；`MainWindow` / `MainViewModel` / 既有清除相关测试（`FilterStateTests`、`MainViewModelMarkedOnlyTests`、`StatsGateTests`）零改动（验证方式：新用例 + 既有清除/装载用例全绿）（新增 `CaptureFilterBehaviorTests.ClearPendingReleaseAwaitedByNextOpen`，`Clear` 登记 `_pendingRelease`、`Reset` 丢弃登记；12/12 绿，UI 层与既有测试零改动）
- [x] 1.4 `Reset` 保持 fire-and-forget 不收口：补用例锁定现状（装载新文件路径不被释放等待拖慢、晚到旧查询释放按代次丢弃），确认本组改动未波及 `Reset`（验证方式：`dotnet test --filter "FullyQualifiedName~FilterController"` 全绿）（`Reset` 丢弃登记 + fire-and-forget 释放落地；重试中被顶替的晚到丢弃由 `BusyRetryAbandonedWhenResetSupersedes` 锁定；全量 574/574 绿）

## 2. BUSY 重试与静默分流（错误通道）

- [x] 2.1 red-first：采集态开启遇 `BUSY` 自动重试用例——可注入假 `open` 首次抛 `LogcoreException(BUSY)`、第二次成功，断言最终进入命中视图、全程 `HasError` 不置位、重试期间 `IsFiltering` 保持 true（验证方式：新用例必红）（`CaptureFilterBehaviorTests.BusyRetriedSilentlyUntilSuccess`，实测必红）
- [x] 2.2 red-first：重试耗尽静默回落用例——假 open 持续抛 `BUSY` 超过预算，断言视图回落全量采集视图（`View=null`、命中数清零）、`HasError` 不置位、消息区恢复采集状态、输入保留（验证方式：新用例必红）（`BusyExhaustedFallsBackSilently` + `SilentFallbackRestoresCaptureStatus`（VM 层，新增 `SetStatusForTest` seam 模拟采集消息键），实测必红）
- [x] 2.3 red-first：生命周期码不重试直接静默回落用例——假 open 抛 `STOPPED` / `CLOSED` / `FAILED` / `HANDLE_INVALID` / `INVALID_STATE`，断言重试次数为零、`HasError` 不置位、消息区恢复采集状态（验证方式：新用例必红）（`LifecycleFailureFallsBackSilentlyWithoutRetry` Theory 五码，实测必红）
- [x] 2.4 实现重试循环与白名单分流：仅采集态生效，触发码 `BUSY`，预算 3 次尝试、间隔 30ms（常数），每次重试前核查 `_version` 守卫（晚到丢弃口径）；分流实现口径为「采集态引擎码 `MapErrorKey` 返回 null 即静默、有条目即提示，宿主侧非引擎异常走通用文案不静默」（与文案表单一来源，不建平行码集合）；跑 2.1–2.3 全绿（采集过滤组 21/21）
- [x] 2.5 version 守卫回归：重试进行中触发 `Reset`（装载新文件），晚到结果丢弃且不触碰新视图（验证方式：新增/修订用例 + 既有 `D6` 晚到丢弃用例全绿）（`BusyRetryAbandonedWhenResetSupersedes`：OnOpen 首次发起时 Reset，断言 Opens=1 未重试、action=Busy、HasError=false）
- [x] 2.6 文件视图行为回归：文件视图开启失败不重试、错误提示路径与既有文案不变（`INVALID_ARG` 红框、`INTERNAL`/`IO_ERROR` 文案、未识别码通用「过滤失败」限定文件视图），跑既有失败提示用例全绿（验证方式：`dotnet test --filter "FullyQualifiedName~Filter"` 无新增失败）（Next.Tests 全量 574/574，基线 564 + 新增 10，0 跳过）

## 3. 描述面核查与集成验证

- [x] 3.1 描述面核查：通读 `README.md` / `README.zh-CN.md` 过滤相关段落与源码注释中「采集态切换失败提示」类表述，与本 change 行为（静默回落）一致，不一致处同步修订；`docs/FEATURES.md` 不更新（已停止维护）（验证方式：grep 过滤失败/采集过滤关键词逐处核对，清单记入汇报）（核查清单：①README.zh-CN.md:67「采集与过滤/导出互斥」描述串行访问机制，与静态回落行为无冲突，不改；②README.md 无相关表述；③`FilterController.LiveMode` 类注释、`ErrorReasonKey` 注释、`MainViewModel.FilterErrorText` 注释三处同步修订为本 change 口径；文案表零改动，无新增死文案）
- [x] 3.2 全量验证：在 wt 内跑 `Next.Tests` 全量与 en-US 全量（口径见 `docs/TESTING.md`），无新增失败；构建 0 警告 0 错误（验证方式：测试汇总输出）（实测：Next.Tests **574/574**（0 跳过）、主仓 en-US **932/932**（0 跳过，wt 内跑无沙箱伪失败）；构建警告仅既有 CS0618×6 与 xunit 分析器既有项，本 change 零新增）
- [x] 3.3 `openspec validate next-filter-busy-retry --strict` 通过（验证方式：命令退出码 0）
- [x] 3.4 wt 合入目标分支：`git merge wt/next-filter-busy-retry` 合入 `master`（commit 16cf635，Fast-forward），合入后已确认无新增失败（归档前置条件，已关闭）

## Workflow follow-up

- 用户验收通过且 tasks 全部关闭后再请求归档；归档时同批清除该 change 的 worktree。
- 本 change 不涉及 `mcp/` 与引擎，无 §2.7 部署义务。
