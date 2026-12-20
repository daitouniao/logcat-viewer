# 新壳（Avalonia next）对齐旧壳（WinForms）差距盘点

- 状态：待评审（探索结论，不含实施）；**2026-12-06 晚按 master @ `7c9097b` 二次复核**；**2026-12-07 更新：Q3 文件代理拍板（接入；设置菜单 + 文件代理子菜单；MCP 复用 UI 设置；core 若需改动并入同一 change），登记 A13，落点见 `2026-12-07-FILE-PROXY-ADOPTION.md`；A2/A3/A4/A5/A8/A10/A13 按归档记录标已落地**；**2026-12-20：A7 决策不做（正文条件自动生效使 F3 退化为「下一行」），已撤销对应 change**
- 日期：2026-12-06
- 关联：`archive/2026-12-05-UI-DIRECTIONS.md`（U1–U20 方向与旧壳定位决策 Q1/Q5）、`archive/2026-12-05-RUST-CORE-DIRECTIONS.md`（R1–R21 core 缺口）、`archive/BACKLOG-NEXT-CORE-ADOPTION.md`（P1–P4 承接卡）；无在途 change（`next-stats-crash-panel` 等均已归档）
- 验收结论：不适用（只做差距盘点与归属划分，不实施）

> 口径：以当前工作树 `master` 代码为事实来源，逐项核对 next 实现与 core 契约；与 2026-12-05 方向笔记有出入的地方，已按今日代码复核并标注。无法由代码证实的内容显式标【推测】。
> 归属标记：**UI** = 纯宿主/界面补齐；**core** = 引擎需补能力；**双方** = 契约与宿主都要动。
> 成本粗估：小 ≤1 人日、中 1–4 人日、大 ≥5 人日（主观，不含评审与测试排期）。
> 本文不替代任何 change：凡改 UI 交互、跨层或改公开契约，实施前仍须按流程建 OpenSpec change。

## 0 结论速览

旧 WinForms 双 exe（`logcat.exe` + `logcat-andtools.exe`）是当前唯一可发版功能面；新壳 `logcat-next/`（Avalonia 11.3 / net10.0）经 `Next.Interop` 走 Rust core，已具备主链路预览能力。

**本轮复核确认已补齐（相对 12-05 笔记的增量）**：

- 拖放打开文件（`drag-drop-open` 已归档，`FileDropResolver` + 主窗口 Drop 事件已接线）。
- DLT 宿主收尾：descriptor 列集已动态采纳（`ApplyColumnSet` 消费 `descriptor.Columns`）、`Stage::Decoding` 已映射、`warnings[]` 已存宿主（`next-dlt-support` 已归档）。
- 标记导航 F2 / Shift+F2、崩溃角标与行底色、崩溃详情三项、三态主题、运行时双语、采集链路（开始/停止/清空/重试/刷新/另存/跟随/采集期实时过滤）、标记行/选择行导出、最近文件、列宽拖拽持久化、启动维护与退出收尾。
- **12-06 当日新增**：过滤语义补齐（or/and、大小写、排除，含 PID/TID 排除）、复制为表格行（TSV）、清空全部标记（`next-filter-copy-marks`）；i18n 泄漏修正（`next-i18n-leak-fix`）；文件外部变更检测 + F5 整份重载（`next-file-change-reload`，Q2 按丙落地）；采集态过滤 BUSY 重试（`next-filter-busy-retry`）；统计/崩溃概览面板（`next-stats-crash-panel`）；过滤行对齐与选项钮布局修正（`next-filter-boundary-align` 等）。

**剩余差距分三类**：

