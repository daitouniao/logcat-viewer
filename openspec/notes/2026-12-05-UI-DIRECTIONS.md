# master 完成度盘点 · UI 可开发方向

- 状态：待评审（探索结论，不含实施）
- 日期：2026-12-05
- 关联：笔记 `2026-12-05-RUST-CORE-DIRECTIONS.md`（core 依赖与共享事实）、`2026-12-05-MCP-DIRECTIONS.md`（MCP 线）、`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`（O1–O9 归属）、`BACKLOG-NEXT-CORE-ADOPTION.md`（UI 后续计划 P1–P4）、`BACKLOG-APP-LIFECYCLE.md`（旧壳关闭路径）、`BACKLOG-DIR-TIMELINE.md`（目录时间轴）、`BACKLOG-ERROR-CLUSTERING.md`（错误聚类）；在途 change `logcore-crash-filter` / `logcore-crash-kind-inheritance`
- 验收结论：不适用（只做盘点与方向判断，不实施）

> 口径：以当前工作树（`master` @ `e3d8d60` + 未提交改动）的代码与规范为事实来源；测试数字取 `docs/TESTING.md` 最新记录（2026-12-04）并标出与当前代码的偏差；无法由代码证实的内容显式标【推测】。
> 成本粗估：小 ≤1 人日、中 1–4 人日、大 ≥5 人日（主观，仅用于排序，不含评审与测试排期）。
> 本文不替代任何 change：所有改 UI 交互、跨层或改公开契约的方向，实施前仍须按流程建 OpenSpec change。
> 本组笔记由同一份盘点拆分而来，分别承载 core / UI / MCP 三线：本文 = UI，`2026-12-05-RUST-CORE-DIRECTIONS.md` = Rust core，`2026-12-05-MCP-DIRECTIONS.md` = MCP。

## 0 结论速览

**产品侧**：可以发版的仍是**旧 WinForms 双 exe（`logcat.exe` + `logcat-andtools.exe`）**——稳定版 `V0.1.9`（2026-11-29），预发布 `V0.2.0-pre1`（2026-12-04，在 `V0.2.0` 分支，未并入 master）。仓库里同时存在**第三套 UI**（`logcat-next/`，Avalonia），与独立分发的 MCP 服务端（`mcp/`）一样，都**不在现有发布链里**，README / BUILDING 也完全没提。

| 交付线 | 成熟度 | 一句话依据 |
| --- | --- | --- |
| 旧 viewer + 工具箱 | **可发版（在售）** | 功能面最全，主仓 932 条测试 + 94.26% 行覆盖；缺口在关闭路径竞态、目录时间轴、错误聚类 |
| Avalonia next（`logcat-next/`） | **内部预览可用，不可发版** | 11 个 next capability 全部实现、410 条测试；但不在发布链、无单实例/窗口几何、DLT 打开列错位、无整结果集导出/崩溃面板 |

与 UI 相关的优先事项（跨线排序见 §4）：
1. next 的 DLT 列动态化 + 解码阶段 + `warnings`（U1，无 core 阻塞）——DLT 目前任何 UI 都不能正确显示；
2. next 导出当前过滤结果集（U2，无 core 阻塞）——绑定与作业封装已就绪，只差入口；
3. next 桌面集成：窗口几何/多屏、单实例、启动参数（U14）；
4. 文档/构建/CI 对齐 next（U18）；
5. 旧壳关闭路径重构（U13，B-APP-01 + B-APP-02）；
6. 「只看崩溃」（U3）与崩溃面板（U4）——被 core 的 R1 / R4 阻塞。

**next 的发版门槛**：U1 + U2 + U14 + U18 是「能交给人用」的最小集合；U3/U4 可后置但价值最高。

## 1 共享事实（UI 视角）

### 1.1 版本、分支与发布链

