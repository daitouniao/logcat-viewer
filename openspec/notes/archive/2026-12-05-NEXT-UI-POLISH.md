# next UI 微调需求清单（用户反馈 2026-12-05）

- 状态：需求与决策已定稿（第 1–6、8 条归入 change `next-ui-polish`；第 7 条方向「放开」+ 范围「甲」已定稿，待独立立项；不含实施）
- 日期：2026-12-05
- 关联：`2026-12-05-FILTER-PERF-PROBE.md` / `BACKLOG-CORE-FILTER-PERF.md`（性能是独立线）、`2026-12-05-UI-DIRECTIONS.md`（完成度盘点，非本清单）
- 验收结论：不适用（只做需求澄清与代码勘察，不实施）

> 本笔记只承载用户 2026-12-05 口述的 next 宿主微调需求与 bug；性能问题（过滤慢）单独归 core 线，不在本清单内。
> 口径：以当前工作树代码与规范为事实来源；无法由代码证实的内容显式标注【推测】。所有改 UI 交互的方向实施前须建 OpenSpec change。

## 1 八条一览

| # | 需求 | 落点 | spec delta |
| --- | --- | --- | --- |
| 1 | 根据级别全行彩色显示（**整行文字用级别色**，不铺底色） | `LogCanvas.Render()` 各列文字色 | 否（复用既有 `Level.X` token） |
| 2 | 最近打开菜单路径加长（"有些短"= 路径文字被截断） | `RecentFilesMenu.MaxDisplayLength`（现 80） | 否（spec 只钉最多 10 条与原样保存） |
| 3 | 另存为放到文件菜单（纯移位，行为不变） | `MainWindow.axaml` 工具栏 → File 菜单 | 否（`adb-capture` 不规定菜单位置） |
| 4 | 设备列表移到按钮行最右侧 | `MainWindow.axaml` 工具栏 | 否 |
| 5 | 设备列表加宽 | 同上（ComboBox 现宽 220） | 否 |
| 6 | **采集中可以选行，但现在选不中**（bug，口径已纠正） | 见 §3，根因待确认 | 否——spec 本就要求采集增长不清空选择 |
| 7 | **采集中要能标记**（口径已确认：放开，非禁用态体验问题） | 见 §3b，跨 `next` + `logcore` | **是**——需改 `adb-capture` / `log-marks` / `logcore/marks` / `logcore/live-filter` 四处 |
| 8 | **开始采集后前几次过滤结果乱**（用户只试了 tag；根因指向宿主计数回写，非 core 匹配） | 见 §3c，bug | 否——现有契约要求结果只增不乱，实现违背 |

> 第 6 条曾按「采集中禁止选中」记录，用户于同日纠正：**期望采集中可选行，当前选不中是缺陷**。已按 bug 重写，不再主张禁选或改 spec。
> 第 7 条与第 6 条**方向相反**：spec 明文要求采集中禁用标记。用户 2026-12-05 在两种解读中**明确选「放开」**（选项 1：希望采集中也能像文件视图一样标记），不是禁用态体验缺陷。已按此重写 §3b。
> 第 8 条"乱"的归因是**代码推演**（证据链完整但未实机复现），且用户只试过 tag——不能据单点现象判定 core 匹配错，先按最可疑的宿主时序 bug 定位。

第 1–5 条口径见 §2；第 6 条见 §3；第 7 条见 §3b；第 8 条见 §3c。

## 2 第 1–5 条：已澄清口径

**1 · 整行文字用级别色**
- 现状：级别只用 `Level.X` 前景色染级别列那个字母（`LogCanvas.cs:266-267`）；整行底色只给崩溃/标记/选中。
- 改法：复用现有 `Level.X` 前景 token（`DesignTokens.axaml` 两套主题均已定义且钉在 `ui-theme` spec），把行号/时间/PID/TID/Tag/Message 各列的 `muted` / `primary` 换成该行级别的 `levelBrush`。
- 例外列：崩溃角标保留自身语义色、标记行行号保留 `markTextBrush`——级别色只作用于纯文本列，避免淹没崩溃类别与标记状态。
- 风险：`Level.X` 为级别字母设计，铺到长正文（尤其浅色主题的 Verbose 灰、Info 绿）可能偏淡或刺眼，实现时需在两套主题下实测观感。
- 不铺底色 → 不触犯 `log-view-rendering/spec.md:293`「非崩溃记录 MUST NOT 显示角标或底色」。

