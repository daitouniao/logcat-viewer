# master 完成度盘点 · Rust core 可开发方向

- 状态：**2026-12-06 复核同步**（探索结论，不含实施；最新事实以 §0、§1、§3.0 为准）
- 日期：2026-12-05 起稿；2026-12-06 复核更新
- 关联：**无在途 change**；已完成归档 `logcore-crash-attribution` / `logcore-crash-filter` / `logcore-crash-kind-inheritance` / `logcore-time-range-filter` / `logcore-aggregate` / `filter-scan-perf` / `dlt-full-columns` / `logcore-abi-introspection` / `page-batch-read-and-row-guard` / `logcore-crash-context` / `logcore-export-formats` / `logcore-collect-crash-filter` / `logcore-encoding-detection` / `logcore-utf16-encoding`；消费方笔记 `2026-12-05-UI-DIRECTIONS.md`、`2026-12-05-MCP-DIRECTIONS.md`、`2026-12-06-NEXT-ALIGNMENT-GAP.md`、`2026-12-06-MCP-CAPABILITY-BACKLOG.md`；崩溃归属 `2026-12-05-OPEN-ISSUES-OWNERSHIP.md`（O1–O9）、`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`（类别分层）、`2026-12-03-MCP-CRASH-STATS-PROBE.md`（聚合成本探针）
- 验收结论：不适用（只做盘点与方向判断，不实施）

> 口径：以当前工作树（`master` @ `7c9097b`，领先 `origin/master` 103 个提交未推送）的代码与规范为事实来源；测试数字取 `docs/TESTING.md` 最新记录并标出采样时点；无法由代码证实的内容显式标【推测】。
> **2026-12-06 复核说明**：12-05 盘点后，崩溃维度（R1/R2/R4）、时间区间（R5）、过滤提速（R11/R12）、取消侧车（R16）、DLT 十一列（R8 主体）均已落地归档；同日晚间第二批 R3/R6/R9/R13/R17/R18/R19 亦全部归档（见 §3.0）。§3 明细表保留原分析，**完成状态统一见 §3.0**。
> 成本粗估：小 ≤1 人日、中 1–4 人日、大 ≥5 人日（主观，仅用于排序，不含评审与测试排期）。
> 本文不替代任何 change：所有跨层或改公开契约的方向，实施前仍须按流程建 OpenSpec change。
> 本组笔记由同一份盘点拆分而来，分别承载 core / UI / MCP 三线：本文 = Rust core，`2026-12-05-UI-DIRECTIONS.md` = UI，`2026-12-05-MCP-DIRECTIONS.md` = MCP。

## 0 结论速览

**成熟度：主干完整，接近冻结；12-05 盘点的引擎欠账已基本清完，矛盾转移到宿主接入面。** 能力链「获取 → 装载 → 索引/段化 → 分页 → 过滤 → 查询 → 聚合 → 标记 → 导出（多形态）→ 采集（含崩溃条件）→ 维护 → 原生解码」全部落地；40 个发布 C ABI 导出（另 `logcore_test_panic` 仅测试构建）；Rust core 923 + cabi 64 条测试（2 ignored，2026-12-06 记录），覆盖率 94.03% 行（2026-12-02 采样，未重采）。

**12-05 盘点中的四项崩溃欠账已全部落地**：R2 判据/归属（`cff40cb`）、R1 `crashKinds` 过滤（`ffa6e51`）、R4 聚合原语（`62a8b95`）、R5 时间区间（`4ec43db`）；此外 R11/R12 过滤提速（`a224b87`）、R16 取消侧车（`50d6fb7`）、R8 十一列字段面（`a60fe39`）也已归档。**12-06 第二批**：R18 ABI 自省（`18249ed`）、R13/R17 取页批量读与行数守卫（`a333a05`）、R19 上下文原语（`0598cb2`）、R6 导出形态（`95da36a`）、R3 采集期崩溃下推（`3062042`）、R9 UTF-16 与显式编码（`64ac5cd` / `5c61159`）全部归档。

