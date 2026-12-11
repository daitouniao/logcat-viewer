# Tasks

## 1. 前置与实施位置

- [x] 1.1 在主工作树直接实施本 change（用户当轮指定不使用 worktree），无 wt 分支；目标分支 `master`；验证：改动落在主工作树，`git worktree list` 无本 change 专属条目
- [x] 1.2 复核 design 与本 change 一致：D1–D11 无「待拍」标记、无未决问题；验证：通读 `design.md`，决策与 `specs/next/log-row-menu/spec.md` 无冲突
- [x] 1.3 复核交付基线：`openspec validate next-row-context-menu --strict` 通过；验证：validate 输出无 ERROR 与警告

## 2. 取值判定与状态查询（纯逻辑）

- [x] 2.1 目标行取值判定（无 UI 依赖）：按记录输出 tag / PID / TID 三个过滤动作各自的可用性与取值——标签非空、进程 / 线程号非负；验证：`RowMenuTargetTests.TagRequiresNonEmpty`、`PidTidRequireNonNegative`、`NegativePidHidesItem`
- [x] 2.2 菜单项组成纯逻辑：按目标行取值与门控标志输出有序菜单项描述（复制两项、分隔、三个过滤项、分隔、标记切换、详情），取值缺失的项不出现、门控禁用项置灰、分隔符只在两侧有项时出现；验证：`RowMenuLayoutTests.OrderIsStable`、`HiddenItemsWhenValueMissing`、`DisabledItemsFollowGates`、`MarkLabelFollowsMarkState`、`NoDanglingSeparators`、`CopyLabelsCarrySelectionCount`、`CopyDisabledWithoutSelection`
- [x] 2.3 标记状态只读查询入口：视图模型暴露与画布同口径的标记状态查询（存储优先、页标记兜底）；验证：`MainViewModelMarkTests.MenuSeesMarkStateFromStore`、`MenuFallsBackToPageFlagWhenStoreUnavailable`

## 3. 菜单接线与文案

- [x] 3.1 右键目标行与打开时重建：指针按压记录右键位置（右 / 中键仍不参与选择），菜单打开时按该位置命中行并重建菜单项；命中留白只放两项复制；命中行但记录未就绪时不打开；键盘唤出按锚点 → 选择集首行 → 视口首行取目标行，取不到则不打开；验证：`RowMenuLayoutTests.KeyboardTargetFallsBackToViewportTop`（交互手工核对归 4.2）
- [x] 3.2 过滤动作接线：三个动作把取值整段替换进对应维度并清除该维度排除开关（Tag 走选项排除位，PID / TID 走各自布尔），保留组合方式、大小写、其余条件与「仅看标记」，沿用防抖自动生效；动作后焦点留在日志区；验证：`RowMenuLayoutTests.FilterActionClearsExclude`、`FilterActionKeepsOptions`、`FilterActionKeepsOtherConditions`（等值不重复查询与采集期可用手工核对归 4.2）
- [x] 3.3 标记切换接线：文案随目标行标记状态，执行走既有按源文件行号切换通道与反馈；不可用置灰；验证：`RowMenuLayoutTests.MarkLabelFollowsMarkState`（过滤视图按源行号标记手工核对归 4.2）
- [x] 3.4 查看完整记录接线：复用双击非行号列的窗口构造与上下文降级逻辑，只用已渲染记录；验证：与双击同入口同构造（`OpenRecordDetailAsync`），手工核对归 4.2
- [x] 3.5 双语文案：中文与英文目录同步新增按此 tag / PID / TID 过滤（含取值占位）、标记、取消标记、查看完整记录，以及带行数占位的两项复制文案；验证：`LocalizationTests.KeySetsMatch`、`NoEmptyTranslations`、`RowMenuKeysExistInBothLanguages` 通过

## 4. 集成验证、文档同步与合入

- [x] 4.1 全量测试：运行 `dotnet test`（跑 `Next.Tests` 前把 `TEMP` / `TMP` 指向仓库内目录；收尾挂死按 `docs/TESTING.md` §3.6 口径处理——排除 `FileProxyIntegrationTests` 或看 trx 后强杀），相对基线无新增失败；同批更新 `docs/TESTING.md` 的用例数与记录（885 → 905；主仓 `tests/logcat.Tests` 基线 932 不变，README 徽章与当前版本行不联动）；验证：`900/900`（排除 5 条代理集成）+ 上一轮含全量 5 条通过，文档数字与实测一致
- [ ] 4.2 端到端手工核对：三种源形态（logcat threadtime、DLT 无标签行、留白区域）逐项核对菜单项出现与否；无选中行时复制项显示 0 行并置灰；行号列右键与其他列一致；记录未就绪不弹菜单；过滤动作结果集正确、排除开关被清除且其余条件不变；标记 / 取消标记与计数同步；详情窗口与双击一致；语言切换到英文后菜单文案与取值正确；验证：手工逐条核对并记录结果
- [x] 4.3 文档同步：把 `openspec/notes/2026-12-06-NEXT-ALIGNMENT-GAP.md` 的 A5 更新为「在途 change `next-row-context-menu`（范围含 tag / PID / TID + 标记 + 详情，不含分钟）」，并修正已陈旧的 A8（`next-filter-favorites` 已归档，标为已落地）；核查 README 与 README.zh-CN 的右键菜单条目与本 change 范围的差异，结论记入验收记录（README 属活文档，文案改动随打 tag 进行，本 change 不改）；验证：笔记两处状态与归档事实一致，README 核查结论见本次汇报
- [ ] 4.4 合入目标分支：在主工作树 `master` 上提交本 change 实现（commit 需当轮授权）；验证：`git log` 在 `master` 上可见本 change 提交，主工作树干净，无 wt 分支需清除

## Workflow follow-up

- 用户验收通过后按项目流程归档本 change（本 change 无 worktree，归档时不涉及 wt 清除）。