**2 · 最近菜单路径加长**
- 现状：`RecentFilesMenu.MaxDisplayLength = 80`，超长路径中部省略（`RecentFilesMenu.cs:21`）。
- 改法：该常量 80 → **120**（已定稿，固定值，不采用窗口自适应）。
- `recent-files` spec 只钉「最多 10 条」与「路径原样保存显示」，未规定显示长度 → 无 spec delta。

**3 · 另存为纯移位**
- 现状：仅采集工具栏按钮（`MainWindow.axaml:114`），File 菜单无此项。
- 改法：工具栏删按钮 → File 菜单加 MenuItem，同绑 `OnSaveAsClick` / `CanSaveAs`。
- `adb-capture` spec 规定采集期禁用、提升后可用，不规定菜单位置 → 无 spec delta。

**4 + 5 · 设备列表右移加宽**
- 现状：ComboBox 宽 220，位于工具栏最左（`MainWindow.axaml:96-107`）。
- 改法：移到工具栏最右并加宽，纯 XAML 布局。
- 注意：与在途 `next-dlt-support` 的列集/布局改动可能同区域，实施时确认基线。

## 3 第 6 条：采集中选不中（bug）

### 3.1 需求口径

- **期望**：采集进行中，用户可以像文件视图一样单击 / Ctrl 单击 / Shift 单击选行，选中底色可见，Ctrl+C 可复制。
- **现状**：用户反馈采集中点选无效果。
- **不是设计限制**：`log-view-rendering/spec.md:75` 明确要求支持按行选择，并特意规定「同一结果集在末尾追加新记录（采集增长、命中增长）MUST NOT 清空选择集合或移动锚点」；`:119-121` 还专门给了「采集进行中已选中若干行，追加后不清空」的场景。**spec 站在"应当可选"一边，无 spec delta，属实现缺陷。**
- **无禁选门控**：`MainViewModel` 里设备选择、标记、另存、打开、导出、复制等都有采集态门控，选中是唯一没有的（`SelectionGesture.Click` 裸调用，不查 `CaptureActive`）。

### 3.2 代码事实（已确认）

选择链路：
1. `MainWindow.axaml.cs:738 OnLogPointerPressed` → `HitTestRow(e.GetPosition(Scroller))` → `_gesture.Click(row, kind)` → `RowSelection.ReplaceWith/Toggle/ReplaceWithRange`（`Selection/*.cs`）。
2. `HitTestRow`（:801-807）用 `Scroller.Offset.Y` + 指针 Y + `RowHeight` 算行号，上界取 `_vm.ViewRowCount`。
3. 绘制端 `LogCanvas.Render`（:212-254）：`selection.Contains(index)` 为真时铺选中底色。
4. 视图行号体系一致：手势与绘制都用视图行号（非文档 Ord）；`LogCanvas` 订阅 `Selection.Changed` → `InvalidateVisual`（:143-153）。

采集态链路：
5. 开始采集时 `Provider = live`（`LivePageProvider`）、`ViewRowCount = controller.Rows`（`MainViewModel.cs:1034-1039`）。
6. 新行到达 `OnCaptureChanged`（:1050-1074）：`_liveProvider.UpdateTotalRows(rows)` → `ViewRowCount = rows`（命中视图时取命中数）→ Raise。
7. 窗口收到 `ViewRowCount` 变化（`MainWindow.axaml.cs:536-544`）：`UpdateViewport()` 更新虚拟高度，若仍在跟随则 `ScrollToBottom()`。
8. `OnScrollChanged`（:436-445）同步 `Canvas.OffsetY = Scroller.Offset.Y` 并重绘。
9. `LivePageProvider.TryGetRow`（:97-130）页未就绪时返回 null 并异步取数，取回后 `Changed` → `InvalidateVisual`。

### 3.3 可疑根因（【推测】，按可能性排序，未实机复现）