| 项 | 事实 |
| --- | --- |
| 当前分支 | `master` @ `e3d8d60`，与 `origin/master` 同点；无未推送提交 |
| 版本号 | `Directory.Build.props` = `0.1.9`；Cargo workspace = `0.1.9-pre1` |
| 稳定版 | `V0.1.9`（2026-11-29，tag 在 master 历史内） |
| 预发布 | `V0.2.0-pre1`（2026-12-04）在 `V0.2.0` 分支，**不在 master 历史内**；该分支相对 master 只多「版本号同步 5 处 + CI 修键」两笔，说明预发布内容就是当前 master 的工作 |
| 发布链范围 | 只发布 viewer + andtools 两个 exe；next 与 MCP 均无发布步骤 |

【待澄清】`V0.2.0` 相对 `0.1.9` 是「仅版本号策略性跃迁」还是「计划把 next / MCP 纳入 0.2.0 发布面」——仓库文档没有说明，属产品决策，见 §5 Q5。

### 1.2 工作树一致性债务（UI 相关摘录）

当前工作树不干净：`openspec/notes/BACKLOG-NEXT-CORE-ADOPTION.md`（UI 后续计划 P1–P4）已修改未提交；`testdata/`（1 GB 级）未被 `.gitignore` 覆盖；四套在途 change 与四篇笔记未入库；DLT 归档 change 产物未跟踪。完整清单、风险与建议见 `2026-12-05-RUST-CORE-DIRECTIONS.md` §1.2（跨线共享事实），治理决策见同笔记 Q6。

### 1.3 测试基线（UI）

| 套件 | 记录口径 | 备注 |
| --- | --- | --- |
| 主仓 `logcat.Tests` | **932**（en-US，2026-12-04 复验） | 行覆盖 94.26% / 分支 88.64% / 方法 92.77%（2026-11-08 采样，此后未重采） |
| `Next.Tests` | **410**（2026-12-04 合入后复验） | 独立口径，不与主仓相加 |

CI（`.github/workflows/ci.yml`）已跑 `Next.Tests`，但**不构建/发布 next 应用本体**，只是通过项目引用顺带编译。

### 1.4 在途 change（UI 相关）

| change | tasks | 状态 | 对 UI 的影响 |
| --- | --- | --- | --- |
| `logcore-crash-filter` | 0/14 | 未开工 | U3「只看崩溃」的直接前置（core 第八类 `crashKinds`，采集源显式拒绝 → 采集期禁用） |
| `logcore-crash-kind-inheritance` | 0/6 | 未开工（纯 spec） | next 对未知崩溃类别的呈现契约：按未知呈现、不得推断 |
| `mcp-crash-kinds` | 全部完成 | 代码已合入 master（`48ecc70`），未归档 | 无 UI 影响 |
| `mcp-crash-stats` | 0/17 | 未开工 | 无 UI 影响；其类别口径与 next 崩溃面板（U4）一致 |

### 1.5 规范与文档漂移（UI 相关）

1. **README 双版本完全不提 `logcat-next` 与 `mcp/`**，且项目结构仍写「Three sibling project directories」（`README.md:239-242`），实际是四个可运行工程（viewer / uicore / andtools / Next.App）+ 一个 Node 工程。
2. README 把 Rust core 目录写成 `logcore/`（`README.md:283`），实际 crate 在 `crates/core`。
3. **`docs/BUILDING.md` 没有 next 的构建/发布步骤**，也没有 MCP 的分发清单；`README.md` 的 `dotnet build logcat.slnx` 不会构建 next。
4. **规范与行为落差**：`openspec/specs/viewer/app-shutdown/spec.md` 要求关窗「无可感知停顿」，而旧壳在采集/筛选在途时固定等 2+2 秒（`logcat-viewer/frmMain.cs:1857,1860`，见 `BACKLOG-APP-LIFECYCLE.md` 的 B-APP-02）——规范未标注该已知缺陷。
5. **module 能力数**：`openspec/specs/next/` 实际 **11 个** capability（不是 12）；全仓 39 个 spec capability（logcore 11 / next 11 / viewer 7 / uicore 5 / mcp 4 / android-tools 1）。

