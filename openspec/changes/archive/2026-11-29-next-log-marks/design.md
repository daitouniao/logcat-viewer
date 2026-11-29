# Design: 新壳日志行标记 UI

## Context

core 已交付标记集合（`mark` / `unmark` / `mark_count` / `mark_bits` / `next_mark` / `prev_mark`）、`markedOnly` 过滤条件、页行 `IsMarked` 标记位与 `.lcm` 持久化；`Next.Interop` 已导出对应 C# 绑定（`LogcoreSource.Mark` / `Unmark` / `MarkCount` / `GetMarkBits` / `TryNextMark` / `TryPrevMark`），页模型已有 `IsMarked`。

新壳当前只有全量视图与正文过滤视图，标记相关状态全部缺失；`LogCanvas` 为自绘控件，按视口绘制行，`#` 列文本直接取 `row.Ord + 1`；过滤行由 `Canvas` 定位输入框，`FilterController` 只构造正文关键词载荷。见 proposal.md 的 Why。

## Goals / Non-Goals

**Goals:**

- 以最小 UI 切片接入既有 core 标记能力，不改 Rust、不改 `.lcm` 格式。
- 标记状态在滚动、过滤、主题 / 语言切换后保持一致，且不依赖宿主保存全量标记集合。
- 「仅看标记」作为 `FilterController` 的一种条件，复用现有查询 / 分页 / 计数链路。

**Non-Goals:**

- 不实现额外打标入口（右键菜单、工具栏、标记菜单）、批量标记、清除全部标记。
- 不实现过滤视图作用域内的标记导航。
- 不把「仅看标记」开关状态写入设置文件；沿用「过滤条件不跨重启保留」。

## Decisions

### D1 标记控制层：新增 `MarkController`，宿主不保存标记集合

在 `Next.App/Services` 新增 `MarkController`，构造时持有 core 源，暴露：

- `ulong Count`：来自 `MarkCount()`；
- `bool IsMarked(long docRow, bool pageFlag)`：源可用时按行读 `GetMarkBits(docRow, 1)`，源不可用时回退页快照 `pageFlag`；
- `Toggle(long docRow)`：先读当前位，再 `Mark` / `Unmark`，刷新 `Count`，发 `Changed`；
- `TryNext` / `TryPrev`：转发源级导航，`-1` 哨兵表示无结果；
- `event Action? Changed`：仅用于触发重绘与计数刷新。

理由：core 契约明确「宿主不保存标记集合、渲染按可见区读 `mark_bits`」。把读取、写入、计数、导航收在一个薄层，`MainViewModel` 与画布都不接触 native 句柄。备选「UI 维护 HashSet 镜像」会与持久化 / 外部写入产生双份真相，放弃。标记持久化的写失败走 core 的非终态告警，本切片不向界面暴露，也不计入标记操作失败（proposal 非目标）。

为便于单测，在 `Next.Interop` 增加 `IMarkStore` 接口（`MarkCount` / `GetMarkBits` / `Mark` / `Unmark` / `TryNextMark` / `TryPrevMark`），由 `LogcoreSource` 实现；`MarkController` 依赖接口而非具体类，测试用假实现。

### D2 实时标记位读取粒度：按可见行逐行读取

`LogCanvas` 每帧对已取到数据的可见行各调用一次 `IsMarked(row.Ord, row.IsMarked)`，源存活时读到实时状态，避免「页缓存冻结标记位」导致打标后必须重新取页才可见。全量视图每帧约 40 次、过滤视图同样量级，单次为无分配 P/Invoke + 一次字节读取，开销可忽略。

备选：按可见区连续区间批量 `mark_bits`。全量视图可行，但过滤视图命中行在文档中稀疏，「最小到最大行号」的区间可能达千万行，无法批量；按连续段拆分又要引入合并逻辑，收益不足以支撑复杂度。后续若逐行调用成为热点，再在画布侧按连续段合并批量读取。

### D3 画布渲染：标记底色先铺、选中底色后铺、`#` 列前缀 `●`

`LogCanvas` 增加 `MarkView` 属性（`IMarkView` 由 `MarkController` 实现）并订阅其 `Changed` 重绘：

- 标记行先用新增语义色 `Mark.Row` 铺满整行，再按现有逻辑铺选中色；两者叠加时选中色覆盖底色，但 `#` 列始终显示 `● ` 前缀与强调色，因此标记仍可辨。
- `#` 列文本由 `row.Ord + 1` 改为 `● ` + 行号；占位行（数据未就绪）不显示标记。
- 新增 `Mark.Row` / `Mark.Foreground` 到 `DesignTokens.axaml` 的浅色与深色变体，沿用现有 `TryBrush` 取色路径，随主题自动重绘。

备选：在行首画独立色条。旧查看器使用「`●` + 整行底色」，用户已确认沿用，保持一致。

### D4 `M` 键入口：日志区焦点内处理，目标行按「选择锚点 → 视口首行」回退

`MainWindow.OnKeyDown` 已对过滤输入框焦点做统一让位，直接在此分支加 `Key.M`：