**候选 A · 页未就绪时跳过选中底色绘制（最可疑，有明确代码支撑）**
- `LogCanvas.Render:227-233`：`row = provider.TryGetRow(index)` 为 null 时画占位行号后直接 `continue`，**选中底色的绘制在 continue 之后**（:250-254）。
- 采集跟随模式下，视口贴底时底部新行的页可能尚未取回（异步 `GetPageAsync`），这些行处于占位状态；此时点击虽然 `_gesture.Click` 成功、选择集合里有该行，但画布不会为它画选中底色。
- 页数据到达后 `Changed` 会触发重绘、底色本应补上；【推测】若该行很快被后续滚动淘汰出视口，或 `Changed` 订阅在该路径未生效，用户就看到"点了没反应"。
- 验证：在 `Render` 的 `row is null` 分支前也画选中底色（选中判定不依赖行数据），看现象是否消失。

**候选 B · 结果集变化触发选中清空**
- `MainWindow.axaml.cs:492-495`：`Provider` 属性变化时 `_gesture.Reset()`（清选择 + 清锚点）。
- 采集开始（`Provider = live`）与停止提升时会触发；**采集期开启实时过滤**也会走 `MainViewModel.cs:1618 Provider = _filter.View ?? _fullView`，从而清空已选行。
- 这能解释「采集 + 过滤时选中突然消失」，但解释不了「无过滤时点不中」——需用户确认现象是否在开过滤后出现。

**候选 C · 贴底滚动与点击的时序竞争**
- `OnCaptureChanged` 每次新行都 `ScrollToBottom()`（:541-543）；若用户点击位置靠近底部，点击瞬间视口被新批次拉走，视觉上像"选不中/选错行"。
- 【推测】高频采集时更明显。验证：暂停跟随（上滚）后再点选，看是否正常。

### 3.4 待确认（需用户或实机验证）

1. 现象在**无过滤**的采集中是否出现？还是只在采集 + 实时过滤时出现？（区分候选 A/B）
2. 选中是「完全没有高亮」还是「高亮一闪而过」？（区分候选 A/C）
3. 选中后 Ctrl+C 能否复制？——若复制成功但无高亮，基本坐实候选 A（选择状态正确、绘制漏画）。依据已核对：`ClipboardCopy.CopyAsync` 走 `FetchRangeAsync`（`LivePageProvider.cs:172`，内部 `await GetPageAsync` 等待取页），而绘制走 `TryGetRow`（同文件 :97，当帧返回 null + 异步触发取页）；两者对「页未就绪」处理不同，故「能复制、无高亮」正是 A 的可观察特征。
4. 暂停跟随（向上滚一行）后点选是否正常？——验证候选 C。

## 3b 第 7 条：采集中要能标记（方向已定：放开）

### 3b.1 口径确认

- 用户 2026-12-05 在两种解读中**明确选选项 1**：希望采集中也能像文件视图一样标记。**不是**"禁用态提示/按钮不好"的实现缺陷。
- 这与第 6 条（选行本该可用、现在选不中）方向相反：第 6 条 spec 站在用户一边、按 bug 修；第 7 条 spec 明文禁止，属**需求变更**，必须走 OpenSpec change 改契约，不能走 bug 最短流程。
- 历史对照：`openspec/notes/archive/2026-12-02-BACKLOG-CAPTURE-LIVE-FILTER.md` Q3 曾把「采集期放开标记」列为方案丙、注明改动大，当时偏向拒绝；本次用户拍板翻转该决策。

### 3b.2 三层障碍（全部有代码支撑，非推测）

**障碍 1 · 引擎状态机（硬门禁）**
- `state.rs:92-105`：7 个标记 Op（Mark / Unmark / ClearMarks / NextMark / PrevMark / MarkCount / MarkBits）**只在 `Loaded` 放行**，采集三态 `Running / Stopping / Stopped` 全部 `INVALID_STATE`。
- 被三处测试钉死：`state.rs:157-166`（专门断言"采集三态标记仍拒"）、`:239-266`（`state_matrix_marks`）、`:269-365`（`state_matrix_matches_d23` 逐格表 `:325-351`）。放开要同步改这三处，否则 CI 必红。

**障碍 2 · 采集态没有 Payload（光改门禁还不够）**
- `marks_context()`（`source.rs:1361-1367`）与 `loaded_row_count()`（`:1370-1376`）都要求 `inner.payload` 存在，缺失即 `INVALID_STATE`。
- 采集态 `g.payload` 为 `None`——只有 `promote()` 在 `:1008-1011` 才 `indexer.into_payload()` 装入。所以只放开门禁，调用仍会在 `marks_context()` 二次失败。
- 行号校验 `mark()` 用 `payload.row_count()`（`:1281`）；采集态行数来自 `shared` 的实时段（`LiveMeta` / settle），需另开一条"实时行数"路径。

