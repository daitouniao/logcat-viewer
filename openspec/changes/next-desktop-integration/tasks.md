# Tasks

## 0. 实施前置

- [ ] 0.1 在独立 worktree 中实施：分支 `wt/next-desktop-integration`，标识 `next-desktop-integration`，路径以 `git worktree list` 定位；确认主工作树干净、wt 内 `dotnet build logcat-next/Next.App -c Release` 通过（验证：`git status` 无未预期改动，构建零错误）
- [ ] 0.2 几何单位探针：只读核实本机 Avalonia 11.3 下 `Window.Position` / `Window.Bounds` / `Screen.WorkingArea` / `RenderScaling` 的单位关系与最大化态行为，把结论记入 design.md 的 D4 取舍记录（验证：探针输出可解释 `RebuildRecentMenu` 中 `/ scale` 的口径，且明确持久化采用的唯一单位）

## 1. 设置层键面与容错

- [ ] 1.1 `NextSettings` 与读取 DTO 增 `WindowGeometry` 与 `LogFontSize` 两键；`JsonNextSettingsStore.Load` 逐字段容错读取（几何节非对象或缺字段/非正值/非布尔整节作废，字号仅接受 9/10/11/12/14 否则按缺省 10）、`Save` 只写已识别键且 schema 版本仍为 1；按 design D9 将临时文件名改为进程唯一并只清理自身临时文件，同步调整 `SettingsStoreTests.InterruptedWriteLeavesPreviousFile` 夹具口径（验证：`Next.Tests` 新增 `WindowGeometrySettingsTests` / `LogFontSizeSettingsTests`，覆盖缺键、损坏、非法字号、未知键不回写、原子写入与并发保存不产生半写文件；既有设置存储用例全绿）
- [ ] 1.2 `NextSettingsService` 增窗口几何与日志字号的读写入口，经 `Persist()` 整体落盘透传，不覆盖既有语言/主题/最近文件/列宽/列显隐/DLT 类型/文件代理/四类收藏（验证：`Next.Tests` 新增 `DesktopSettingsIsolationTests`，断言十三类设置交替修改后同时保留）

## 2. 窗口几何校验纯函数

- [ ] 2.1 实现不依赖真实窗口的几何解析函数：输入候选矩形、最大化标志、屏幕可用区列表与缩放系数，输出最终生效矩形、最大化标志与是否回退；覆盖与任一显示区不相交、宽高低于最小值、关联显示器缺失、记录损坏时回落主屏 2/3 工作区居中正常态，以及跨不同缩放 DPI 换算（验证：`Next.Tests` 新增 `WindowGeometryValidationTests`，逐场景断言回退、居中、换算结果与最大化标志）

## 3. 主窗口几何应用与保存

- [ ] 3.1 `MainWindow` 启动时在 `Opened` 之前读取几何设置、经校验函数求最终值后应用位置、尺寸与最大化态并覆盖 XAML 默认 `1200×720`；无有效记录时按缺省几何启动，校验失败不弹错误、不阻断启动（验证：`Next.Tests` 新增 `MainWindowGeometryApplyTests`，用注入的几何解析结果断言有效恢复、最大化还原态、离屏回退与首次启动缺省）
- [ ] 3.2 `MainWindow` 在窗口状态变化期间缓存最后一次正常态几何；在既有 `Closed` 回调链中 `_vm.OnWindowClosed()` 之后按正常/最大化/最小化三态一次性写入几何（最大化写缓存正常态 + `Maximized=true`，最小化写缺省几何 + `Maximized=false`），移动缩放过程不写盘（验证：`Next.Tests` 新增 `MainWindowGeometrySaveTests`，断言三态落盘值、最大化不存全屏矩形与拖动期间写入次数为 0）

## 4. 日志字号与行高联动

- [ ] 4.1 `LogCanvas` 把 `FontSize` / `RowHeight` 由常量改为实例属性，按 `RowHeight = FontSize + 5` 派生，提供静态派生函数；`LogCanvas` 内 9 处行高使用与 2 处常量定义统一收敛，`Draw` 与行矩形/命中绘制统一取实例值，`TextPadding` / `BadgeSlotWidth` / `NumberTextInset` 不变（验证：`Next.Tests` 新增 `LogCanvasFontSizeTests`，断言五档字号对应行高、12 档维持 17、角标槽位不随字号变化）
- [ ] 4.2 `MainWindow.axaml.cs` 全部 8 处行高使用（含首行、滚动换算、表头行高与滚轮步进）及 1 处 const 定义改为读取当前字号派生值；切换字号时以切换前视口首行为锚点重设滚动偏移并 clamp，空文档或锚点越界不归零、不抛错；不改主窗口常规控件、子窗口字号与已保存列宽（验证：`Next.Tests` 新增 `FontSizeViewportAnchorTests`，断言 9→14 切换后锚点行不变、行高与命中行一致、空文档切换无异常）

## 5. 设置菜单与本地化

- [ ] 5.1 `MainWindow.axaml` 在 `Menu.Settings` 下增「字号」子菜单与五档单选菜单项，档位以纯数字呈现、选中态由当前字号驱动；既有文件代理、DLT 消息类型、语言与主题入口不动（验证：`Next.Tests` 新增 `FontSizeMenuTests`，断言五档纯数字标签、唯一选中态与既有入口保留）
- [ ] 5.2 `Assets/Strings.zh-CN.json` 与 `Strings.en.json` 成对新增「字号」子菜单标题词条（档位不入词条），`LocalizationTests` 补键集合与中英断言（验证：`bash scripts/run-tests-en-us.sh` 下中英双语生成与断言全绿，无键缺失或语言漂移）

## 6. 集成验证

- [ ] 6.1 按 `docs/TESTING.md` 口径跑 `logcat-next/Next.Tests` Release 与 en-US 双语回归，核对相对基线无新增失败，并复核 `openspec validate next-desktop-integration` 通过（验证：测试输出数字与基线对比记录、validate 零错误）

## 7. 合入

- [ ] 7.1 将 `wt/next-desktop-integration` 合入目标分支 `master`（验证：`git log` 可见合入提交、主工作树构建与测试通过；归档前此任务须勾选关闭）

## Workflow follow-up

- 经用户评审与验收通过后再执行归档；归档时同批将关联探索笔记移入 `openspec/notes/archive/`（如已落档），并清除 worktree。