**剩余欠账（按消费方阻塞排序）**：
1. **宿主接入滞后（当前主要矛盾，core 零改动）**：next 未绑 `logcore_context` / `logcore_abi_info` / `logcore_query_export_with_options`，无 timeRange / crashKinds 过滤入口、无整结果集导出；MCP 未绑 `export_with_options`（export 仍纯文本）、过滤描述面无 timeRange、显式编码枚举未含 UTF-16 轴。明细见 `2026-12-06-NEXT-ALIGNMENT-GAP.md` 与 `2026-12-06-MCP-CAPABILITY-BACKLOG.md`。
2. **R10 文件源增量追加**——大项，阻塞 F5 增量重载（next 已以「外部变更检测 + 整份重载」兜底，`next-file-change-reload` 归档）；
3. **R7 CrashKind 枚举化**——R18 已就绪，前置解除，可立项；
4. **R15 DLT 侧车缓存、R21 目录扫描、R20 CLI 调试壳、错误聚类、R8 FIBEX non-verbose**——能力扩展，需独立立项。

**消费方绑定面（2026-12-06 晚实测，40 个发布导出）**：next 绑 36/40（缺 `context` / `abi_info` / `query_export_with_options` 三个新导出；`cancel` 未绑属已核实非缺口，取消经 `close` 生效）；MCP 绑 36/40（`feed`/`stop`/`promote` 有意不接，`context`/`abi_info`/`query_aggregate`/`query_crashes`/`startup_maintain` 以可选符号接入，缺 `query_export_with_options`）；旧 viewer 绑定仍全部是死代码。

## 1 共享事实（core 视角）

### 1.1 版本与分支

| 项 | 事实 |
| --- | --- |
| 当前分支 | `master` @ `7c9097b`，**领先 `origin/master` 103 个提交（未推送）** |
| 版本号 | `Directory.Build.props` = `0.2.0`；Cargo workspace = `0.1.9-pre1`（**两处不一致，待确认是否有意**） |
| 稳定版 | `V0.1.9`（2026-11-29，tag 在 master 历史内） |
| 预发布 | `V0.2.0-pre1`（2026-12-04）在 `V0.2.0` 分支（独立 worktree 承载），未合入 master 历史 |
| 历史规模 | 已归档 change 103 个（2026-09 至 2026-12） |

### 1.2 工作树状态（2026-12-06 晚复核）

12-05 记录的入库债务已清完；`logcore-encoding-detection` 归档收尾批（归档目录 + mcp/log-access delta + 笔记移档）与本组笔记收敛同批提交后，工作树仅剩仓库根 `.tmp-*.png` 临时截图（应清理或 ignore）。`mcp/.tmp-desc-probe.mjs` 探针残留已删除。

### 1.3 测试基线（core）

| 套件 | 记录口径 | 备注 |
| --- | --- | --- |
| Rust core UT | **923**（串行，2026-12-06 记录） | 覆盖率 94.03% 行（2026-12-02 采样，未重采） |
| Rust cabi UT | **64**（2 ignored） | 与 core 同批记录 |

CI（`.github/workflows/ci.yml`）中 Rust UT 作业按串行执行（cargo 与其他套件不可并行）。

### 1.4 在途 change

**core 侧与 MCP 侧均无在途 change。** `mcp-crash-stats` 已按引擎原语实现并归档（`1e132de`，未走宿主扫描）；`logcore-crash-filter`（`ffa6e51`）、`logcore-crash-kind-inheritance`（`5f15473`）、`mcp-crash-kinds`（`8b6535b`）均已归档。12-05 之后落地的 `logcore-time-range-filter`、`logcore-aggregate`、`filter-scan-perf`、`dlt-full-columns` 及 12-06 第二批（见 §3.0）均已归档。

### 1.5 规范与路径口径

