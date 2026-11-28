# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/next-log-columns`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支，主工作树 `git status` 保持干净
- [x] 1.2 复核 design 与 specs 一致：默认宽度、最小宽度、拖动限位、窄窗裁剪、持久化键面均已拍板，无 Open Questions；验证：通读 `design.md` 与两份 delta spec，无冲突

## 2. 列宽布局与表头交互

- [x] 2.1 新增无 UI 依赖的列宽布局逻辑：默认宽度、最小宽度、起点前缀和、拖动限位、容错归一化；验证：`ColumnLayoutTests.DefaultStartsArePrefixSums`、`DragClampsToMinWidth`、`DragStopsBeforeMessageBelowMin`、`OnlyLeftColumnChangesOnDrag`、`MessageWidthNeverNegative`、`PositiveWidthsBelowMinAreClamped`、`InvalidStoredWidthsFallBackToDefaults`
- [x] 2.2 画布与表头改为共用同一份布局起点，移除静态列起点作为唯一来源；验证：`ColumnLayoutTests.StartsFollowPrefixSumsAfterDrag`，表头 7 个标签与画布绘制列起点一致，且未打开文件时表头仍按同一布局定位（手工对齐检查）
- [x] 2.3 表头增加 6 条分隔线命中区与 1 DIP 分隔线，支持指针捕获、仅主按钮、悬停 `Accent` 高亮、拖动中实时重排与重绘；验证：手工逐条拖动 6 个分隔线、悬停高亮、双击分隔线不改变列宽，表头与数据列始终对齐，`LocalizationTests` 全过（不新增文案键）
- [x] 2.4 拖动限位与窗口行为：前 6 列受最小宽度约束，Message 保底最小宽；未打开文件时也可拖动并保持；窗口变窄不自动压缩、不改写已保存值，右侧列直接裁剪，窗口恢复后按保存值呈现；验证：手工缩窗到小于列宽总和再恢复，列宽与保存值一致、无错位；空列表拖动后打开文件仍生效
- [x] 2.5 拖动列宽不改变查看状态：可见首行、滚动位置与选择集合保持不变，拖动结束后焦点回到日志区；验证：滚到文件中部并选中若干行后拖动分隔线，位置与选中不变，随后 Ctrl+C / End 立即可用，既有 `SelectionTests` 全过

## 3. 设置层与持久化

- [x] 3.1 设置模型与 JSON 存储增加可选列宽记录（6 个整数），读取保留原始值、保存按白名单写入；验证：`SettingsStoreTests.RoundTripsColumnWidths`、`SavePreservesLanguageThemeRecentFiles`，且既有 `SaveDropsUnknownKeys` 仍通过
- [x] 3.2 设置服务在加载时字段级归一化列宽：缺键、数量不符、类型不符、非正值整组回默认列宽但保留其他设置，低于最小值的正值截到最小值，单列上限 4000；提供设置入口并在保存时带上列宽；验证：`SettingsStoreTests.MissingColumnWidthsYieldsDefaults`、`WrongColumnWidthCountYieldsDefaults`、`NonPositiveColumnWidthYieldsDefaults`、`ColumnWidthsTypeMismatchKeepsOtherSettings`、`SettingsClampsBelowMinWidths`，以及 `SetColumnWidthsPersists`
- [x] 3.3 拖拽结束与指针捕获丢失时落盘一次，拖动过程不写盘；首次调整前保存其他设置不写列宽键；验证：`FirstAdjustmentWritesColumnWidths`，手工确认只切主题后设置文件无列宽记录，调整列宽后重启保持；保存失败时本次运行内列宽仍生效（可临时只读设置目录观察诊断日志）

## 4. 文档与数字同步

- [x] 4.1 新增用例后同步 `docs/TESTING.md` 的用例数；README 测试数字如有变化按既有联动规则一并更新；验证：文档数字与测试输出一致

## 5. 集成验证与合入

- [x] 5.1 全量测试：`Next.Tests` 与主仓测试全过（`dotnet test` 不可用则走 tstrun 反射 runner，声明「tstrun 口径 N 条 + 已知跳过类别」），相对基线（Next.Tests 81、主仓 923）无新增失败；验证：测试输出全绿，无新增失败
- [x] 5.2 手测矩阵：逐条拖动、光标与悬停高亮、双击无副作用、空列表拖动、重启保持、切主题 / 语言列宽不变、缩窗裁剪与恢复、拖动后焦点回日志区、选中 / Ctrl+C / 双击详情不受影响；验证：矩阵逐项通过并记录结果
- [x] 5.3 wt 合入目标分支：把 `wt/next-log-columns` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交，`git worktree list` 仍列出该 wt，主工作树干净
