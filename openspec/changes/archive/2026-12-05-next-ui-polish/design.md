# Design

## Context

- 目标宿主为 `logcat-next/Next.App`（Avalonia 新壳）；动机与范围见 [proposal.md](proposal.md)，本 change 无规范契约变更（`.openspec.yaml` 声明 `skip_specs: true`）。
- 需求来源：`openspec/notes/2026-12-05-NEXT-UI-POLISH.md` 第 1–6、8 条；该文件同时记录第 7 条（采集期标记放开）与性能线，二者不在本 change 内。
- 级别色现状：`DesignTokens.axaml` 的 `Level.X` 前景 token 在浅色 / 深色两套主题均已定义，并被 `ui-theme` 规范钉为「日志领域色可读」；当前只用于染级别列字母（`LogCanvas.cs:284-285`）。
- 选中绘制现状：`LogCanvas.Render` 在 `row = provider.TryGetRow(index)` 返回 null 时画占位行号后直接 `continue`（:234-240），选中底色绘制在其后（:257-260）；手势与绘制都用视图行号，`LogCanvas` 订阅 `Selection.Changed` → `InvalidateVisual`（:143-153）。
- 过滤计数现状：`CaptureController.DrainEvents()` 只轮询丢事件、不清三个计数字段（`MainViewModel.cs:1377` 调用）；`ApplyAsync` 用 `opened.Hits` 建视图后又被 `capture.FilterCounts` 覆盖（`MainViewModel.cs:1387-1388`）；`FilterPageProvider.UpdateCounts` 无条件赋值（:51-63）。引擎契约明定回填不产生 `filter_appended`，只有 `matched > 0` 的批次才推事件。
- 基线：`next-dlt-support` 已合入并归档（`b84a825`），第 1/4/5 条的改动区域已包含它的列集 / 布局结果，实施以当前 `master` 为准。

## Goals / Non-Goals

**Goals:**

- 把一批独立的 UI 微调收口在一个 change 内，逐条可独立验证、互不干扰回归定位。
- 修复两个采集态缺陷，且不引入引擎改动、不改既有行为契约。
- 级别整行着色在两套主题下都可读，不淹没崩溃类别与标记状态。

**Non-Goals:**

- 不放开采集期标记（第 7 条，引擎侧障碍，另记 `BACKLOG-CAPTURE-MARKS.md`）。
- 不优化引擎过滤热路径。
- 不新增底色语义；不改列布局结构（列宽 / 列起点 / 分隔线 / 行高）。

## Decisions

### D1 整行着色用现有 `Level.X` 前景 token，不新增 token、不铺底色

把行号、时间、PID、TID、Tag、正文各列原本传 `muted` / `primary` 的地方换成该行级别对应的 `levelBrush`；级别字母列沿用现状。崩溃角标保留自身语义色、标记行行号保留 `markTextBrush`，级别色只作用于纯文本列。

- 理由：`Level.X` 已按主题定义且被 `ui-theme` 钉为可读的领域色，复用即满足「主题切换即时刷新」「两套主题可读」，零新增契约。
- 规避：铺底色会触犯 `next/log-view-rendering` 的「非崩溃记录 MUST NOT 显示角标或底色」，故只改文字前景。
- 风险：`Level.X` 为级别字母（短文本）设计，铺到长正文（浅色主题 Verbose 灰 / Info 绿）可能偏淡或刺眼；**决策已定：采用甲——接受现有 token**，实施时在两套主题下人工核对长文本观感，不可读则**停下上报**（tasks 1.3），不自行在本 change 内新增 token。若确认需新增整行专用 token（方案乙），会引入 `ui-theme` 契约变更，须拆出带 spec delta 的独立 change。

### D2 最近菜单显示上限调大，条目数不动

把 `RecentFilesMenu.MaxDisplayLength` 从 80 调大到 **120**（已定），中部省略策略不变。

- 理由：`next/recent-files` 只钉「最多 10 条」与「路径原样保存显示」，不规定显示长度，属实现取舍；120 是固定值、可断言，与既有常量模式一致。
- 备选：按窗口宽度自适应 —— 行为随窗口漂移、难写断言，本期不做。

### D3 另存为纯移位，共用同一命令与可用性判定

XAML 层把按钮从采集工具栏移到 File 菜单，`OnSaveAsClick` / `CanSaveAs` 绑定不变。

- 理由：行为契约（采集期禁用、提升后可用）在 `next/adb-capture` 已定义，位置未规定，纯移位不改契约。
- 注意：菜单项须走与工具栏按钮同一 `CanSaveAs` 门控，避免 File 菜单里出现采集期可点却报错的入口。

### D4 设备列表右移加宽，纯 XAML 布局

ComboBox 从工具栏最左移到按钮行最右，宽度从 220 调到 **300**（已定）。

- 理由：纯布局，不改设备切换逻辑；与 D1 同属呈现层；固定宽度可断言，与既有固定宽模式一致。
- 注意：与 `next-dlt-support` 的列集 / 布局改动同区域，其已合入，实施时以当前 `master` 为基线。

### D5 第 6 条：选中底色绘制与行数据就绪解耦（候选 A 优先，验证前置）

笔记列了三个候选，按可能性排序：