**障碍 3 · 采集态没有标记写入器与持久化身份**
- `install_marks_writer()`（`source.rs:2267-2307`）只在文件源装载路径 `load_source()`（`:1794`）调用；`promote()` 也没装。采集态标记只能停在内存位图，无 `.lcm` 落盘。
- `.lcm` 侧车（`marks_persist.rs:98-116`）存活规则依赖 head_hash + size + 逐条 offs/lens 复验；采集文件持续增长，身份与行索引都在变，"文件未变短"前提不成立。
- spec `logcore/marks/spec.md:184` 明文「代理暂存源与采集源 MUST NOT 持久化」，`:198-200` 有专设场景。

**障碍 4 · 宿主门控与范围**
- `MarksEnabled => HasRows && _marks is not null && !CaptureActive`（`MainViewModel.cs:199`）、`CanExportMarked` 同理带 `!CaptureActive`（:233）。
- 采集开始 `SetMarks(null)`（:1040）、`_source = null`（:1015）；提升后 `SetMarks(CreateMarkController(source))`（:1114）。
- 好消息：`ICaptureSession.Source` 已返回 `LogcoreSource?`（`CaptureController.cs:36-58`，真实句柄、替身为 null），而 `LogcoreSource` 实现 `IMarkStore`（`LogcoreSource.cs:26`）。**宿主接口不用改**，采集态直接用 `session.Source` 建 `MarkController` 即可。
- 入口：M 键（:570-579）、双击行号列（:621-643）、「仅看标记」CheckBox（`MainWindow.axaml:140`）、F2 导航（:648-）；当前都有门控/提示。
- `capture_marker`（`source.rs:436/886`）是采集落盘用的锁标记文件，与用户行标记无关，别误改。

### 3b.3 契约影响面（四处 spec）

| spec | 现状条款 | 放开后要改 |
| --- | --- | --- |
| `next/adb-capture` | `:106` 标记/仅看标记 MUST 禁用 + `:108-118` 两个场景；`:144/150` 提升后恢复 | 采集期改为可用；场景改写；提升后口径改为"继续可用" |
| `next/log-marks` | `:8-90` 标记入口、`:92-124` 视觉、`:126-140` 导航（过滤视图拒绝导航） | 增补采集态适用声明；行号换算在采集增长下的口径要写清 |
| `logcore/marks` | `:4` "本代只覆盖文件源"；`:132-155` 七操作仅装载态；`:184/198-200` 采集源不持久化 | 状态矩阵改为采集态放行；明确持久化是否纳入（见 3b.4 甲/丙） |
| `logcore/live-filter` | `:136` "页内标记状态 MUST 恒为未标记" + `:156-160` 场景；`:44/64-70` `markedOnly=true` 拒绝 | 若只做甲，`:136` 要改为"反映标记状态"；`:44` 的 `markedOnly` 拒绝可保留 |

另有 `state.rs` 三处测试、`MainViewModelMarksTests` 等 next 测试需要补采集态用例。

### 3b.4 范围决策（需用户拍板，按 §2.6 三要素）

**原因**：用户只说了"采集中能标记"，但底层有三层深水区，放开范围可大可小；"仅看标记"与持久化各有一个独立的语义坑，不该擅自全开。

**方案**：
- **甲 · 最小可用**：放开「标记 / 取消标记 + 页内标记状态可见 + F2 导航」，采集结束提升后标记保留；「仅看标记」仍不参与采集过滤、标记行导出仍禁用、不做采集期落盘。改状态机 + 实时行数路径 + next 门控 + 四处 spec 中的相关条款。
- **乙 · 加「仅看标记」**：在甲基础上让 `markedOnly` 参与采集期过滤。坑：`live-filter/spec.md:44` 规定查询条件开启时编译一次并固定，采集态标记动态变化下"成员集合冻结"语义要重定义（新标记的行进不进已开查询）。
- **丙 · 加持久化**：在乙基础上让标记随采集写 `.lcm`。坑：采集文件持续增长，head_hash/size/offs/lens 全部在变，存活规则要重新设计；取消/掉线/清空/重开都要定义标记生命周期。

