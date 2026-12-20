# Tasks

## 0. 实施前置

- [x] 0.1 在**主工作树直接实施**（用户当轮明确指令：不使用 worktree，覆盖常规 apply 约定），不建 `wt/` 分支；实施前确认主工作树无与本 change 无关的意外改动、`dotnet build logcat-next/Next.App -c Release` 与 `cargo test -p logcore` 基线可跑（验证：`git status` 只看得到本 change 产物与已知无关改动，两侧构建与基线测试通过）

## 1. core 放开采集查询的时间区间条件

- [x] 1.1 `crates/core/src/source.rs` 的 `open_live_query` 删除 `timeRange` 拒绝分支，保留 `markedOnly` 拒绝与 `FilterExpr::compile` 的格式 / 起止校验（验证：`crates/core/src/source_tests.rs` 把 `time_range_filter_live_query_rejected` 改为 `time_range_filter_live_query_supported`，断言携带时间区间的查询建立成功且回填结果只含闭区间内的行）
- [x] 1.2 覆盖增量与组合语义：新批次按时间区间追加、时间区间与正文条件组合、非法或起止颠倒的 `timeRange` 仍按参数错误拒绝（验证：新增 `live_filter_time_range_applies_to_new_batches`、`live_filter_time_range_with_message_combination`、`live_filter_time_range_invalid_rejected`，既有 `live_filter_rejects_marked_only` 保持通过；`cargo test -p logcore_core --lib -- time_range` 31 passed）

## 2. 设置层过滤快照键面与容错

- [x] 2.1 `NextSettings` 增 `FilterByFormat`（格式 → 快照，字段见 design D1），`JsonNextSettingsStore.Load` 字段级容错（非对象整节作废、单格式条目非法只丢该条目、未知维度忽略、缺键按未设置），`Save` 只写已识别键且 schema 版本仍为 1（验证：`Next.Tests` 新增 `FilterSnapshotSettingsTests`，覆盖缺键、整节损坏、单条目损坏、未知维度忽略与保存不回写未知键）
- [x] 2.2 `NextSettingsService` 增 `FilterStateFor(format)` / `SetFilterState(format, snapshot)`，经 `Persist()` 整体落盘，不覆盖既有十三类设置项（验证：`Next.Tests` 新增 `FilterStateIsolationTests`，断言十四类设置交替修改后同时保留）

## 3. 过滤控制层的快照采集与回填

- [x] 3.1 `FilterController` 增快照出口：从最近一次成功生效的条件与输入原文构建快照（含匹配选项、排除开关与「仅看标记」），未提交的编辑不进入快照；清除后产出空快照（验证：`Next.Tests` 新增 `FilterSnapshotCaptureTests`，断言生效后快照字段、未回车输入不入快照、清除后为空）
- [x] 3.2 `FilterController` 增回填入口：按快照写回输入与开关后走既有 `ApplyAsync`，复用维度裁剪与空条件回落（验证：`Next.Tests` 新增 `FilterSnapshotRestoreTests`，断言回填后用同一快照再次生效结果一致、被裁剪维度不参与判定、空快照回到全量且计数区留空）

## 4. 宿主在装载、重载与采集路径上的恢复接线