- **候选 A（最可疑，有代码支撑）**：`TryGetRow` 返回 null 时 `continue` 跳过选中底色绘制。修法是把选中判定提到行数据获取之前——选中底色与锚点只依赖视图行号，不依赖 `TryGetRow` 成功；占位行也应显示选中态。
- **候选 B**：`Provider` 属性变化触发 `_gesture.Reset()`（`MainWindow.axaml.cs:571-574`），采集期开实时过滤会经 `MainViewModel.cs:1765` 赋值 `Provider` 而清空选择。
- **候选 C**：`OnCaptureChanged` 每次新行 `ScrollToBottom()`（`MainWindow.axaml.cs:608/622`）与点击时序竞争。

实施顺序（**先验证再修，不凭推测落代码**）：
1. 先加决策级用例：把「选中底色判定是否依赖行数据就绪」抽成纯函数（类似既有 `CrashPaint.For`），断言页未就绪的视图行仍判为绘制选中态。用例必红才动手（坐实 A）。
2. 若 A 用例无法复现或修复后现象仍在，转查 B：`Provider` 变化时的 `Reset()` 在采集 + 过滤路径是否误触发，加用例验证「采集期过滤切换后选择保留」。
3. C 属时序竞争，难以稳定自动化；若 A/B 修复后实机正常则不动。
4. 像素级高亮不在自动测试范围（现有 `Next.Tests` 均为决策函数级，无画布像素断言基础设施），留实机验收（见本文件末尾）。

- 理由：spec `next/log-view-rendering:75` 要求按行选择、`:119-121` 要求采集增长不清空选择，实现违背契约，属 bug 修复，不改 spec。
- 关键验证锚点：选中后 Ctrl+C 能否复制——**能复制但无高亮即坐实 A**。依据：`ClipboardCopy.CopyAsync` 走 `FetchRangeAsync`（`LivePageProvider.cs:172`），其用 `await GetPageAsync` 主动等待取页，页未就绪也能取回；而绘制走 `TryGetRow`（同文件 :97），当帧返回 null 且只异步触发取页。两者对「未就绪」的处理不同，正是"A 成立"的可观察特征。

### D6 第 8 条：切过滤时计数不与结果集脱节（甲 + 乙，验证前置）

根因链（代码事实，见笔记 §3c）：`DrainEvents()` 丢事件却不清计数字段 → `ApplyAsync` 用 `opened.Hits` 建对视图后又被旧 `FilterCounts` 覆盖 → 无新增命中的批次旧值反复写回。tag 命中稀疏最易撞上。

- **甲（修根因）**：切过滤时 `DrainEvents()` 同时把三个计数字段复位；`ApplyAsync` 成功后不以 `FilterCounts` 覆盖 `opened.Hits`（新查询开启命中数是权威）。
- **乙（加护栏）**：`FilterPageProvider.UpdateCounts` 改为只增不减（`hitCount < _hitCount` 时忽略），使晚到的旧计数无法回退视图行数。
- 丙（查询 token 化的事件游标）与第 6 条候选 B 同属「陈旧状态污染」，本 change 不做，留待两者合并重构时评估。

实施前置：先加定向用例——旧查询命中 5 → 切条件 → 新查询回填命中 9 且无事件 → 一批无命中，断言 `View.TotalRows == 9`；用例必红再修。

- 理由：两条都在宿主侧、无 spec delta；甲去根因、乙防回归，改动可控。
- 边界：只改采集态路径；若共用代码影响文件视图，须证明无害，否则拆分支。

### D7 无 spec delta，声明 `skip_specs: true`

所有条目要么是规范未规定的布局 / 显示取舍，要么是修复实现违背既有契约，均不改行为契约本身。

- 理由：符合 `openspec/config.yaml`「规范只写行为契约、实现取舍归 design」的冻结粒度。
- 效果：`openspec validate next-ui-polish --strict` 应通过，无 specs 目录。

### 决策定稿（2026-12-05 用户同意偏向）

| # | 决策项 | 定稿 | 落点 |
| --- | --- | --- | --- |
| 1 | 最近菜单显示上限 | 固定 120 | D2 / tasks 1.4 |
| 2 | 设备列表宽度 | 固定 300 | D4 / tasks 1.6 |
| 3 | 整行级别色兜底 | 甲：接受现有 `Level.X`，实机核对，不可读则停下上报 | D1 / tasks 1.3 |
| 4 | 第 7 条 core 范围（关联项，不在本 change） | 甲：标记/取消 + 页内状态 + F2 导航，不做「仅看标记」与落盘 | `BACKLOG-CAPTURE-MARKS.md` §4 |

## 验证口径

- 呈现类：级别整行色在浅 / 深两套主题各断言一遍；菜单路径、另存为入口、设备列表位置各加决策 / 绑定断言。
- 缺陷类：第 6、8 条先加决策级复现用例、确认必红，再修至全绿；两条均不新增提示文案，故不触发双语断言。若实现中确实新增了 `Loc.*` 文案，则按 AGENTS.md §一.4 补 `LangScope.InZh` / `InEn` 各生成 + 断言一遍。
- 全量：`Next.Tests` 全绿；主仓测试与 en-US 全量相对基线无新增失败（口径见 `docs/TESTING.md`）；构建 0 错误。
- 实机（用户侧）：采集中进行点选 + Ctrl+C、采集期反复切 tag 过滤，确认现象消失——AI 不自行判定验收通过。