- **A 类（core 已就绪，纯 UI 补齐，无阻塞）**：时间区间入口、只看崩溃入口、整结果集导出、右键菜单扩展（现仅复制原文/表格两项）、查找、过滤收藏、桌面集成（几何/单实例/字号/设置面）。
- **B 类（在途/部分落地）**：无——统计与崩溃概览面板已落地（`next-stats-crash-panel` 2026-12-06 合入并归档，merge abe8859 / 归档 6b239f8）。
- **C 类（core 待补，阻塞或支撑未来对齐）**：文件源增量追加（F5 增量重载，现以整份重载兜底）、目录多文件扫描、错误聚类、DLT 侧车缓存等。**原 C2 采集期崩溃下推、C3 导出形态、C4 UTF-16、C8 崩溃上下文均已于 12-06 归档**，转为宿主接入项（见 §3.2）。
- **决策记录（2026-12-06 用户拍板）**：next 与工具箱不再绑定——A11 工具箱拉起入口不做，Q1 按丙（工具箱维持独立）。

## 1 逐项对照表（旧壳能力 → next 现状）

### 1.1 打开与装载

| 旧壳能力 | next 现状 | 归属 | 备注 / 依据 |
| --- | --- | --- | --- |
| 打开日志文件、MRU 最近文件 | 已落地 | — | `RecentFilesMenu` / `RecentFilesList`，`recent-files` capability |
| 拖放文件到窗口打开 | 已落地 | — | `FileDropResolver` + `OnFileDrop`，`drag-drop-open` capability |
| 分块渐进加载、可取消进度条 | 已落地 | — | `LogFileLoader` / `LoadProgressView` / `load-progress` |
| 六种文本格式自动识别 | 已落地 | — | core 解析，宿主分页渲染 |
| DLT 解码显示（动态列 / 解码阶段 / 降级提示） | 已落地 | — | descriptor 列集采纳、`StageDecoding`、`_decodeWarnings`；DLT 字段面扩展（session id/ECU/non-verbose）仍属 core R8 |
| 虚拟列表、大文件低内存滚动 | 已落地 | — | `LogCanvas` + 分页取数 |

### 1.2 过滤

| 旧壳能力 | next 现状 | 归属 | 备注 / 依据 |
| --- | --- | --- | --- |
| 级别 V/D/I/W/E/F/A 开关 | 已落地 | — | `LevelButton` + `LevelMask` |
| Tag / Message 关键词输入 | 已落地 | — | `FilterTextOptions`（op/case/exclude）已接 `BuildPayload` |
| 多关键词 or / and 组合 | 已落地 | — | `next-filter-copy-marks`（2026-12-06 归档） |
| 区分大小写 / 忽略大小写 | 已落地 | — | 同上；默认忽略大小写，与旧壳对齐 |
| 排除模式（剔除命中项） | 已落地 | — | 同上 |
| PID / TID 多值、可排除 | 已落地 | — | `PidExclude` / `TidExclude` 已透传 |
| 分钟过滤（如 `05 20`） | 已落地 | — | `MinuteBox` / `Minutes` |
| 时间区间过滤（from/to） | 已落地 | — | `next-filter-time-crash`（2026-12-06 归档），采集态时间输入禁用 |
| 只看崩溃（崩溃类别多选） | 已落地 | — | 同上；采集态崩溃类别保持可用，采集期下推 core 已落地（`logcore-collect-crash-filter`） |
| 仅看标记行 | 已落地 | — | `MarkedOnly` / `MarkedOnlyEnabled` |
| 过滤收藏（Tag / Message 各最多 60） | 缺失 | UI | 旧壳 `FavoritesStore.TagFilters/MsgFilters`；next 无收藏存储与入口 |
| 独立非模态过滤窗 | 缺失 | UI | 旧壳 `FilterDialog` 悬浮窗；next 过滤条件内联在主窗口 |
| 输入防抖自动生效 | 已落地 | — | `FilterAutoApplyTimer` |

### 1.3 标记、查看与复制

