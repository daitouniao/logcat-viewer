# Design

## Context

- 设置层：`NextSettings` 与读取 DTO 同步定义键面，`JsonNextSettingsStore.Load/Save` 做字段级容错与「临时文件 + 整体替换」原子写入，`NextSettingsService.Persist()` 是唯一写入口，按内存模型整体落盘；schema 版本固定为 1，新增键不改版本。
- 主窗口：`MainWindow.axaml` 已有 `Menu.Settings`（含文件代理、DLT 消息类型）；`MainWindow.axaml.cs` 的 `RebuildRecentMenu` 已有基于 `Screens.ScreenFromVisual` 与 `RenderScaling` 的屏幕宽度换算先例，但其把 `WorkingArea` / `Position` 除以缩放系数的口径尚未有专门探针验证，不能未经核实直接照搬。
- 日志画布：`LogCanvas` 自绘，`FontSize = 12`、`RowHeight = RowHeightPublic = 17`、`TextTypeface` 均为常量；`MainWindow.axaml.cs` 把 `RowHeightPublic` 当常量使用共 8 处（首行计算、滚动换算、滚轮步进、表头行高等）。
- 本地化：`Assets/Strings.zh-CN.json` 与 `Strings.en.json` 成对维护，`Header="{loc:Loc Key=...}"` 绑定；`LocalizationTests` 对两套词条的键集合做一致性断言。
- 无单实例：用户已决策允许 next 之间、next 与旧壳并存，`Program.cs` 不引入互斥。

## Goals / Non-Goals

**Goals:**
- 以纯宿主改动补齐窗口几何与日志字号两项日常体验，沿用既有设置存储与容错模式，不发明新的持久化机制。
- 让几何与字号相关计算（校验、回退、行高派生、锚点行）可脱离真实窗口做单元测试。

**Non-Goals:**
- 不引入进程互斥、IPC、二次拉起参数转交。
- 不引入统一的设置对话框，不搬迁既有设置入口。
- 不改持久化 schema 版本、不读写旧查看器设置。

## Decisions

### D1 设置层按既有五点同步扩展，schema 版本不变

在 `NextSettings`、`SettingsFile`、`JsonNextSettingsStore.Load` / `Save`、`NextSettingsService.Persist` 同步加入两个键：
- `WindowGeometry`：含 `X`、`Y`、`Width`、`Height`、`Maximized`，读取用 `JsonElement?` 按既有字段级容错模式逐字段校验（非对象整节作废、缺字段或非法值作废整节）。
- `LogFontSize`：`int?`，仅接受 9 / 10 / 11 / 12 / 14，其余按缺省 10。

**理由**：沿用既有的「未知键忽略、单项损坏不影响其他项、schema 1 不变」模式，零迁移成本；新键缺键即按缺省，与 `next/app-storage` 的既有契约一致。**备选否掉**：新建独立几何/外观配置文件——会破坏「设置、日志、缓存同根且互不覆盖」的单一设置面。

### D2 窗口几何只在关闭时写一次

`MainWindow` 在主窗口关闭事件里向设置服务写入一次几何，移动/缩放过程不写盘。

**理由**：`NextSettingsService.Persist()` 是整体落盘、不做读合并；多实例并存时若移动即写，会把另一实例的内存快照覆盖频率放大到每次拖动。关闭时写一次把冲突收敛到「最后关闭者胜」，且几何天然是最后一次窗口状态的语义。**备选否掉**：`PositionChanged` / `SizeChanged` 实时写盘——高频 I/O 且多实例覆盖风险高。

### D3 最大化态用「最后一次正常态几何」还原

Avalonia `Window` 不提供 WinForms 的 `RestoreBounds`。在窗口状态变化期间缓存最后一次 `Normal` 态的位置与尺寸；关闭时若处于 `Maximized`，把缓存值连同 `Maximized = true` 写入；启动读到 `Maximized = true` 时先按缓存几何设置正常态位置与尺寸，再置最大化。最小化关闭不写最小化矩形，按缺省几何与 `Maximized = false` 写入；无缓存正常态时直接回落缺省几何。

**理由**：对齐旧壳 `frmMain.SaveSettings` 的三态口径，且避免最大化全屏矩形在换屏后把「还原态」撑爆。**备选否掉**：保存最大化态的实际 Bounds——下次还原会落到全屏尺寸，违反正常态几何记忆。