- [x] 4.1 文件视图：装载完成回调在 `ApplyColumnSet`、provider 与 `SetMarks` 之后调用 `RestoreFilterForFormat(_sourceFormat)`；`ResetForLoad()` 仍清空内存态（验证：`Next.Tests` 新增 `FilterStateCarryoverTests.FilterState_RestoredAfterLoadingAnotherFile`，断言输入、级别与命中行按快照恢复且计数区显示命中数）
- [x] 4.2 格式隔离与裁剪：DLT 与 logcat 各自恢复，DLT 文档不呈现 PID / Tag 条件，logcat 文档不呈现 ECU 条件（验证：`FilterStateCarryoverTests.FilterState_PerFormatSnapshotsAreIsolated`、`FilterState_DimensionPrunedByColumnSet`）
- [x] 4.3 采集路径：`AttachCaptureView` 在列集与标记源就绪后恢复 logcat 快照并置 `LiveMode`；`FinishStopFailedAsync` 兜底在设置 provider 后恢复；F5 / 外部变更重载复用装载路径（验证：`FilterStateCarryoverTests.FilterState_RestoredOnCaptureStart`、`FilterState_RestoredAfterFallbackCopy`、`FilterRestoredAfterF5Reload`；采集视图就绪入口经测试 seam `RestoreFilterForFormatForTest` 断言）
- [x] 4.4 「清空日志」重开：重开受理成功、视图就绪后按快照恢复过滤与「仅看标记」，行号从零计数（验证：`FilterStateCarryoverTests.FilterState_RestoredAfterClearAndRecapture`，复用 `AttachCaptureView` 的同一恢复入口）
- [x] 4.5 重启恢复、清除不恢复与损坏降级：设置文件缺失 / 损坏快照时按未设置过滤处理，不阻断装载、不弹错误；显式清除后快照为空，后续装载不再恢复（验证：`FilterStateCarryoverTests.FilterState_RestoredAcrossRestart`、`FilterState_ExplicitClearDropsSnapshot`、`FilterState_CorruptSnapshotFallsBackToUnfiltered`）

## 5. 采集期时间区间入口放开

- [x] 5.1 宿主侧解除采集态禁用：`MainWindow.SyncAdvancedPanel` 中 `_advancedFromBox` / `_advancedToBox` 的 `IsEnabled = !capturing` 改为随文档可用性判断（去掉采集限制），自动生效路径不再跳过该维度，进入采集时按快照保留（验证：`Next.Tests` 新增 `CaptureTimeRangeTests`，断言采集中入口可用（`FilterEnabled` / `TextFilterEnabled`）、条件生效后载荷携带区间、采集开始后条件保留）
- [x] 5.2 采集增量按同一区间判定（验证：`CaptureTimeRangeTests.NewPublishedRowsJudgedByTimeRange`，断言每次实时查询载荷都携带区间，新发布批次由引擎按同一区间判定；引擎侧 `live_filter_time_range_applies_to_new_batches` 覆盖增量）

## 6. 采集期「仅看标记」宿主叠加

- [x] 6.1 采集态构造判定条件时剔除 `markedOnly`，关键词、结构化条件与时间区间照常下推（验证：`Next.Tests` 新增 `CaptureMarkedOnlyTests.MarkedOnly_NotPassedToLiveQuery`，断言引擎调用条件不含该字段且查询成功）
- [x] 6.2 实现交集视图：按 `IMarkStore` 枚举标记行并用实时结果集按文档行号定位判定，交集按文档行号升序包装实时结果集（行数、取页、定位、页内 `Ord`/`DocRow` 口径见 design D5）（验证：`CaptureMarkedOnlyTests.MarkedOnly_ShowsIntersectionOnly`、`MarkedOnly_PagingAndLocateUseIntersectionOrder`、`MarkedOnly_IntersectionRowsKeepDocRow`）
- [x] 6.3 增量与标记变化的实时反映：`filter_appended` 只复检新增水位之后的标记行；打标 / 取消即时增删交集项与命中数，无需重新判定关键词（验证：`CaptureMarkedOnlyTests.MarkedOnly_AppendedHitsJoinWhenMarked`、`MarkedOnly_MarkToggleUpdatesViewImmediately`）
- [x] 6.4 开关切换语义与入口可用性：`MarkedOnlyEnabled` 去掉采集期限制（保留导出中禁用），删除采集期禁用提示；开启时以最低成本建立命中集（无其他条件时用空条件实时查询）再求交，关闭时释放叠加回到引擎命中视图，切换关键词条件时交集重建（验证：`CaptureMarkedOnlyTests.MarkedOnly_ToggleBuildsAndReleasesOverlay`、`MarkedOnly_KeywordSwitchRebuildsIntersection`、`MarkedOnly_EnabledWhileCapturing`；`CaptureAvailabilityTests` 同步改口径）
- [x] 6.5 跟随与空集：交集非空时跟随末条命中；交集为空时列表纯空白、命中数 0，源无任何标记行时给「无标记」提示且开关保持开启（验证：`CaptureMarkedOnlyTests.MarkedOnly_FollowsLastHit`、`MarkedOnly_EmptyIntersectionKeepsToggle`；提示文案断言见 `FilterStatusHintTests`）
- [x] 6.6 「仅看标记」随快照写入并在切换文档 / 重启 / 采集重开后恢复，目标文档无标记时开关保持并提示（验证：`MarkedOnlySnapshotTests.MarkedOnly_IncludedInCapturedSnapshot`、`MarkedOnly_RestoredFromSnapshot`、`MarkedOnly_NoMarksKeepsToggleWithHint`）