| 旧壳能力 | next 现状 | 归属 | 备注 / 依据 |
| --- | --- | --- | --- |
| 标记 / 取消标记（快捷键、双击行号列） | 已落地 | — | `ToggleMark` / `MarkController` |
| 标记导航 F2 / Shift+F2 | 部分 | UI | 全量视图可用；过滤视图当前拒绝导航并提示。旧壳行为已复核（结果集内视图序导航、环绕），next 契约待拍板（见 §4 Q4） |
| 清空全部标记 | 已落地 | — | `next-filter-copy-marks`（2026-12-06 归档） |
| 完整记录详情窗 | 已落地 | — | `RecordDetailWindow`，含崩溃三项 |
| 复制选中行原文 | 已落地 | — | `CopyTextBuilder`（Raw UTF-8，与旧壳同口径） |
| 复制为 TSV 表格行 | 已落地 | — | `next-filter-copy-marks`（2026-12-06 归档），列拼装跟随 descriptor |
| 行右键菜单（复制 TSV、按 tag/PID/TID/分钟过滤、标记、详情） | 部分 | UI | `BuildLogContextMenu` 仅「复制原文 / 复制表格」两项；按列过滤、标记、详情动作缺失 |
| F3 / Shift+F3 结果集内查找上一个/下一个 | 缺失 | UI（可能需 core） | 旧壳 `frmMain` 查找；next 无 Find。是否需要 core 定位原语，还是宿主在结果集内扫描即可，待探针确认【推测：纯宿主可做】 |

### 1.4 导出与统计

| 旧壳能力 | next 现状 | 归属 | 备注 / 依据 |
| --- | --- | --- | --- |
| 导出标记行 | 已落地 | — | `ExportMarkedAsync` / `export-rows` |
| 导出选择行 | 已落地 | — | `ExportSelectedAsync` |
| 导出当前过滤结果集 | 已落地 | — | `next-export-result-set`（2026-12-06 归档）：接 `LogcoreExportJob` 带选项导出（format/columns/gzip + 选项对话框 + 三入口门控） |
| 崩溃汇总窗（☠ 行分组、点击跳转） | 已落地 | — | `next-stats-crash-panel`（2026-12-06 归档）：四维分布 + 崩溃清单 + 类别筛选 + 条目定位，走 core `aggregate`/`crashes` 原语 |
| 崩溃角标 / 行底色 | 已落地 | — | `CrashBadge` / `CrashPaint` |
| 错误聚类（同源崩溃归并、指纹/掩码） | 缺失 | core + UI | 见 `BACKLOG-ERROR-CLUSTERING.md`；旧壳仅有 `CrashAggregator` 粗聚合，属长期方向，不在首发对齐范围 |

### 1.5 采集与设备

| 旧壳能力 | next 现状 | 归属 | 备注 / 依据 |
| --- | --- | --- | --- |
| 采集开始 / 停止 / 清空 / 重试恢复 / 设备刷新 / 另存 / 跟随 | 已落地 | — | `CaptureController` / `AdbService` / `adb-capture` |
| 采集期实时过滤、清空日志 | 已落地 | — | `LivePageProvider` / `CaptureFilterBehavior` |
| 设备工具箱入口（截图 / 录屏 / 双栏文件传输 / APK 安装卸载 / 命令窗） | 缺失 | UI | 工具箱为独立 `logcat-andtools.exe`；next 无拉起入口。复用旧 exe 还是整体迁入 next，见 §4 Q1 |
| 文件代理（经代理中转拉取日志） | 缺失 | 双方 | 旧壳 `FileProxyService` / `FileProxyDialog`；core 有 proxy 支持面，next 宿主未接。使用面待确认，见 §4 Q3 |

### 1.6 桌面集成与偏好