**应用与保存时机**：主窗口 XAML 带有 `Width="1200" Height="720"` 默认几何，构造函数中已注册 `Opened` 与 `Closed` 回调。启动几何在 `Opened` 之前应用（覆盖 XAML 默认值，且早于 `Opened` 回调触发的首次设备刷新与布局测量）；关闭几何在既有 `Closed` 回调链中追加一次保存，置于 `_vm.OnWindowClosed()` 之后，不改变既有收尾顺序。

### D4 几何单位与有效性校验做成可测纯函数

把「输入：候选矩形、最大化标志、当前屏幕可用区列表与缩放系数 → 输出：最终生效矩形、最大化标志、是否回退」抽成不依赖真实窗口的纯函数；`MainWindow` 只负责采集当前屏幕信息并应用结果。

**几何单位探针结论（2026-12-19，Avalonia 11.3.23 / Win32 / 1920×1080 @ 96 DPI，Scale=1）**：

| 属性 | 单位 | 实测值 |
| --- | --- | --- |
| `Screen.Bounds` / `Screen.WorkingArea` | 物理像素（`PixelRect`） | `0,0,1920,1080` / `0,0,1920,1040` |
| `Window.Position` | 物理像素（`PixelPoint`） | 设置 `(120,90)` → Win32 `GetWindowRect` `(120,90,916,689)` |
| `Window.Bounds` / `ClientSize` | DIP（`Rect` / `Size`） | `0,0,900,650`，与 `ClientRect` 一致 |
| `Window.RenderScaling` | DIP→物理倍率 | `1.0`（`GetDpiForWindow=96`） |
| 最大化态 `Position` / `Bounds` | 含边框的负坐标/工作区尺寸 | `(-8,-8)` / `0,0,1920,1017`，Win32 `(-8,-8,1936,1056)` |

由此解释 `RebuildRecentMenu` 的 `/ scale`：`WorkingArea.Width` 与 `Position.X` 都是物理像素，除以 `RenderScaling` 才是可与 `Bounds.Width`（DIP）比较的 DIP 值，口径成立。**持久化唯一单位选 DIP**：保存 `X = Position.X / RenderScaling`、`Y = Position.Y / RenderScaling`、`Width = Bounds.Width`、`Height = Bounds.Height`；恢复时在纯函数内按目标屏 `Scaling` 换算并 clamp，再由 `MainWindow` 一次性乘回 `RenderScaling` 赋给 `Position`（`PixelPoint`）、直接把 DIP 宽高赋给 `Width`/`Height`。最大化态的 `Position`/`Bounds` 不做持久化，只存正常态缓存（D3）。

**理由**：实测消除了单位猜测，DIP 存储对跨屏不同缩放天然友好，缩放换算集中在纯函数边界一处，避免「存得进、读不准」。纯函数让离屏、显示器缺失、尺寸过小、损坏记录四类回退都能在 `Next.Tests` 中确定性地断言。**备选否掉**：直接存物理像素 `Position` + DIP 宽高混合单位——跨屏 DPI 变化时坐标与尺寸失真；存最大化态 `Bounds`——还原尺寸会撑成全屏。

### D5 字号→行高线性派生，保持 12 档基线

行高取 `RowHeight = FontSize + 5`（9→14、10→15、11→16、12→17、14→19），与现行 12→17 完全一致。`LogCanvas` 将 `FontSize`、`RowHeight` 由 `const` 改为随设置更新的实例属性，另提供静态派生函数供 `MainWindow` 读取；`LogCanvas` 内 9 处行高使用（预取、可见行计算、行矩形与命中矩形）与 2 处常量定义统一收敛，`MainWindow.axaml.cs` 内 8 处行高使用（含表头行高与滚轮步进）及 1 处 const 定义改为读取当前派生值。`TextPadding` / `BadgeSlotWidth` / `NumberTextInset` 保持不变，崩溃角标槽位不随字号变化。

**理由**：`+5` 保留现有视觉基线，五档每档行高至少变化 1 DIP，9 档仍容纳中文与角标；一处派生函数同时驱动自绘与命中计算，避免行高与鼠标命中错位；字号只作用于日志列表文本与行高，不连带主窗口常规控件、子窗口或已保存列宽（与旧壳 `ApplyFont` 只作用于列表的口径一致）。**备选否掉**：按字号比例缩放行高（如 `FontSize * 17 / 12`）——会出现小数行高与非整数像素对齐，且 9 档行高偏小。