- README 把 Rust core 目录写成 `logcore/`（`README.md:283`），实际 crate 在 `crates/core`；`logcore/` 只剩 `target/` 产物。
- Rust 产物目录由仓库根 `.cargo/config.toml` 固定到 `logcore/target/{debug,release}/`；部分历史文档写 `crates/target/...`，已漂移。
- 规范质量：46 个 capability 均按「行为契约 + GIVEN/WHEN/THEN」写，未见「规范要求、代码完全没做」的条目；logcore 的 13 个 capability 全部有实现。
- 全仓 capability 分布：logcore 13 / next 14 / viewer 7 / uicore 5 / mcp 6 / android-tools 1。

## 2 完成度评估

### 2.1 引擎本体

**完成度：主干完整。** 能力链「获取 → 装载 → 索引/段化 → 分页 → 过滤 → 查询 → 聚合 → 标记 → 导出（多形态）→ 采集（含崩溃条件）→ 维护 → 原生解码」全部落地；46 个规范里 logcore 的 13 个全部有实现，代码与规范高度一致。

**质量锚点**：40 个发布 C ABI 导出（另外 `logcore_test_panic` 仅测试构建）；Rust core 923 + cabi 64 条测试（2026-12-06 记录）；状态机 9 态 × 20 操作矩阵；94% 行覆盖（采样时点 2026-12-02）。

**宿主事实**：旧壳不接 core——`logcat-viewer/Services/Logcore/*` 四个绑定文件无任何业务引用（全目录 grep `Logcore` 无命中），旧壳仍有自研 `LogParser` / `LogDocument` / `FilterEngine` / `CrashExtractor` 一套完整引擎。因此 core 的新能力（DLT、崩溃类别过滤、作业导出、启动维护、采集）**进不了旧壳**；两套解析/过滤实现持续漂移，是当前最大的维护性风险。宿主路线决策见 `2026-12-05-UI-DIRECTIONS.md` 的 Q1。

**绑定面（2026-12-06 晚实测）**：next 绑 36/40（缺 `context`/`abi_info`/`query_export_with_options`；`cancel` 未绑属非缺口）；MCP 绑 36/40（`feed`/`stop`/`promote` 有意不接，缺 `query_export_with_options`），新符号以可选符号 + 能力守卫接入；旧 viewer 绑定仍全部是死代码。

**真实缺口**（详表见 §3，完成状态见 §3.0）：

- **崩溃维度**：判据与归属、`crashKinds` 过滤、聚合原语、采集期下推均已落地；仅剩裸 `u8` 枚举化（O8/R7，R18 前置已解除）。
- **时间维度**：时间区间过滤已落地（R5）；无目录/多文件时间覆盖扫描（R21）。
- **分析面**：导出已支持 CSV/JSON/gzip/列选择（R6 完成）；**宿主未接入**（MCP/next 均仍走旧纯文本导出）。
- **编码**：UTF-8 / GBK / UTF-16LE/BE 四轴 + 三窗口判定 + 显式覆盖已落地（R9 完成）；MCP 显式编码枚举与描述未含 UTF-16 轴。
- **性能**：多关键词自动机 + 分块并行（R11/R12）、取页批量读（R13）均完成。
- **健壮性**：取消侧车（R16）、行数守卫（R17）、ABI 自省（R18）、上下文原语（R19）均完成。
- **文件源**：增量追加仍缺（R10，恒 `ReloadOnly`）；next 已以外部变更检测 + 整份重载兜底。
- **可维护性**：CLI 只有 `plan` 一个子命令，无 query/page/filter/export 对拍入口（R20）。

## 3 可开发方向

> 消费方：`next` = Avalonia 主力宿主；`mcp` = Node 服务端；`viewer` = 旧 WinForms。
> 成本：小 / 中 / 大；「依赖」指是否需新 ABI 或跨层规范变更。

### 3.0 复核后的状态总表（2026-12-06）

