# Design

## Context

新界面宿主（next，Avalonia 11.3）已有两条本地文件打开入口：菜单「打开…」经 `MainViewModel.OpenFileAsync` 调用系统文件选择器，最近文件菜单直接调 `MainViewModel.LoadFileAsync`。两条入口最终都汇入 `LoadFileAsync`：它内部负责启动维护等待、装载 generation 顶替、进度、错误状态栏、最近文件记录与视图重建。`OpenEnabled`（`!CaptureActive && !ExportActive`）是当前打开入口的门控属性，菜单靠绑定禁用，采集态下另有状态提示 `Status.OpenDisabledWhileCapturing`。

旧壳（WinForms）的拖放在窗体构造时置 `AllowDrop = true`，`OnDragEnter` 按 `DataFormats.FileDrop` 给 Copy 效果，`OnDragDrop` 取 `files[0]` 调 `OpenFile(path)`。next 侧没有任何拖放接线；测试工程不引用 Avalonia.Headless，也没有实例化 `MainWindow` 的先例，既有 UI 相关规则一律抽成 `Next.App/Services/` 下无 UI 依赖的纯逻辑类（如 `RecentFilesMenu`、`ClipboardCopy`）再单测。`Next.Tests` 不测窗口事件接线本身。

本次只加一个入口，不碰 `LoadFileAsync` 及其下游行为契约。

## Goals / Non-Goals

**Goals:**

- 主整窗接受本地文件拖放，松手后复用既有装载流程，行为与菜单打开一致。
- 多文件、非本地路径、非文件数据各有确定收敛方式，且不打断当前视图。
- 门控与采集/导出态一致：被拒绝时保留在途作业并给状态提示。
- 把可判定的规则抽成纯逻辑，让多文件取舍和路径筛选在无窗口环境下可测。

**Non-Goals:**

- 不实现目录拖入、多文件批量打开或文件类型关联。
- 不加窗口边框高亮等自定义视觉反馈；只使用系统拖放光标效果。
- 不在本次改动里调整 `LoadFileAsync`、采集状态机或最近文件规则。
- 不为导出态新增独立文案键（见 Decisions D5）。
- 不实现旧壳侧的对应改动。

## Decisions

**D1：事件接在 `Window` 上，用 `AddHandler` 接隧道/冒泡而非只靠 `DragDrop.SetAllowDrop`。**

Avalonia 11.3 的 `DragDrop` 提供 `DragEnterEvent` / `DragOverEvent` / `DropEvent` 与 `AllowDrop` 附加属性。主窗口内容树含自绘 `Canvas`、覆盖式滚动条、Flyout 与菜单，事件可能被子元素标记 handled。沿用 `MainWindow` 现有对 `Scroller` 用 `AddHandler(..., RoutingStrategies.Bubble, handledEventsToo: true)` 的既有模式，在主窗口上以 `handledEventsToo` 接 `DragEnter` / `DragOver` / `Drop`，保证落在任意子控件上都能触发。

- 备选：只在日志区接事件。放弃——用户直觉是把文件拖到「窗口」而非精确瞄准列表，且旧壳是窗体级行为。
- 备选：依赖 XAML `DragDrop.AllowDrop="True"` 加实例事件。保留为接线细节：仍设 `AllowDrop = true` 让系统进入拖放状态，处理器注册方式按上面的 handledEventsToo。

**D2：`DragEnter` / `DragOver` 只按「含有文件数据」给 Copy 光标，不预判文件可否打开。**

格式探测（是否本地路径、是否目录）放在 Drop 时刻做。原因：拖入项的本地路径读取在 Avalonia 侧是异步过程，在 `DragOver` 高频事件里做既费时又可能拿不到完整数据；光标语义只需表达「接受文件拖放」。

- 备选：`DragOver` 内实时解析首个路径并据此改变光标。放弃——复杂且伴随不确定的异步时序。

**D3：拖入内容的判定抽为 `Next.App/Services/` 下的纯逻辑类（命名 `FileDropResolver`），窗口层只做事件转接与路径交付。**