### D6 切换字号保持锚点行

切换字号前取 `anchorRow = (long)(Scroller.Offset.Y / oldRowHeight)`；更新字号与行高后，把 `Scroller.Offset` 重设为 `(Offset.X, anchorRow * newRowHeight)` 并 clamp 到新内容高度内。空文档或锚点越界时保持既有滚动语义，不强制归零。

**理由**：行高变化会让像素偏移对应的行号漂移，按行号锚定才能做到「看到的还是那一行」。**备选否掉**：保持像素偏移不变——字号变大后视口内容会跳行数，长日志定位体感很差。

### D7 设置入口沿用现有菜单

在 `Menu.Settings` 下加「字号」子菜单，五档使用单选式菜单项（与既有 DLT 消息类型复选式菜单同一模式），选中态由当前字号驱动；档位标签沿用旧壳的纯数字形式，只有子菜单标题入 `Strings.zh-CN.json` 与 `Strings.en.json` 词条。

**理由**：不搬动已有入口，保持菜单心智稳定；本地化词条同步由既有 `LocalizationTests` 键集合断言兜底。**备选否掉**：新建统一设置窗口——迁移现有入口成本大、收益低；档位带本地化单位——与旧壳纯数字口径不一致且需额外双语词条。

### D8 不做单实例的并发语义

`Program.cs` 保持原状。同一时刻多个 next 实例各自持有内存快照，后保存者覆盖先前值；窗口几何因 D2 只在关闭时写，整体表现为「最后关闭者胜」。

**理由**：用户明确选择不做单实例；这是既有设置模型的固有性质，本变更不引入读合并或进程互斥，只把几何写时机收敛并消除临时文件竞态（D9）。

### D9 临时文件名按进程唯一，消除多实例半写竞态

`JsonNextSettingsStore.Save` 现行实现固定写 `_path + ".tmp"` 再整体替换；多实例并存时，一个进程写到一半的临时文件可能被另一进程的整体替换取走，破坏 `next/app-storage`「任何时刻中断不得留下新旧混合半写文件」的契约。改为每次写入使用当前进程唯一的临时文件名（如 `_path + ".tmp." + 进程标识`），保存成功或失败只清理自己创建的临时文件；既有 `SettingsStoreTests.InterruptedWriteLeavesPreviousFile` 的残留临时文件夹具口径同步调整。

**理由**：以最小改动守住既有原子写入承诺，无需引入文件锁或单实例。**备选否掉**：保留固定 `.tmp` 名并加进程互斥锁——等价于变相引入单实例限制，与 D8 决策冲突。

## Risks / Trade-offs

- **[跨屏 DPI 换算口径未实测]** → 实现首条任务跑只读探针确认 `Position`/`Bounds`/`WorkingArea`/`RenderScaling` 单位，结果写入设计实现记录；校验与回退纯函数化，失败一律回落主屏缺省几何，绝不产生不可见窗口。
- **[Avalonia 无原生 RestoreBounds]** → 用状态变化期间的正常态缓存替代；若用户启动后一直最大化且从未进入正常态，则还原几何取缺省值。
- **[多实例同时写设置文件]** → 临时文件竞态由 D9 消除，半写文件不会出现；内存快照互相覆盖是不做单实例下的固有取舍，几何仅关闭时写一次以缩小冲突窗口，其余设置沿用既有整体落盘口径。
- **[字号改动牵动自绘与命中两处]** → 用单一派生函数统一行高来源，并在测试中对「行高变化后鼠标命中行与滚动换算一致」建立回归用例。
- **[菜单文案双语漂移]** → 中英词条成对新增，`LocalizationTests` 键集合与中英断言同步扩项。

## Migration Plan

无 schema 版本变化、无文件迁移。旧设置文件缺 `WindowGeometry` / `LogFontSize` 时按缺省（主屏 2/3 工作区居中正常态、10 档）启动，首个保存动作写入新键；含未知键时按既有口径忽略并不回写。回滚只需回退代码，旧文件仍可被旧版本正常读取（未知键被忽略）。