| # | 状态 | 落地证据 |
| --- | --- | --- |
| R1 `crashKinds` 过滤 | ✅ 已完成 | `ffa6e51`（归档 `logcore-crash-filter`） |
| R2 判据/归属修复 | ✅ 已完成 | `cff40cb`（归档 `logcore-crash-attribution`） |
| R3 采集期崩溃下推 | ✅ 已完成 | `3062042`（归档 `logcore-collect-crash-filter`，延迟判定 + 定稿回补） |
| R4 聚合原语 | ✅ 已完成 | `62a8b95`（归档 `logcore-aggregate`） |
| R5 时间区间过滤 | ✅ 已完成 | `4ec43db`（归档 `logcore-time-range-filter`） |
| R6 导出形态扩展 | 主体已完成 | `95da36a`（归档 `logcore-export-formats`，CSV/JSON/gzip/列选择）；采集查询导出仍拒绝（`query.rs` 仅文件源可用）；宿主未接入 |
| R7 CrashKind 枚举化 | 未做 | 仍为裸 `u8` 常量；R18 前置已解除，可立项 |
| R8 DLT 字段面 | 主体已完成 | `a60fe39`（归档 `dlt-full-columns`，十一列）；FIBEX non-verbose 未做 |
| R9 UTF-16/18 | ✅ 已完成 | `64ac5cd`（三窗口判定 + 显式覆盖）+ `5c61159`（UTF-16LE/BE 归一）；UTF-18 未做 |
| R10 文件源增量追加 | 未做 | `descriptor.rs` 恒 `ReloadOnly`；next 已以整份重载兜底（`next-file-change-reload`） |
| R11 子串多关键词单遍 | ✅ 已完成 | `a224b87`（aho-corasick，归档 `filter-scan-perf`） |
| R12 扫描并行化 | ✅ 已完成 | `a224b87`（分块并行扫描） |
| R13 取页批量读 | ✅ 已完成 | `a333a05`（归档 `page-batch-read-and-row-guard`） |
| R14 采集发布瘦身 | 待复核 | 未在本轮取证 |
| R15 DLT 侧车缓存 | 未做 | DLT 每次重开全量重解码 |
| R16 取消不落盘侧车 | ✅ 已完成 | `50d6fb7` |
| R17 行数上限守卫 | ✅ 已完成 | `a333a05`（每句柄行数上限，超限拒绝） |
| R18 ABI 版本/能力自省 | ✅ 已完成 | `18249ed`（归档 `logcore-abi-introspection`，`logcore_abi_info` + MCP 能力守卫） |
| R19 崩溃上下文原语 | ✅ 已完成 | `0598cb2`（归档 `logcore-crash-context`，`logcore_context` 已接 MCP） |
| R20 CLI 调试壳 | 未做 | 仅 `plan` 子命令 |
| R21 目录/多文件扫描 | 未做 | 仅单源 `plan` |

### 3.1 引擎缺口

> 本节表格保留 12-05 取证原文，**各条完成状态以 §3.0 为准**；未完成条目的证据仍然有效。