**偏向**：**甲**。直接满足"采集中能标记"这个诉求，避开乙/丙两个最大语义坑，改动边界可控；乙/丙待甲验收后按实际需要再议。

### 3b.5 验证口径

- 黄金对拍：采集期标记的行号集合，在停止提升后与文件视图标记集合完全一致（提升不丢标记）。
- 状态机：采集三态（Running/Stopping/Stopped）逐态测七个标记 Op；关闭/作废/失败态仍按既有错误码。
- 双语：`LangScope.InZh` / `InEn` 各生成+断言一遍（AGENTS.md §一.4）。
- 不变量：标记变更不改变采集结果集成员、不打断采集取流、不影响实时过滤命中数。

## 3c 第 8 条：采集后前几次过滤结果乱（bug，根因指向宿主计数回写）

### 3c.1 需求口径与归因边界

- **用户原话**：开始采集后前几次过滤不好用，结果是乱的；只试用了 tag 过滤。
- **归因原则**：用户只给单点现象，不能据此判 core tag 匹配错。先按代码证据链定位——**最可疑的是宿主侧计数回写时序，不是引擎判定**。
- **先排除的两条**：
  - tag 字典 id 漂移：`segment.rs:137-150` 的 `tag_map` 只增不重排，已冻结段的 `tag_ids` 不会因新 tag 出现而错位；`scan_live_from`（`filter.rs:664-746`）与文件源 `scan_inner` 走同一套 `precheck` + `CompiledTag::hit_ids`。**tag 判定本身无独立 bug**。
  - core 结果集乱序：`query.rs:142-174` `append_snapshot` 只把命中行按文档序追加成块；`source.rs:2473-2491` 在 `publish_gate` 临界区内判定，契约 `live-filter:44/102` 钉死"严格升序、只追加"。已有测试覆盖回填期间推入不丢、并发追加无空洞。

### 3c.2 根因链（代码事实，按发生顺序）

**第 1 环 · 清空旧查询的计数不复位**
- 采集启动时 `_matchedTotalRows = 0`（`CaptureController.cs:523-525`）。
- 切过滤前调 `DrainEvents()`（`MainViewModel.cs:1230`），它只 `_session?.PollEvents()` **丢弃事件**（:178-181），**不清 `_matchedRows` / `_matchedTotalRows` / `_docTotalRows`**。
- 注释写的是"排空旧条件残留事件"，但字段保留的是**旧条件最后一次事件的值**。

**第 2 环 · 新视图用正确命中数建立，随即被旧计数覆盖**
- `ApplyAsync` 成功后 `View = new FilterPageProvider(opened.Query, opened.Hits, (long)docRows)`（`FilterController.cs:159`），`_hitCount` 此刻是**新查询的正确命中数**。
- `MainViewModel.cs:1238-1242` 紧接着读 `capture.FilterCounts` 并 `_filter.UpdateLiveCounts(...)`。此时采集会话还没发出新查询的 `filter_appended`（`live-filter:222-240` 明定**回填不产生该事件**），所以 `FilterCounts` 拿到的仍是**旧条件的命中总数**。
- `FilterPageProvider.UpdateCounts`（:51-63）是**无条件赋值** `_hitCount = hitCount`，不会拒绝回退。新视图行数被旧计数顶掉 → 与 `opened.Query` 的真实结果集不一致 → 取页/滚动/高亮全乱。

**第 3 环 · 每批采集变化重复覆盖**
- `OnCaptureChanged`（`MainViewModel.cs:1056-1066`）每次新行到达都读 `FilterCounts` → `UpdateLiveCounts` → `ViewRowCount = _filter.View?.TotalRows`。
- 若某批**无新增命中**，引擎按契约不产生 `filter_appended`（`source.rs:2511-2519` 只在 `matched > 0` 时推事件），`_matchedTotalRows` 保持旧值 → 又被写回视图。
- 只有下一批出现新命中、事件带新累计值，视图才被纠正——用户看到的就是"前几次乱、之后好像又好了"。

**为何 tag 过滤表现最明显**：tag 命中通常稀疏，前几批"无新增命中"概率高，纠正事件来得晚；关键词/级别过滤命中密集，容易被下一批事件掩盖。