| 旧壳能力 | next 现状 | 归属 | 备注 / 依据 |
| --- | --- | --- | --- |
| 窗口位置 / 尺寸 / 多屏恢复 | 缺失 | UI | `NextSettingsService` 仅存 language/theme/recent/columnWidths，无几何键 |
| 单实例互斥 + 二次拉起前置 | 缺失 | UI | 旧壳 `SingleInstance`；next `Program.cs` 无互斥 |
| 字号设置（9/10/11/12/14） | 缺失 | UI | next 字号硬编码 |
| 设置面（默认打开位置等） | 缺失 | UI | 无 Settings 视图 |
| 三态主题（浅 / 深 / 跟随系统） | 已落地（next 独有） | — | 旧壳无主题切换 |
| 运行时双语切换、持久化 | 已落地 | — | `LocalizationService` / `ui-localization` |
| 列宽拖拽持久化（按格式分组） | 已落地 | — | `ColumnWidthsByFormat` |
| 启动维护 / 退出收尾 | 已落地 | — | `AppLifecycle` / `Next.Interop.LogcoreMaintenance` |
| i18n 泄漏（状态/失败原因硬编码中文、内部键外露） | 已落地 | — | `next-i18n-leak-fix`（2026-12-06 归档）：状态栏与失败提示不再硬编码中文、内部标识不呈现 |

## 2 UI 待办（A 类：core 已就绪，纯宿主补齐）

> 均无 core 阻塞，可按「用户可感知 × 成本」排；每条实施前另立 change。

| # | 事项 | 用户价值 | 成本 | 前置 / 备注 |
| --- | --- | --- | --- | --- |
| ~~A1~~ | ~~过滤语义补齐~~ | **已落地**（`next-filter-copy-marks`，2026-12-06 归档） | — | or/and、大小写、排除、PID/TID 排除均已透传 |
| ~~A2~~ | ~~时间区间过滤入口（from/to）~~ | **已落地**（`next-filter-time-crash`，2026-12-06 归档） | — | — |
| ~~A3~~ | ~~只看崩溃入口（崩溃类别多选）~~ | **已落地**（同上） | — | — |
| ~~A4~~ | ~~导出当前过滤结果集~~ | **已落地**（`next-export-result-set`，2026-12-06 归档，含 format/columns/gzip） | — | — |
| A5 | 行右键菜单扩展：按 tag/PID/TID 过滤、标记、详情 | 排查闭环 | 小-中 | **在途 change `next-row-context-menu`**（范围含 tag / PID / TID + 标记 + 详情，**不含分钟**）；复制原文/表格两项已在 |
| ~~A6~~ | ~~复制 TSV 表格行~~ | **已落地**（`next-filter-copy-marks`） | — | — |
| ~~A7~~ | ~~结果集内查找上一个/下一个（F3）~~ | **已决策不做（2026-12-20）**：新壳正文条件自动生效（约 300 ms），框内检索词必然已进入过滤条件——过滤视图里每行都命中，F3 退化为「下一行」；排除模式下更会永不命中。旧壳可用是因为其自动过滤默认关闭。除非改为独立查找条，否则不再立项。 | — | 已撤销 change `next-find-in-results`（未归档，产物已删除） |
| ~~A8~~ | ~~过滤收藏（Tag / Message 条件保存与复用）~~ | **已落地**（`next-filter-favorites` 已归档） | — | — |
| A9 | 复核过滤视图内标记导航口径 | 导航行为一致 | 小-中 | 清空标记已落地；旧壳行为已复核（见 Q4），契约待拍板 |
| A10 | 桌面集成：窗口几何/多屏恢复、单实例、字号设置、设置面 | 与旧壳同级的日常体验 | 小-中 | 几何恢复需做离屏/显示器缺失校验；单实例互斥名与旧壳约定不冲突；**设置菜单的文件代理子菜单（A13）先于统一设置面落地** |
| A13 | 文件代理接入：设置菜单 → 文件代理子菜单 → 设置对话框，接线引擎 ProxySpool 路由（渠道状态区、进度映射、1GB 确认、错误拆分） | 不可直读文件的兜底读取通道 | 中 | **2026-12-07 拍板接入**；引擎 JSON 面与 Interop 输出面已核实为零改动，清单见 `2026-12-07-FILE-PROXY-ADOPTION.md`；MCP 侧（复用 UI 设置）随同一 change 批次（MCP 盘点 C9）；顺带修 `BuildRequest` 硬编码 Auto + 假代理 |
| ~~A11~~ | ~~工具箱拉起入口~~ | **已决策不做**（2026-12-06：next 与工具箱不再绑定，工具箱维持独立） | — | — |
| ~~A12~~ | ~~i18n 泄漏修正~~ | **已落地**（`next-i18n-leak-fix`，2026-12-06 归档） | — | — |