| # | 方向 | 价值 | 证据 | 成本 | 消费方 |
| --- | --- | --- | --- | --- | --- |
| R1 | 落地 `crashKinds` 过滤条件（在途 change） | 「只看崩溃」是 UI/MCP 共同刚需；崩溃表稀疏，接入成本低 | `crates/core/src/filter.rs:35-50` 无该条件；change `logcore-crash-filter` 0/14 | 小-中 | next / mcp |
| R2 | 崩溃判据与归属修复：O1 大小写不敏感 + O2 头行优先/类别不外溢 | 消除 native/tombstone 漏报与「同一次崩溃两种类别」，是所有崩溃能力的前提 | `crates/core/src/crash.rs:133`、`segment.rs:22/140-147/222-238` | 小（O1）+ 中（O2） | next / mcp / viewer（后续） |
| R3 | 采集期崩溃条件下推（延迟 3 行判定 + 定稿回补） | 采集期目前不能「只看崩溃」；在途 change 明确拒绝，属已知产品缺口 | change `logcore-crash-filter` 非目标；`segment.rs:22` 前瞻定稿与实时追加冲突 | 大 | next |
| R4 | core 聚合原语（按级别/tag/pid/分钟/崩溃类别计数、崩溃清单直出、可选过滤） | MCP 当前宿主全量扫描：64.7 万行 3.5 s、1 GB 外推 90–100 s；next 崩溃面板同受阻塞 | 全仓无聚合导出；`mcp-crash-stats` proposal「已知代价」；`BACKLOG-ERROR-CLUSTERING.md` | 中-大 | mcp / next |
| R5 | 时间区间过滤条件（`from`/`to` 或秒级区间） | 「10 月 12 日下午 3 点崩了」类核心场景；目录时间轴/时间线的前置 | `openspec/specs/logcore/filter/spec.md` 明文拒绝；`FilterExpr` 无字段 | 小-中 | next / mcp / viewer |
| R6 | 导出形态扩展（CSV/JSON、列选择、可选 gzip；采集查询可导出） | 现只出「原文 + LF」；分析/交付场景需要列化；采集结果完全不能导 | `crates/core/src/export.rs:305-316`；`query.rs:406-411`（采集查询拒绝） | 中 | next / mcp |
| R7 | `CrashKind` 枚举化 + 名字/取值集合导出（O8） | 类型安全；消除 MCP/C# 各自维护数字对照的漂移 | `crash.rs:10-13`、`sidecar.rs:29-38`、`page.rs:321-322` | 中-大 | core / mcp / next |
| R8 | DLT 字段面扩展（session id/ECU/列声明；时间换算；FIBEX non-verbose） | 现仅 4 列、non-verbose 只能十六进制；DLT 是 next P1 收尾方向 | `descriptor.rs:117-122`、`format/dlt/decode.rs:210-221`、`dlt-decode/spec.md` | 中（非 FIBEX）/大（FIBEX） | next |
| R9 | UTF-16/18 编码支持（探测 + 归一） | Windows 生态 UTF-16 日志常见；现在直接判二进制拒收 | `encoding.rs:15-22`、`probe.rs:13-27` | 中（涉及归一坐标系、sidecar 键、marks 复验） | 全部 |
| R10 | 文件源增量追加/自动重载 | 现文件源恒 `ReloadOnly`，外部追加后只能整份重开 | `descriptor.rs:222-227`；无 reload ABI | 大 | next / viewer |

### 3.2 性能

| # | 方向 | 价值 | 证据 | 成本 | 消费方 |
| --- | --- | --- | --- | --- | --- |
| R11 | 子串匹配提速：`memchr`/`aho-corasick` 单遍多关键词；非 ASCII 折叠按行缓存 | k 个关键词 = k 轮扫描；非 ASCII 每词一次整行 `to_lowercase` 分配 | `filter.rs:443-475,562-571,741-830`；无 aho-corasick/memchr 依赖 | 小-中 | 全部 |
| R12 | 过滤/查询扫描并行化（按块多线程 + 有序合并） | 全量扫描单线程，GB 级文件秒级可感知 | `filter.rs` 的 `scan_inner` 单线程；`query.rs:262-283` 同步 | 中-大 | 全部 |
| R13 | 取页批量读（整页一次定位读或按段 pread） | 一页 4096 行 = 4096 次系统调用，滚动/导出放大 | `page.rs:73-82,138-149` | 小 | next / viewer |
| R14 | 采集发布瘦身（避免每批 `frozen().to_vec()` + 全字典/崩溃表 clone） | 高频采集时帧成本随字典增长 | `source.rs:2471-2476` | 小-中 | next |
| R15 | DLT 侧车缓存（或列裁剪/压缩） | DLT 每次重开全量重解码，大 DLT 打开成本高 | `dlt-decode/spec.md` 禁止入缓存；`sidecar.rs:15-25` | 中-大 | next |

### 3.3 健壮性与可维护性