## 2 完成度评估

### 2.1 旧 viewer + 工具箱（发布面）

**完成度：高（可发版）。** 功能覆盖：分块渐进加载、虚拟列表、六种文本格式、加载期过滤、独立非模态过滤窗、过滤收藏、F3 查找、F5 增量重载、崩溃汇总窗、结果集/标记行导出、复制原文/TSV、拖放、右键按 tag/PID/TID/分钟过滤、MRU、字号、窗口几何/多屏、单实例、文件代理、sidecar 缓存；工具箱（截图/录屏/双栏文件传输/APK/命令窗）独立完整。

**结构性事实**：

- 旧壳**不接 Rust core**：`logcat-viewer/Services/Logcore/*` 四个绑定文件无任何业务引用（全目录 grep `Logcore` 无命中），README 自述「not yet wired to the UI chain」。旧壳仍有自研 `LogParser` / `LogDocument` / `FilterEngine` / `CrashExtractor` 一套完整引擎。
- 因此 core 的新能力（DLT、崩溃类别过滤、作业导出、启动维护、采集）**进不了旧壳**；两套解析/过滤实现持续漂移，是当前最大的维护性风险。
- 已知硬伤：关窗竞态（B-APP-01，可能 `AccessViolation`）、关窗固定多等 2–4 秒（B-APP-02）、单实例需求归口错位（B-APP-03），三项均未编码。

### 2.3 Avalonia next

**完成度：内部预览级。** `openspec/specs/next/` 的 11 个 capability（adb-capture / app-lifecycle / app-storage / export-rows / load-progress / log-marks / log-view-rendering / message-filter / recent-files / ui-localization / ui-theme）**全部有实现与测试**；410 条测试全绿。已具备：打开/最近文件、采集（开始/停止/清空/另存/跟随/提升/掉线恢复/采集期实时过滤）、7 类过滤 + 自动生效、标记/仅看标记、多段选择与复制、标记行/选择行导出（进度/取消/原子替换）、完整记录窗（含崩溃三项）、崩溃角标与行底色、列宽拖拽持久化、三态主题、运行时双语、启动维护/退出收尾。

**为什么不能直接发版**：

| 缺口 | 证据 |
| --- | --- |
| 不在发布链 | 独立 `logcat-next.slnx`，不在 `logcat.slnx`；`docs/BUILDING.md` 无 next 打包步骤；`scripts/` 无发布脚本；README 无提及 |
| 桌面集成缺失 | 无单实例互斥（`Next.App/Program.cs:11-31`）；无窗口几何/多屏恢复（`NextSettingsService.cs:50-69` 只存 language/theme/recent/columnWidths） |
| DLT 打开列错位 | descriptor 不解析 `columns`/`format`/`warnings`（`Next.Interop/LogcoreModels.cs:9-33`），表头/列宽/画布硬编码 6 列（`ColumnLayout.cs:10-13`、`MainWindow.axaml:194-200`）；DLT 在 core 里 pid/tid 为 -1【推断：显示 7 列表头、PID/TID 出现 -1、Tag/Message 错列】 |
| 解码阶段未接 | `Stage::Decoding` 已存在（`crates/core/src/events.rs:19,30`），但 `LoadProgressView.cs:20-28` 只映射 5 个阶段，DLT 装载显示「处理中」 |
| 无整结果集导出 | 只有标记行/选择行（`MainWindow.axaml:75-76`）；`Next.Interop/LogcoreExportJob.cs` 已封装好但 App 零引用 |
| 无只看崩溃 | 过滤条件无崩溃维度（`FilterConditions.cs:24-43`），被在途 core change 阻塞 |
| 无崩溃/统计面板 | 无聚合代码；宿主全量扫描成本 3.5 s / 64.7 万行，1 GB 外推 90–100 s |
| 无设置面/查找/F5/拖放/右键菜单/过滤收藏 | 旧壳有对应能力，next 均未实现（对照见下） |