## 3 在途与 core 待补

### 3.1 B 类：在途 / 部分落地

| # | 事项 | 现状 | 归属 |
| --- | --- | --- | --- |
| ~~B1~~ | ~~统计与崩溃概览面板~~ | **已落地**（`next-stats-crash-panel` 2026-12-06 合入并归档）；core `aggregate`/`crashes` 原语已接入 | 已完成 |

### 3.2 C 类：core 待补与已转宿主接入项（2026-12-06 晚复核）

| # | 事项 | 状态 | 成本 | 备注 |
| --- | --- | --- | --- | --- |
| C1 | 文件源增量追加 / 自动重载 ABI | **core 未做**；next 已以「外部变更检测 + 整份重载」兜底（`next-file-change-reload` 归档） | 大 | 对应 core R10；增量重载按需求排期 |
| ~~C2~~ | ~~采集期崩溃条件下推~~ | **core 已落地**（`logcore-collect-crash-filter` 2026-12-06 归档，延迟判定 + 定稿回补） | — | 残余 = A3 宿主入口 |
| ~~C3~~ | ~~导出形态扩展~~ | **core 主体已落地**（`logcore-export-formats` 归档：CSV/JSON/gzip/列选择）；采集查询导出仍拒绝 | — | 残余 = A4 宿主接入（`export_with_options` Interop 未绑） |
| ~~C4~~ | ~~UTF-16 编码探测与归一~~ | **core 已落地**（`logcore-encoding-detection` + `logcore-utf16-encoding` 归档：四轴 + 三窗口判定 + 显式覆盖） | — | 宿主接入已落地（`next-core-alignment`：打开指定编码 + 状态栏编码段）；UTF-18 未做 |
| C5 | 目录 / 多文件时间覆盖扫描 API | core 未做 | 大 | 现仅单源 `plan`；R21，需产品立项 |
| C6 | 错误聚类 / 指纹归并原语 | core 未做 | 中-大 | 与 `BACKLOG-ERROR-CLUSTERING.md` 同源；先发版可不做 |
| ~~C7~~ | ~~性能：子串匹配提速、取页批量读~~ | **core 已落地**（`filter-scan-perf` + `page-batch-read-and-row-guard` 归档） | — | 宿主透明受益 |
| ~~C8~~ | ~~崩溃上下文原语~~ | **core 已落地**（`logcore-crash-context` 归档，`logcore_context`） | — | MCP 已接；宿主接入已落地（`next-core-alignment`：详情窗口上下文区） |

## 4 待拍板问题

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状，不按偏向自动执行。

**Q1 工具箱形态：复用旧 exe 还是迁入 next**
- **已决策（2026-12-06 用户拍板）**：next 与工具箱不再绑定，工具箱维持独立（按丙），A11 撤销。原分析保留备查：
- 原因：设备工具（截图/录屏/双栏文件/APK/命令窗）目前是独立 WinForms exe；next 对齐旧壳时，是拉起旧 exe 还是把这套界面用 Avalonia 重做，直接决定 A11 的工作量与长期维护面。
- 方案：甲 next 只做入口拉起旧 `logcat-andtools.exe`（成本小，短期并维护两套 UI）；乙 工具箱整体迁入 next（成本大，单一宿主长期受益）；丙 工具箱维持独立、next 暂不入口。
- ~~偏向：甲先行，待 next 达到可发版门槛后再评估乙。~~