- 有选择时取 `SelectionGesture.Anchor`；锚点不在选择集内时取选择集首行。
- 无选择时取视口首行。
- 全量视图直接把视图行号作为源文件行号（两者一致），不依赖页就绪；过滤视图用缓存页行的 `Ord` 换算，`TryGetRow` 为空（页未就绪）时不改标记并提示。
- 成功后 `MarkController` 发 `Changed`，画布重绘、`MainViewModel` 更新标记计数与状态栏文案。

这样不需要额外命中测试层，也不会与双击打开详情冲突。

另有双击入口：`Gestures.DoubleTapped` 命中行号列（`x < ColumnLayout.Start(1)`）时，先 `SelectionGesture.Select(viewRow)` 把该行设为单行选择与锚点，再按与 `M` 键相同的规则换算源文件行号并切换标记；其他列的双击保持打开完整记录窗口。行号列双击只处理视图内的数据行，页未就绪时提示且不改标记（用户已确认「切换并选中」）。

### D5 `F2` / `Shift+F2`：全量视图内源级导航，过滤视图禁用

- 锚点为选中行的源文件行号，无选中取视口首行。
- 调 `TryNextMark` / `TryPrevMark`；无结果时不移动视图，状态栏提示。
- 命中后选中目标行（全量视图视图行号 = 源行号）并经既有 `ScrollRequested` 滚动使目标可见。
- `MainViewModel.IsFilterActive` 为真时直接拒绝并提示「过滤视图中不可用」——core 导航是源级的，跳过去可能不在当前结果集内，先不做作用域内导航。

### D6 「仅看标记」：`FilterController` 增加布尔条件，载荷与正文并列

- `FilterController` 增加 `MarkedOnly` 状态；`ApplyAsync(anchor, docRows, markedOnly)`；`BuildPayload(values, markedOnly)` 在关键词非空时写 `msg`、开关开启时写 `markedOnly: true`，两者可同时存在（core 为 `AND`）。
- 等价判定改为「关键词集合 + 开关状态」都相同才跳过重建：开关变化立即重建（按现有过滤锚定规则定位并清空选择），关键词与开关都未变化时按回车不重建（用户已确认）。
- 复选框位于过滤行左端、与行号列对齐，说明文字显示方括号包裹的标记总数（如 `[3]`），悬浮提示显示本地化完整文案；不占用输入框宽度（用户已确认）。
- 查询进行中复选框与输入框一并禁用，避免并发查询。
- 空关键词 + 开关关闭才走清除；空关键词 + 开关开启照常开查询（只按标记过滤）。
- `Clear` / `Reset` 同时把 `MarkedOnly` 置假；按 Esc 或清空输入时一并取消勾选（spec 已修订）。
- 查询进行中禁用输入框与复选框，沿用现有 `FilterEnabled` / `IsFiltering` 状态。
- 标记增删不重建结果集，只更新视觉与计数，符合 core「结果集成员在开启时冻结」的契约；用户取消再勾选复选框即可按最新标记重建。

### D7 过滤行：输入框占满 Message 列，复选框放在过滤行左端

过滤行由 `Canvas` 改为 `Grid`，含左侧复选框与输入框：输入框左端对齐 Message 列文本起点，宽度 = `MessageWidth - TextPadding`（与改造前一致）；窄窗钳制到 0，仍从右侧裁剪。

- 「仅看标记」是过滤行第 0 列左侧的 `CheckBox`：左边距 `TextPadding`，与行号列对齐；`Focusable=False`，说明文字绑定 `[N]`（标记总数），`ToolTip.Tip` 绑定 `MarkedOnlyText`（含标记总数的本地化完整文案），语言 / 计数变化时两者同步更新。
- 复选框点击立即按当前锚点重建；查询进行中与输入框一并禁用。
- 输入框宽度不扣除复选框区，`FilterRowLayout.ComputeInputWidth` 保持 `(available, fixedWidth, textPadding)`。

### D8 文案与状态反馈

新增本地化键（中英各一份）：`Filter.MarkedOnly`（含计数）、`Mark.Marked`、`Mark.Unmarked`、`Mark.TargetNotReady`、`Mark.NoNext` / `Mark.NoPrev`、`Mark.NavDisabledInFilter`、`Mark.Failed`。状态栏沿用键 + 参数机制，语言切换时自动重建。

## Risks / Trade-offs

- [逐行读取标记位增加渲染期 native 调用] → 只读可见行且单次开销极小；若将来出现性能回归，按连续段合并批量读取。
- [「仅看标记」结果集冻结会让取消标记的行仍留在列表] → 符合 core 契约与用户已确认行为；复选框悬浮提示的计数实时变化提供可见反馈。
- [过滤行布局改变，既有布局测试可能断言旧宽度] → 同步更新受影响的单元测试（输入框宽度、复选框定位）。
- [过滤视图内标记导航不可用可能不符合部分用户预期] → 状态栏即时提示原因；作用域内导航留给 core 查询句柄扩展后再做。
- [源被替换后旧页仍短暂可见] → 画布在源不可用时回退页快照标记位，且装载开始即清空视图，不会把旧文件标记显示到新文件上。

## Migration Plan

- 无数据迁移：`.lcm` 由 core 读写，格式不变；设置文件不新增键，开关状态不持久化。
- 回滚：移除 UI 接线与 `MarkController` 即可，core 与数据不受影响。

## Open Questions

（无）