**旧壳有、next 没有**（迁移价值排序）：F3 查找、F5 增量重载、拖放打开、行右键菜单（复制 TSV / 按 tag/PID/TID/分钟过滤）、过滤收藏 + 独立过滤窗、崩溃汇总窗、整结果集导出、清空全部标记与过滤视图内导航、字号设置、窗口几何/单实例、文件代理、工具箱入口。
**next 有、旧壳没有**：三态主题、崩溃角标/行底色、多段选择、列宽持久化、采集停止原位提升/采集中清空/采集期实时过滤、启动维护与退出收尾。

### 2.5 交付链与文档

- **发布链只覆盖旧双 exe**：next 与 MCP 都没有版本发布步骤；`docs/BUILDING.md` 的版本同步 5 处也不含 next / MCP 版本。
- **README 只描述在售产品**：932 测试徽章、两个 exe、旧 UI 功能，没有 next/MCP/核心引擎说明；`docs/FEATURES.md` 仍是停维护状态（其中「MCP 接口」等条目的口径已被 Rust core + Node MCP 实现取代）。
- **规范质量高**：39 个 capability 均按「行为契约 + GIVEN/WHEN/THEN」写，未见「规范要求、代码完全没做」的条目；反向「代码有、规范未写」多属内部实现细节，符合既定口径。

## 3 可开发方向

> 成本为推测。所有改 UI 交互的方向都须先建 OpenSpec change。

### 3.1 补齐 next 未接能力（无 core 阻塞优先）

| # | 方向 | 用户价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| U1 | **DLT 收尾**：按 descriptor `columns` 动态声明列、接 `Stage::Decoding`、`warnings[]` 提示面 | DLT 从「打不开/错位」变成真正可看；格式降级有解释 | `crates/core/src/descriptor.rs:115-130`；`LogcoreModels.cs:9-33`；`LoadProgressView.cs:20-28`；`ColumnLayout.cs:10-13` | 中 | 否 |
| U2 | **导出当前过滤结果集**：命中查询顺序取页 → 流式写盘，入口与标记/选择导出的菜单关系待定 | 几十万行过滤结果一次交付 | `MainWindow.axaml:75-76`；`Next.Interop/LogcoreExportJob.cs`（App 零引用）；`BACKLOG-NEXT-CORE-ADOPTION.md` P3 | 中 | 否 |
| U3 | **只看崩溃**：过滤栏崩溃类别多选，发 `crashKinds`，采集期禁用 | 崩溃排查从翻找变成一键结果集 | `FilterConditions.cs:24-43`；在途 `logcore-crash-filter` | 中 | **是**（R1） |
| U4 | **崩溃/统计概览面板**：类别 × 异常 × 包名聚合 + 首末时间 + 点击跳转 | 从「grep 工具」变「分析工具」；旧壳已有 `CrashSummaryForm` 可参考 | next 无聚合代码；旧壳 `Forms/CrashSummaryForm.cs`、`Services/CrashAggregator.cs`；P4 | 大 | 期望 R4 |
| U5 | **设置面**：字号、自动生效开关、默认打开位置、启动参数等 | 长文阅读舒适度与习惯可保存；与旧壳体验对齐 | `MainWindow.axaml:70-87` 无 Settings；`NextSettingsService.cs:50-69` 仅 4 个键；字号硬编码 | 中 | 否 |

### 3.2 新交互能力（从旧壳迁移）