纯逻辑接口接收「一组候选本地路径字符串」而非 Avalonia 的 `IDataTransfer` / `IStorageFile`，职责是：跳过空/无本地路径的候选、跳过目录、返回第一个可用文件路径（无可用项则返回空）。窗口层负责从 `DragEventArgs.DataTransfer` 读文件条目、逐个取本地路径，再交给纯逻辑类。这样多文件取舍、首个不可用、目录、空集合全都能在 `Next.Tests` 用字符串数组覆盖，符合项目既有的 `RecentFilesMenu.Build` / `ClipboardCopy` 模式。

- 备选：在MainWindow 内直接判断。放弃——不可测，且 `Next.Tests` 没有窗口实例化能力。
- 备选：纯逻辑类直接依赖 `IStorageFile`。放弃——把平台类型渗进测试，违背项目现有抽象层级。

**D4：门控放在进入装载之前，复用 `MainViewModel.OpenEnabled` 且共用状态提示通道。**

窗口在 `Drop` 拿到首个可用路径后，先查 `OpenEnabled`：为 false 时调用 `ShowOpenDisabledWhileCapturing()`（现有 `Status.OpenDisabledWhileCapturing` 文案键）并以 `e.Handled = true` 结束；为 true 才进入 `LoadFileAsync(path)`。这样拖放与菜单在采集/导出态下的行为一致，且不必为拖放新增门控状态。

- 备选：让 `LoadFileAsync` 自行挡 `ExportActive`。放弃——那会改变既有两条入口的行为契约，超出本 change 范围。
- 备选：拖放时静默拒绝无提示。放弃——spec 明确要求给用户反馈。

**D5：导出态沿用「采集中不可打开文件，请先停止采集」的现有文案，不新增本地化键。**

现状 `Status.OpenDisabledWhileCapturing` 文案在导出态下措辞不完全贴合。三个方案：甲 复用现有键（措辞小瑕）；乙 新增中性键 `Status.OpenUnavailable` 并同步双语资源与键集合测试；丙 新增专门的导出态文案。选甲：本 change 是入口补齐，不值得为一个边界态扩大本地化描述面；文案精化可另起独立 change。

- 风险：英文界面下用户看到「采集」字样但实际在导出。见 Risks。

**D6：拖放装载失败不额外记录最近文件、不额外清理，完全交给 `LoadFileAsync`。**

`LoadFileAsync` 在装载成功时记录最近文件、在文件原因失败时移除该路径。拖放只是入口，不重复这些副作用，避免双重记录/移除。

**D7：测试分层——纯逻辑单测 + 人工 UI 冒烟。**

`Next.Tests` 增加 `FileDropResolverTests`，覆盖：单个本地文件、多文件取首个可用、首个无路径时取次个、目录跳过、空集合、空白路径。`Drop` 事件到 `LoadFileAsync` 的接线不做自动化（无 headless 环境），改由用户在真实窗口拖放一个日志文件冒烟确认（tasks 中列出）。本地化断言沿用现有 `LangScope` 双语模式；本 change 不新增文案键，`LocalizationTests` 的键集合一致性保持原状。

## Risks / Trade-offs

- **[Risk] 子元素吞掉拖放事件导致窗口接不到** → Mitigation：`AddHandler` 配 `handledEventsToo: true`；冒烟步骤要求从日志区、工具栏、菜单三个不同位置各拖一次验证。
- **[Risk] 导出态提示文案说「采集中」造成困惑** → Mitigation：已知取舍（D5）；若用户验收时认为不可接受，另起轻量 change 加中性文案键。
- **[Risk] Avalonia 文件拖入项取本地路径的 API 在目标平台上对某些来源返回空** → Mitigation：视为「无本地路径」静默忽略（spec 已覆盖）；不把它当错误。
- **[Risk] 无 headless 导致事件接线无自动化覆盖** → Mitigation：纯逻辑全测 + 用户 UI 冒烟；接线代码保持最小（只做路径提取、门控、转调）。
- **[Trade-off] 多文件只开第一个** → 与旧壳对齐、成本小；批量场景留待目录时间轴方向。

## Migration Plan

无需数据迁移或依赖升级。实施在独立 worktree 进行，合入主分支后随 next 的常规构建链路发布（next 当前不在正式发布包内，维持现状）。无回滚动作需要：删除新增文件与接线即可回退。

## Open Questions

无。范围与外显行为已在探索阶段确认；D5 的文案措辞是已知取舍，不改变 spec、方案或任务拆分，不需在编码前再拍板。