### 3c.3 待确认（实机或定向测试）

1. 现象是否只在**切换过滤条件**（改 tag 重回车）后出现，而非首次开启？——是则坐实 3c.2 第 1/2 环。
2. 视图命中数是否曾**变小**（新条件理论上更多命中却显示更少）？——是则坐实无条件赋值回退。
3. 停止提升为文件视图后，同一条件是否立刻正常？——是则排除 core 判定，锁定采集态事件时序。
4. 【可选定向测试】替身会话按序产生「旧查询命中 5 → DrainEvents → 新查询回填命中 9（无事件）→ 一批无命中」，断言 `View.TotalRows == 9`。当前 `CaptureFilterBehaviorTests` 用假 `_openQuery`，未覆盖真实事件计数链路。

### 3c.4 候选修法（**不在探索阶段实现**）

- **甲（最小）**：`DrainEvents()` 同时把三个计数字段复位为 0；`ApplyAsync` 成功后**不用** `FilterCounts` 覆盖 `opened.Hits`（新查询的命中数是权威）。
- **乙（防御）**：`FilterPageProvider.UpdateCounts` 改为只增不减（`hitCount < _hitCount` 时忽略），并让 `UpdateLiveCounts` 只认"新到达的 `filter_appended` 事件"。
- **丙（根治）**：`FilterController` 自身维护"最近一次事件游标"，`FilterCounts` 带查询 token，跨查询事件直接丢弃——与第 6 条候选 B 的 `Provider` 变化重置属于同一类"陈旧状态污染"问题，可合并设计。

偏向 **甲 + 乙**：甲修根因、乙加护栏，改动局限宿主、无 spec delta（现有契约本就要求结果不乱）。丙留待第 6/8 条合并重构时再评估。

## 4 后续动作

- 第 6 条按 **bug 最短流程**处理（AGENTS.md §2.1）：定位 → 修复 → 测试 → 用户验收；若修复改变 `log-view-rendering` 已覆盖的行为才另补 spec delta change（目前看不需要）。
- 第 7 条**方向与范围均已定稿（放开 + 方案甲，2026-12-05 用户同意）**：按 §3b.4 的甲立项独立 change（跨 core + next 的较大改动，改四处 spec + 引擎状态机/实时行数路径 + next 门控）；「仅看标记」与采集期落盘不做。**不得**塞进 UI 微调 change。core 侧详见 `BACKLOG-CAPTURE-MARKS.md` §4 定稿段。
- 第 8 条按 **bug 最短流程**处理（AGENTS.md §2.1），但先做 §3c.3 定向测试坐实；与第 6 条都属"采集态陈旧状态污染"，修的时候可考虑一起定位，但各自独立验证。
- 第 1–5 条可合成一个 UI 微调 change；第 6 条建议**单独修**，避免与布局改动混在一起影响回归定位。
- 两条线均与 core 提速（`BACKLOG-CORE-FILTER-PERF.md`）独立，无依赖。
- `next-dlt-support` 已合入并归档（commit `b84a825`），第 1/4/5 条改动区域已包含其列集 / 布局结果，实施以当前 `master` 为基线。

## 5 交叉引用

- 完成度盘点与既有方向编号：`openspec/notes/2026-12-05-UI-DIRECTIONS.md`
- 行为契约：`openspec/specs/next/log-view-rendering/spec.md`（:75/:77-95/:119-121/:125/:149）、`openspec/specs/next/adb-capture/spec.md`（:104/:106/:144/:330/:370）、`openspec/specs/next/log-marks/spec.md`、`openspec/specs/logcore/marks/spec.md`（:132/:184/:198）、`openspec/specs/logcore/live-filter/spec.md`（:44/:136/:156）
- 性能对拍与 core 提速：`openspec/notes/2026-12-05-FILTER-PERF-PROBE.md`、`BACKLOG-CORE-FILTER-PERF.md`
- 实时过滤契约与实现：`openspec/specs/logcore/live-filter/spec.md`（:44/:102/:136/:222）、`crates/core/src/query.rs`（:142-174）、`crates/core/src/source.rs`（:1143-1204/:2473-2519）、`logcat-next/Next.App/Services/CaptureController.cs`（:168-196/:523-525）、`FilterPageProvider.cs`（:51-63）
