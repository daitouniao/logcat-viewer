# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施：分支 `wt/next-log-marks`，路径以 `git worktree list` 定位（`git worktree add` 需当轮授权，不写本机绝对路径）；确认基线 `dotnet build logcat-next/logcat-next.slnx` 与 `Next.Tests` 全绿后开始编码。

## 2. 标记控制层

- [x] 2.1 在 `Next.Interop` 增加 `IMarkStore` 接口（`MarkCount` / `GetMarkBits` / `Mark` / `Unmark` / `TryNextMark` / `TryPrevMark`），由 `LogcoreSource` 实现；验证 `Next.Interop` 编译通过且签名与现有导出一致。
- [x] 2.2 新增 `MarkController`：`Toggle` / `IsMarked`（源可用读实时位、不可用回退页快照）/ `Count` / `TryNext` / `TryPrev` / `Changed`；测试 `MarkControllerTests`：打标与取消、实时读与回退、导航无结果返回 `-1`、计数刷新、异常不吞。
- [x] 2.3 `MainViewModel` 接入标记源生命周期：装载成功创建、`Reset`、装载失败与取消分支置空（避免旧源标记泄漏）；暴露标记计数与标记操作状态文案。测试 `MainViewModelMarksTests`：无文档不可用、装载后计数、标记成功 / 失败提示、装载失败后入口不可用、换文件后计数归零。

## 3. 过滤条件扩展

- [x] 3.1 `FilterController` 增加 `MarkedOnly` 状态与 `BuildPayload(values, markedOnly)`：仅开关、开关 + 关键词（`AND`）、空关键词 + 开关照常查询、空关键词 + 开关关闭才清除。测试 `FilterMarkedOnlyTests`：载荷字段、组合载荷、空条件分支。
- [x] 3.2 过滤条件等价判定与清除语义纳入开关状态：关键词与开关都未变化时回车不重建，开关变化立即重建并沿用过滤锚定，`Clear` / `Reset` 关闭开关。测试 `FilterMarkedOnlyTests`：等价判定、相同条件回车不重建、开关切换重建、Esc 清除联动。
- [x] 3.3 回归既有正文过滤：`FilterControllerTests` 与 `MainViewModel` 过滤相关用例全部通过，计数区格式不变。

## 4. 主窗与画布

- [x] 4.1 `DesignTokens.axaml` 增加 `Mark.Row` / `Mark.Foreground` 浅色与深色语义色；验证浅 / 深 / 跟随系统三种主题下标记行配色可辨。
- [x] 4.2 `LogCanvas` 增加 `MarkView` 属性与 `Changed` 订阅，绘制 `● 行号` 与标记底色（选中色后铺、`●` 始终可见），占位行不显示标记；手工验证打标 / 取消即时重绘、过滤视图标记行、主题切换。
- [x] 4.3 抽出目标行解析纯函数（选择锚点 → 选择集首行 → 视口首行）并测试 `MarkTargetTests`；`MainWindow` 接入 `M` 键：全量视图直接用视图行号、过滤视图用缓存页行换算，页未就绪时提示且不改标记，过滤输入框焦点下不触发。
- [x] 4.4 `MainWindow` 接入 `F2` / `Shift+F2`：全量视图源级导航、选中目标行并滚动可见、无结果不移动并提示；过滤视图拒绝并提示。测试 `MainViewModelMarkTests`：导航目标、无结果、过滤视图拒绝。
- [x] 4.5 过滤行由 `Canvas` 改为 `Grid`：只保留输入框，左对齐并覆盖 Message 列正文区；抽出 `FilterRowLayout.ComputeInputWidth(available, fixedWidth, textPadding)` 纯函数并测试 `FilterRowLayoutTests`：常规宽度、窄窗钳制到 0、列宽变化。
- [x] 4.6 过滤行左端加「仅看标记」复选框（与行号列对齐、说明文字显示 `[N]` 标记数、`Focusable=False`、悬浮提示显示完整文案）：点击立即应用、查询进行中禁用、语言 / 计数变化后说明与提示更新、Esc / 清空输入联动取消勾选并清空选择与锚点。测试 `MainViewModelMarkedOnlyTests`：开启 / 关闭、与关键词组合、查询中禁用、清空联动、说明与悬浮提示随语言切换。
- [x] 4.7 `MainWindow` 双击行号列：命中 `#` 列且为视图内数据行时，先单选并设锚点，再按 `M` 同一规则切换标记；其他列双击仍打开详情；过滤视图页未就绪提示且不改标记。测试 `MarkTargetTests`：行号列命中判定。

## 5. 文案与文档

- [x] 5.1 `Strings.zh-CN.json` 与 `Strings.en.json` 增补 `Filter.MarkedOnly`、`Mark.Marked`、`Mark.Unmarked`、`Mark.TargetNotReady`、`Mark.NoNext`、`Mark.NoPrev`、`Mark.NavDisabledInFilter`、`Mark.Failed`；按 `docs/TESTING.md` 的双语规则验证「生成 + 断言」各一遍。
- [x] 5.2 跑 `Next.Tests` 全量与主仓全量测试，确认无新增失败；用例数变化时同步更新 `docs/TESTING.md` 的数字与口径说明。
- [x] 5.3 手工验收：`M` 打标 / 取消与视觉、双击行号列切换并选中、`F2` / `Shift+F2` 导航、过滤视图禁用提示、过滤行左端复选框的 `[N]` 说明与悬浮计数、仅看标记组合与冻结 / 重建、标记计数、重启恢复标记、换文件清空标记。

## 6. 合入

- [x] 6.1 将 `wt/next-log-marks` 合入 `master`，合入后主仓构建与全量测试全绿。