| # | 方向 | 价值 | 证据 | 成本 | 消费方 |
| --- | --- | --- | --- | --- | --- |
| R16 | 取消竞态不落盘完整侧车（O5 次因） | 每次「装载完成瞬间取消」可能留下上百 MB `.lcs` | `source.rs:2195-2230`（落盘线程不查 `cancelled`）；`state.rs:121` | 小 | mcp / viewer |
| R17 | 行数上限守卫（> `u32::MAX` 的显式拒绝） | 现在只有 `debug_assert`，release 下多处 `as u32` 截断 | `page.rs:71`、`filter.rs:752`、`query.rs:387` | 小 | 全部 |
| R18 | ABI 自省与可选符号策略（`logcore_version` / 能力列表） | MCP 构造期全量硬绑，新增任何符号都会抬高最低 dll 版本；无版本函数无法优雅降级 | `crates/cabi/src/lib.rs` 无版本导出；`mcp/src/logcore/binding.ts:71-126` | 小-中 | mcp（主）/ next / viewer |
| R19 | 崩溃上下文原语（给定崩溃行返回 ±N 行原文） | 页只带崩溃头摘要，宿主需多次取页拼上下文 | `page.rs:26-38`；MCP `context` 走页拼装 | 小-中 | mcp / next |
| R20 | CLI 扩展为调试壳（query/page/filter/export/dlt 子命令 + golden） | 现只有 `plan`；Rust/C# 对拍、性能回归、手工排障缺入口 | `crates/cli/src/main.rs:11-89` | 小 | 开发者 |
| R21 | 目录/多文件时间覆盖扫描 API | 用户最高频场景「一个目录多文件，3 点崩了在哪个文件」 | `BACKLOG-DIR-TIMELINE.md`；core 只有单源 `plan` | 大 | next / viewer |

### 3.4 方向判断（2026-12-06 晚更新）

- **引擎欠账基本清完，主要矛盾转移到宿主接入**：R6/R9/R19 等新能力已导出，但 next/MCP 未绑或未暴露（见 §0 绑定面与两篇宿主差距笔记）；接入类 change 均 core 零改动。
- **崩溃维度仅剩 R7 枚举化**：R18 已就绪，前置解除，可按 Q4 立项。
- **R10 是唯一的大项引擎缺口**：阻塞 F5 增量重载；next 已以「外部变更检测 + 整份重载」兜底，是否立项按产品需求定。
- **R6 残余**：采集查询导出仍拒绝；CSV/JSON/gzip 宿主接入是当前最高杠杆项。
- **R15/R21/R20/错误聚类/R8 FIBEX** 属能力扩展，需独立立项。

## 4 路线与依赖（core 部分）

| 阶段 | core 相关内容 | 说明 |
| --- | --- | --- |
| **已完成（12-05 之后）** | R1 / R2 / R3 / R4 / R5 / R6 主体 / R9 / R11 / R12 / R13 / R16 / R17 / R18 / R19；R8 主体（十一列） | 均已归档，勿重复立项 |
| **P0 立即（宿主接入，core 零改动）** | MCP 绑 `export_with_options` + timeRange/UTF-16 描述面；next 整结果集导出 + timeRange/crashKinds 入口 | 见两篇宿主差距笔记 |
| **P1 下一批** | R7 CrashKind 枚举化（R18 已就绪）；R6 残余（采集查询导出） | 需独立 change |
| **P2 大改动（需产品拍板）** | R10 文件源增量追加 | next 已整份重载兜底，按需求排期 |
| **P3 能力扩展** | R15 DLT 侧车；R21 目录扫描；R20 CLI；错误聚类；R8 FIBEX | 需独立 change + 规范 delta |

**依赖关系（关键路径，全三线）**：