## 7. Esc 不再清除过滤

- [x] 7.1 `MainWindow` 过滤区 Esc 处理只保留「焦点在非空条件输入框时清空该输入并按其余条件重新生效」，删去日志区与空条件框上调用清除的路径；面板 Esc 放弃本次修改、输入法 Esc 取消候选保持不变（验证：`Next.Tests` 新增 `EscDoesNotClearFilterTests`，按源码接线守卫断言日志区与空条件框 Esc 不调用清除、非空条件框只清该输入，面板 Esc 仍放弃修改）
- [x] 7.2 Esc 不清空快照：日志区 / 空条件框 Esc 后该格式快照与恢复行为不变，清除仍只由「清空全部条件后回车」触发并写空快照（验证：`EscDoesNotClearFilterTests.EscKeepsSnapshotAndRestoreBehavior`、`ExplicitClearStillWipesSnapshot`）

## 8. 状态栏提示与文案

- [x] 8.1 命中数为 0 时消息区显示「当前过滤无命中」（不引导按键清除），采集态同样给出该提示，计数区与消息区优先级按 design D6（验证：`Next.Tests` 新增 `FilterStatusHintTests.ZeroHitsShowsHintWithoutEsc`、`CaptureZeroHitsShowsHint`、`CopyFeedbackStillWinsOverHint`、`MarkedOnlyNoMarksShowsOwnHint`）
- [x] 8.2 `Assets/Strings.zh-CN.json` 与 `Strings.en.json` 成对新增 `Status.FilterNoHits` 与 `Status.MarkedOnlyNoMarks`，`LocalizationTests` 补键集合与中英断言（验证：`LocalizationTests.FilterHintKeysExistInBothLanguages` 中英双语断言，Next 全量 1099/1099 通过）

## 9. 集成验证

- [x] 9.1 按 `docs/TESTING.md` 口径跑 `crates/core` 串行 UT、`logcat-next/Next.Tests` Release 与 en-US 双语回归，核对相对基线无新增失败（验证：core `--test-threads=1` 1174 passed / 0 failed / 2 ignored；Next.Tests 1099/1099；`scripts/run-tests-en-us.sh` 954/954。沙箱内 `%TEMP%` 权限会触发 `TempRootResolveTests` 伪失败，需把 TMP/TEMP 指到仓库内目录后复跑）
- [x] 9.2 数字联动：按跑出的新用例数同批更新 `docs/TESTING.md` 的 next 面用例数与双 README 的徽章 / 状态行 / 结构段，不留过期数字（验证：`docs/TESTING.md` next 面改 1099（含 §8 基线日期）；双 README 数字对应旧 viewer 954 面，本轮未变，无需改动）
- [x] 9.3 复核对外描述面：应用内提示与注释同批更新、README 功能性内容不涉及，逐项核对无描述漂移（验证：`openspec validate next-filter-state-carryover` 零错误（仅余基线同类长文本警告），文案键与提示断言在位）

## 10. 合入

- [x] 10.1 主工作树直接实施（不使用 worktree，用户当轮指令），合入目标分支 `master` 的过程收敛为一次提交（验证：`git log` 可见本 change 的提交；归档前须完成提交，且遵守「git 写操作需当轮授权」）

## Workflow follow-up

- 经用户评审与验收通过后再执行归档；归档时同批将关联探索笔记移入 `openspec/notes/archive/`（如已落档），并清除 worktree。