**Q2 F5 增量重载是否进 next 首发门槛 —— 已决策（2026-12-06）**
- **按丙落地**：`next-file-change-reload` 已归档——外部变更检测 + 提示 + F5 整份重载；C1（core 增量追加 ABI）后置按需求排期。原分析保留备查：
- 原因：C1（core 增量追加 ABI）成本大；旧壳把 F5 当核心卖点，next 首发是否必须有重载，影响发版范围。
- 方案：甲 首发只支持整份重开，C1 后置；乙 把 C1 列入首发前置；丙 宿主侧先做「检测外部变更后提示重开」的轻量方案。
- ~~偏向：甲 + 丙（轻量提示），C1 按需求排期。~~

**Q3 文件代理是否在 next 复刻 —— 已决策（2026-12-07）**
- **按乙落地并扩展**：需要文件代理；UI 入口 = next 新增设置菜单 + 文件代理子菜单；MCP 复用 UI 的设置存储；core 若需修改并入同一 change（UI + MCP + core 单批交付，不拆分）。实施清单与设计要点见 `2026-12-07-FILE-PROXY-ADOPTION.md`。原分析保留备查：
- 原因：旧壳文件代理面向经代理/中转拉取日志的场景；next 是否需要，取决于实际使用面。
- 方案：甲 先不复刻，在 BACKLOG 挂账；乙 随 A 批评估接入 core proxy 面；丙 确认无人使用后从旧壳也移除。
- ~~偏向：甲，待收集使用反馈再定。~~

**Q4 过滤视图内的标记导航口径 —— 复核完成，待拍板**
- 原因：next 当前在过滤视图拒绝标记导航；旧壳行为已复核（结果集内按视图序导航、环绕回首/尾），next 契约需拍板后才能改 `next/log-marks` 规范与实现。复核详情见已归档笔记《Q4 复核：过滤视图内的标记导航口径（旧壳行为）》。
- 方案：甲 维持 next 现状（过滤视图禁用导航并提示）；乙 对齐旧壳口径放开（结果集内导航，环绕口径单独定）；丙 另立混合契约。
- 偏向：乙（对齐旧壳动线），保留 next 不环绕口径、状态栏提示；core 查询句柄已有命中行解析源行号原语，无新引擎需求。

## 5 迁移顺序建议（2026-12-06 晚更新）

1. ~~**A 批无阻塞补齐**~~：A2/A3（时间区间、只看崩溃）与 A4（整结果集导出，含 format/columns/gzip）已由 `next-filter-time-crash`、`next-export-result-set` 落地（2026-12-06 归档）；余 A13（文件代理，2026-12-07 拍板）→ A5/A7/A8 → A10（桌面集成）；A9 导航口径随 Q4 拍板。
2. ~~**B1 面板**~~：已落地（2026-12-06 归档）。
3. **C 批 core 项**：C1 增量追加按需求排期；C5/C6 属新形态，需独立立项。

**关键依赖**：A13（文件代理）引擎侧零改动已核实（`2026-12-07-FILE-PROXY-ADOPTION.md`）；C1 阻塞 F5 增量重载（整份重载已兜底）。

## 6 交叉引用

- 方向与旧壳定位决策：`archive/2026-12-05-UI-DIRECTIONS.md`（Q1/Q5、U1–U20）
- core 缺口明细：`archive/2026-12-05-RUST-CORE-DIRECTIONS.md`（R1–R21）
- 承接卡：`archive/BACKLOG-NEXT-CORE-ADOPTION.md`（P1–P4）
- 错误聚类：`BACKLOG-ERROR-CLUSTERING.md`；目录时间轴：`BACKLOG-DIR-TIMELINE.md`
- 规范：`openspec/specs/next/*`、`openspec/specs/viewer/*`、`openspec/specs/logcore/*`
- 在途 change：无（`next-stats-crash-panel` 已归档）