```
R2（判据/归属）✅ ──→ R1（crashKinds 过滤）✅ ──→ M11（MCP 描述）✅ ──→ M7（crashes/summarize）✅
                                     └──────→ U3（只看崩溃入口，未做）
R4（聚合原语）✅ ──→ U4（崩溃面板）✅ / M7（引擎原语实现）✅
R18（ABI 自省 + 可选符号）✅ ──→ R7（枚举化，可立项）
U1（DLT 列）✅ ──→ R8（DLT 字段扩展，十一列已完成，FIBEX 未做）
R6（导出形态）✅ ──→ U2（整结果集导出，未做）/ MCP export 形态接入（未做）
```

## 5 待拍板问题（core 相关）

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。UI 宿主路线（Q1）与发版范围（Q5）见 `2026-12-05-UI-DIRECTIONS.md`。

**Q2 MCP 绑定策略（决定 core 新增导出的落地方式）**
- 原因：`binding.ts` 构造期全量硬绑，任何新增导出都会让旧 dll 上 MCP 整体不可用。
- 方案：甲 保持硬绑、新增符号时强制同步部署 dll；乙 引入可选符号（缺失即跳过能力并记日志）；丙 加 ABI 版本握手 + 明确最低版本。
- 偏向：乙 + 丙。乙让 M12 等增量可安全接入，丙让版本不匹配可诊断。
- **2026-12-06 状态**：乙 + 丙均已落地——MCP 对 `startup_maintain`/`context`/`abi_info`/`query_aggregate`/`query_crashes` 使用可选符号，`logcore_abi_info` 提供 ABI 版本/引擎版本/能力集，能力守卫按 supported/unsupported/unknown 三态降级（`mcp-engine-host-parity` 归档）。本问题关闭。

**Q3 崩溃统计落点（决定 R4 排期）**
- 原因：`mcp-crash-stats` 现在按宿主侧全量扫描实现；next 崩溃面板若同做会重复扫描，且 1 GB 外推 90–100 秒。
- 方案：甲 先宿主扫描、core 聚合后替换（当前 change 的选择）；乙 先做 core 聚合原语再统一实现；丙 两条都做。
- 偏向：甲（已立项在途）但把 R4 列为 P2，并明确「替换实现、契约不变」的 follow-up；避免两套扫描长期并存。
- **2026-12-06 状态**：已关闭。R4 落地后 `mcp-crash-stats` 直接按引擎原语实现并归档（`1e132de`），未产生宿主扫描遗留；next 崩溃面板同用引擎原语（`next-stats-crash-panel` 归档）。

**Q4 崩溃类别是否需要 core 枚举化**
- 原因：core 仍裸 `u8`，MCP/C# 各自维护数字对照；新增类别时靠测试手工同步。
- 方案：甲 保持现状 + 对照表测试；乙 core 出 `CrashKind` 枚举与名字函数（需可选符号策略）；丙 只出取值集合常量。
- 偏向：乙，但必须等 Q2 的可选符号机制就绪；否则会抬高所有宿主的最低 dll 版本。
- **2026-12-06 状态**：仍开放；R18 已就绪，前置解除，可按需立项。

**Q6 工作树与测试夹具治理 —— 已解决（2026-12-06）**
- `testdata/` 已由 `.gitignore` 覆盖；change 与归档产物已入库；`dlt_probe.rs` 与 `mcp/.tmp-desc-probe.mjs` 探针残留已处理。

## 6 交叉引用

- 同组笔记：`2026-12-05-UI-DIRECTIONS.md`（宿主路线 Q1、发版范围 Q5、U1–U20）、`2026-12-05-MCP-DIRECTIONS.md`（M1–M19、Q2/Q3/Q4 的调用方视角）
- 崩溃类别三层分工与 O1–O9 归属：`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`
- 崩溃类别契约对齐（R1–R5）：`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`
- 聚合扫描成本探针：`2026-12-03-MCP-CRASH-STATS-PROBE.md`
- 目录时间轴：`BACKLOG-DIR-TIMELINE.md`；错误聚类：`BACKLOG-ERROR-CLUSTERING.md`
- 规范：`openspec/specs/logcore/*`
- 在途 change：无（全部已归档）