| # | 方向 | 用户价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| U6 | 查找下一个/上一个（F3），在当前结果集内定位 | 长文件高频；旧壳已有 | 旧壳 `frmMain.cs:1622-1658`；next 无 Find | 小-中 | 否 |
| U7 | F5 重新加载/增量追加 | 采集中或外部追加后不丢视图；旧壳核心卖点 | 旧壳 `frmMain.cs:156,1186`；core 当前文件源恒 `ReloadOnly` | 中 | 可能需要 R10 |
| U8 | 拖放打开文件 | 最高频打开方式之一 | 旧壳 `frmMain.cs:144,1837-1851`；next 无 DragDrop | 小 | 否 |
| U9 | 行右键菜单：复制原文/TSV、按 tag/PID/TID/分钟过滤、标记/详情 | 「看到就筛、就拷」的排查闭环 | 旧壳 `frmMain.cs:1548-1579`；next 无 ContextMenu；`CopyTextBuilder.cs:10-28` 仅原文 | 小-中 | 否 |
| U10 | 过滤收藏 + 独立非模态过滤窗 | 反复查同一 bug 时一键复用；主区域全留日志 | 旧壳 `frmMain.cs:690-726`、`Forms/FilterDialog.cs` | 中 | 否 |
| U11 | 过滤视图内标记导航 + 清空全部标记 | 过滤后仍能逐条核对；一次清空 | next `MainViewModel.cs:1385-1391` 在过滤时拒绝导航；无 ClearMarks UI | 小-中 | 否 |
| U12 | 工具箱入口（从 next 拉起 `logcat-andtools.exe`） | 新壳用户不必回旧壳用设备工具 | 旧壳 `AndToolsLauncher.cs`；next 无 | 小 | 否 |

### 3.3 体验与性能

| # | 方向 | 用户价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| U13 | **旧壳关闭路径重构**（B-APP-01 + B-APP-02 合并） | 消除关窗崩溃风险与固定 2–4 秒停顿；兑现 `app-shutdown` 规范 | `frmMain.cs:1852-1871`、`frmMain.Load.cs:37-103`；`specs/viewer/app-shutdown` | 中 | 否 |
| U14 | next 桌面集成：窗口几何/多屏恢复、单实例、文件关联/启动参数 | 与旧壳同级的日常体验 | `Next.App/Program.cs:11-31`；`NextSettingsService.cs:50-69` | 小-中 | 否 |
| U15 | next i18n 泄漏修正：状态/导出失败原因不再硬编码中文 | 英文界面不出现中文/内部键 | `MainViewModel.cs`（「采集会话不可用」）、`RowSetExporter.cs:166`、`AdbService.cs:86,92,135` | 小 | 否 |
| U16 | 旧壳渲染/加载性能收尾（若继续维护） | 大文件滚动与加载体感 | 旧壳自有引擎，性能轨道已有历史优化 | 中 | 否 |

### 3.4 旧壳维护 / 产品路线

| # | 方向 | 说明 | 证据 | 成本 |
| --- | --- | --- | --- | --- |
| U17 | **决定旧壳定位**：分阶段接 core，或冻结为新能力只进 next | 终止两套解析/过滤并行维护；决定 DLT/崩溃类别/目录时间轴落在哪个壳 | 旧壳 core 绑定死代码；`README.md:310` | 接入=大 / 冻结=小 |
| U18 | 文档/构建/CI 对齐 next | README 项目结构与「第三个 UI」、BUILDING 增加 next 构建/发布、明确 `logcat.slnx` 与独立 slnx 的关系 | `README.md:239-242`；`docs/BUILDING.md`；`logcat.slnx`；CI 已跑 `Next.Tests` | 小 |
| U19 | 目录时间轴 B2（先做 M1 时间覆盖扫描 + 目录面板） | 300–500 MB/多文件目录里「找时间点在哪个文件」 | `BACKLOG-DIR-TIMELINE.md`；两个壳都只有单文件打开 | M1 中 → 全量 大 |
| U20 | 错误聚类 B4（先 F-08 时间轴热力图，再 F-07 掩码 + F-06 指纹） | 从「列出命中」到「87 次崩溃前 80 次同源」 | `BACKLOG-ERROR-CLUSTERING.md`；旧壳只有 `CrashAggregator` | 中 |

### 3.5 方向判断

- **next 的发版门槛**：U1 + U2 + U14 + U18 是「能交给人用」的最小集合；U3/U4 可后置但价值最高。
- **旧壳要么接 core、要么冻结**：现在「旧壳有完整功能但不接 core、next 接 core 但功能不全」是最贵的状态；U17 应尽早拍板（§5 Q1）。
- **迁移顺序建议**：U1/U2（无阻塞）→ U18/U15/U12/U8/U9/U6（低成本补平）→ U14/U5 → U13/U19 → U4。

## 4 路线与依赖（UI 部分）

| 阶段 | UI 相关内容 | 说明 |
| --- | --- | --- |
| **P0 立即** | U15 i18n 泄漏修正；文档数字校正 | 多数 ≤1 文件 |
| **P1 下一批** | U1 DLT 收尾 + U2 整结果集导出；U18/U14 next 基础集成；U13 旧壳关闭路径 | 三条线可并行；U1/U2 是 next 可发版的关键 |
| **P2 能力扩展** | U4 崩溃面板（期望 R4） | 分析类能力的主干 |
| **P3 大改动/新形态** | U17 旧壳定位决策；R21/U19 目录时间轴 | 需独立 change + 规范 delta |
| **并行长期** | U8/U9/U10/U11 交互迁移、U20 错误聚类 | 可与功能线并行 |

**依赖关系（关键路径，全三线）**：

```
R2（判据/归属） ──→ R1（crashKinds 过滤） ──→ M11（MCP 描述） ──→ M7（crashes/summarize）
                                     └──────→ U3（只看崩溃）
R4（聚合原语） ──→ U4（崩溃面板）/ M7 实现替换
R18/M17（可选符号） ──→ R7 / 任何新增 ABI 导出
U1（DLT 列） ──→ DLT 在 next 可用 ──→ R8（DLT 字段扩展）
U2（整结果集导出） ──→ next 可发版最小集合
```

## 5 待拍板问题（UI 相关）

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。core 侧决策（Q2/Q3/Q4/Q6）见 `2026-12-05-RUST-CORE-DIRECTIONS.md` 与 `2026-12-05-MCP-DIRECTIONS.md`。

**Q1 旧壳与 next 的产品路线**
- 原因：两套 UI 并行，旧壳功能全但不接 core，next 接 core 但功能不全；继续并行会让 core 新能力只能服务一半宿主。
- 方案：甲 旧壳冻结（只修 bug），新能力只进 next，逐步迁移；乙 旧壳分阶段接 core；丙 维持并行、两套都补。
- 偏向：甲。成本最低且不与 next 的既有投入冲突；但需先让 next 达到可发版门槛（U1/U2/U14/U18）。

**Q5 `V0.2.0` 发版范围**
- 原因：`V0.2.0-pre1` 已在分支上，但发布链仍只打旧双 exe；next/MCP 是否进入该版本没有文档。
- 方案：甲 0.2.0 仍只发旧双 exe（next/MCP 继续独立分发）；乙 0.2.0 把 next 纳入发布链并行发布；丙 0.2.0 只做旧壳修复，next 单独立版本。
- 偏向：甲 + 为 next 单独立发布口径；在 next 达到 U1/U2/U14/U18 前不并入主包。

## 6 交叉引用

- 同组笔记：`2026-12-05-RUST-CORE-DIRECTIONS.md`（R1/R2/R4/R5/R10/R18、Q2/Q3/Q4/Q6）、`2026-12-05-MCP-DIRECTIONS.md`（M1–M19、Q2/Q3/Q4）
- 崩溃类别三层分工与 O1–O9 归属：`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`
- UI 后续计划 P1–P4：`BACKLOG-NEXT-CORE-ADOPTION.md`
- 关闭路径遗留项：`BACKLOG-APP-LIFECYCLE.md`
- 目录时间轴：`BACKLOG-DIR-TIMELINE.md`；错误聚类：`BACKLOG-ERROR-CLUSTERING.md`
- 规范：`openspec/specs/next/*`、`openspec/specs/viewer/*`、`openspec/specs/uicore/*`
- 在途 change：`openspec/changes/logcore-crash-filter`、`logcore-crash-kind-inheritance`
