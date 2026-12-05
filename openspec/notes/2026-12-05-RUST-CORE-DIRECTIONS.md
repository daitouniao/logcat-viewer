# master 完成度盘点 · Rust core 可开发方向

- 状态：待评审（探索结论，不含实施）
- 日期：2026-12-05
- 关联：在途 change `logcore-crash-filter` / `logcore-crash-kind-inheritance`；已完成未归档 `mcp-crash-kinds`；消费方笔记 `2026-12-05-UI-DIRECTIONS.md`、`2026-12-05-MCP-DIRECTIONS.md`；崩溃归属 `2026-12-05-OPEN-ISSUES-OWNERSHIP.md`（O1–O9）、`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`（类别分层）、`2026-12-03-MCP-CRASH-STATS-PROBE.md`（聚合成本探针）
- 验收结论：不适用（只做盘点与方向判断，不实施）

> 口径：以当前工作树（`master` @ `e3d8d60` + 未提交改动）的代码与规范为事实来源；测试数字取 `docs/TESTING.md` 最新记录（2026-12-04）并标出与当前代码的偏差；无法由代码证实的内容显式标【推测】。
> 成本粗估：小 ≤1 人日、中 1–4 人日、大 ≥5 人日（主观，仅用于排序，不含评审与测试排期）。
> 本文不替代任何 change：所有跨层或改公开契约的方向，实施前仍须按流程建 OpenSpec change。
> 本组笔记由同一份盘点拆分而来，分别承载 core / UI / MCP 三线：本文 = Rust core，`2026-12-05-UI-DIRECTIONS.md` = UI，`2026-12-05-MCP-DIRECTIONS.md` = MCP。

## 0 结论速览

**成熟度：主干完整，接近冻结。** 能力链「获取 → 装载 → 索引/段化 → 分页 → 过滤 → 查询 → 标记 → 导出 → 采集 → 维护 → 原生解码」全部落地；39 个规范 capability 中 logcore 占 11 个且全部有实现；35 个发布 C ABI 导出（另 `logcore_test_panic` 仅测试构建）；Rust 773 条测试、94.03% 行覆盖（2026-12-02 采样）。

**最明确的引擎欠账是崩溃维度（R1/R2/R4/R7）**：数据已在页里、判据与归属有已知错，过滤/聚合/枚举化三件事互相依赖，宜按 R2 → R1 → R4 → R7 排。

与 core 相关的优先事项（跨线排序见 §4）：
1. `find_signal` 大小写不敏感 + 崩溃归属语义（R2，O1/O2）——决定所有崩溃角标与统计是否可信；
2. 落 `logcore-crash-filter`（R1）——next「只看崩溃」与 MCP `crashKinds` 下推的共同前置；
3. 取消瞬间不落盘完整侧车（R16，O5 次因）——止住「装载完成瞬间取消」留下的上百 MB `.lcs`；
4. 聚合原语（R4）——MCP `crashes`/`summarize` 与 next 崩溃面板的共同前置；
5. ABI 自省与可选符号（R18）——任何新增导出进入 MCP 的前置决策。

**消费方绑定面（事实）**：next 绑 34/35（缺 `cancel`）；MCP 绑 31/35（缺 `feed`/`stop`/`promote`/`startup_maintain`，且构造期全量硬绑）；旧 viewer 绑 24/35，且全部是死代码。

## 1 共享事实（core 视角）

### 1.1 版本与分支

| 项 | 事实 |
| --- | --- |
| 当前分支 | `master` @ `e3d8d60`，与 `origin/master` 同点；无未推送提交 |
| 版本号 | `Directory.Build.props` = `0.1.9`；Cargo workspace = `0.1.9-pre1` |
| 稳定版 | `V0.1.9`（2026-11-29，tag 在 master 历史内） |
| 预发布 | `V0.2.0-pre1`（2026-12-04）在 `V0.2.0` 分支，不在 master 历史内；该分支相对 master 只多「版本号同步 5 处 + CI 修键」两笔，说明预发布内容就是当前 master 的工作（发版范围决策见 UI 笔记 Q5） |
| 历史规模 | 已归档 change 72 个（2026-09 至 2026-12） |

### 1.2 工作树一致性债务（跨线共享事实）

当前工作树**不干净**，且缺的东西比提交的更能说明「最近在做什么」：

| 状态 | 内容 |
| --- | --- |
| 已修改未提交 | `openspec/specs/logcore/dlt-decode/spec.md`（DLT TypeInfo 新场景）、`openspec/notes/BACKLOG-NEXT-CORE-ADOPTION.md`（UI 后续计划 P1–P4） |
| 已修改未提交 | DLT 修复的代码**已提交**（`a1a74ee`），但归档 change 目录 `openspec/changes/archive/2026-12-04-dlt-typeinfo-encoding-fix/` 未跟踪 |
| 未跟踪目录 | `openspec/changes/logcore-crash-filter/`、`logcore-crash-kind-inheritance/`、`mcp-crash-kinds/`、`mcp-crash-stats/`——四套 change 产物均未入库 |
| 未跟踪笔记 | `2026-12-03-MCP-CRASH-STATS-PROBE.md`、`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`、`2026-12-04-MCP-BLACKBOX-COVERAGE.md`、`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`、`2026-12-05-UI-DIRECTIONS.md`、`2026-12-05-MCP-DIRECTIONS.md` |
| 未跟踪其他 | `crates/core/examples/dlt_probe.rs`（注释自述「跑完即删」的探针）、仓库根 `testdata/`（含 1.07 GB `big_test.log`、38 MB `m_test.log`、DLT 样本） |

**风险**：

- `testdata/` 未被 `.gitignore` 覆盖，且体积达 1 GB 级——一次 `git add -A` 就会把二进制大文件带进公开仓库，直接违反「非项目内容不入库」的红线；这也让 `git status` 噪声掩盖真实改动。
- 四套在途 change 与四篇笔记未入库：`mcp-crash-kinds` 的代码已合入 master（`48ecc70`），但其 change 产物仍未跟踪——归档审计时会缺产物链。
- DLT spec 的修改与归档 change 只在工作树：换机器或误清理即丢失。

> 建议（仅建议，未执行）：把 `testdata/`、`*.dlt` 等测试夹具模式加进 `.gitignore`；在归档前把 change / notes / archive 产物一次性入库；确认 `crates/core/examples/dlt_probe.rs` 是保留还是删除。决策项见 §5 Q6。

### 1.3 测试基线（core）

| 套件 | 记录口径 | 备注 |
| --- | --- | --- |
| Rust UT | **773**（串行，2026-12-04） | 静态计数 775 个 `#[test]`；覆盖率 94.03% 行（2026-12-02 采样） |

CI（`.github/workflows/ci.yml`）中 Rust UT 作业按串行执行（cargo 与其他套件不可并行）。

### 1.4 在途 change

| change | tasks | 状态 | 覆盖 |
| --- | --- | --- | --- |
| `logcore-crash-filter` | 0/14 | 未开工 | core 过滤第八类 `crashKinds`（0–3 集合）；采集源显式拒绝 |
| `logcore-crash-kind-inheritance` | 0/6 | 未开工（纯 spec） | 宿主未跟进新类别时按未知呈现、不得推断；query / capture-read 取值集合继承 |
| `mcp-crash-kinds` | 全部完成 | 代码已合入 master（`48ecc70`），**未归档** | 消费方（MCP）行记录崩溃类别；core 侧无改动 |
| `mcp-crash-stats` | 0/17 | 未开工 | 消费方（MCP）`crashes` + `summarize` 两工具，宿主侧全量扫描；后续以 R4 替换实现 |

### 1.5 规范与路径口径

- README 把 Rust core 目录写成 `logcore/`（`README.md:283`），实际 crate 在 `crates/core`；`logcore/` 只剩 `target/` 产物。
- Rust 产物目录由仓库根 `.cargo/config.toml` 固定到 `logcore/target/{debug,release}/`；部分历史文档写 `crates/target/...`，已漂移。
- 规范质量：39 个 capability 均按「行为契约 + GIVEN/WHEN/THEN」写，未见「规范要求、代码完全没做」的条目；logcore 的 11 个 capability 全部有实现。
- 全仓 capability 分布：logcore 11 / next 11 / viewer 7 / uicore 5 / mcp 4 / android-tools 1。

## 2 完成度评估

### 2.1 引擎本体

**完成度：主干完整。** 能力链「获取 → 装载 → 索引/段化 → 分页 → 过滤 → 查询 → 标记 → 导出 → 采集 → 维护 → 原生解码」全部落地；39 个规范里 logcore 的 11 个全部有实现，代码与规范高度一致。

**质量锚点**：35 个发布 C ABI 导出（另外 `logcore_test_panic` 仅测试构建）；773 条 Rust 测试；状态机 9 态 × 20 操作矩阵；94% 行覆盖。

**宿主事实**：旧壳不接 core——`logcat-viewer/Services/Logcore/*` 四个绑定文件无任何业务引用（全目录 grep `Logcore` 无命中），旧壳仍有自研 `LogParser` / `LogDocument` / `FilterEngine` / `CrashExtractor` 一套完整引擎。因此 core 的新能力（DLT、崩溃类别过滤、作业导出、启动维护、采集）**进不了旧壳**；两套解析/过滤实现持续漂移，是当前最大的维护性风险。宿主路线决策见 `2026-12-05-UI-DIRECTIONS.md` 的 Q1。

**绑定面（事实）**：next 绑 34/35（缺 `cancel`）、MCP 绑 31/35（缺 `feed`/`stop`/`promote`/`startup_maintain`，且构造期全量硬绑）、旧 viewer 绑 24/35 且是死代码。

**真实缺口**（详表见 §3）：

- **崩溃维度**：`find_signal` 大小写敏感（O1，native/tombstone 整类漏判）、类别归属窗口外溢（O2，同一次崩溃两种类别）、无 `crashKinds` 过滤（在途）、无聚合原语、类别仍是裸 `u8`（O8）。
- **时间维度**：无时间区间过滤条件（规范明文拒绝）；无目录/多文件时间覆盖扫描。
- **分析面**：导出只有「原文 + LF」纯文本，无 CSV/JSON/列选择/压缩；采集查询不可导出。
- **编码**：仅 UTF-8 / GBK；UTF-16/18 被嗅探判二进制直接拒收。
- **性能**：过滤/查询单线程全量扫描；子串匹配朴素 `windows().any()`，非 ASCII 折叠每关键词整行分配；取页逐行一次 `read_exact_at`（一页 4096 行 = 4096 次系统调用）。
- **健壮性**：取消瞬间仍可能落盘完整 `.lcs`（O5 次因）；行数 > `u32::MAX` 仅有 `debug_assert`；无 ABI 版本/能力自省导出。
- **可维护性**：CLI 只有 `plan` 一个子命令，无 query/page/filter/export 对拍入口。

## 3 可开发方向

> 消费方：`next` = Avalonia 主力宿主；`mcp` = Node 服务端；`viewer` = 旧 WinForms。
> 成本：小 / 中 / 大；「依赖」指是否需新 ABI 或跨层规范变更。

### 3.1 引擎缺口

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

### 3.4 方向判断

- **崩溃维度（R1/R2/R4/R7）是当前最明确的引擎欠账**：数据已在页里、判据与归属有已知错，过滤/聚合/枚举化三件事互相依赖，宜按 R2 → R1 → R4 → R7 排。
- **时间维度（R5/R21）价值最高但成本大**：R5 可先做（小），R21 依赖产品立项。
- **性能（R11/R13）是「低成本、全宿主受益」**，适合与功能 change 并行。
- **R18 是 MCP 侧所有新增符号的前置决策**：不先做可选符号，新增导出会让旧 dll 上的 MCP 整体不可用。

## 4 路线与依赖（core 部分）

| 阶段 | core 相关内容 | 说明 |
| --- | --- | --- |
| **P0 立即** | O1 大小写不敏感（R2 的一半）；R16 取消侧车不落盘 | 多数 ≤1 文件 |
| **P1 下一批** | 落 `logcore-crash-filter`（R1） | 与 next U3、MCP M11 同一依赖链 |
| **P2 能力扩展** | R4 聚合原语；R5 时间区间；R18 ABI 自省（与 MCP 的 M17 联动） | 分析类能力的主干 |
| **P3 大改动/新形态** | R7 `CrashKind` 枚举化；R9 UTF-16；R10 增量追加；R21 目录时间轴；R20 CLI | 需独立 change + 规范 delta |
| **并行长期** | R11/R13 性能 | 可与功能线并行 |

> 未列入阶段表的 R3/R6/R8/R12/R14/R15/R17/R19 见 §3，按消费方需求插入。

**依赖关系（关键路径，全三线）**：

```
R2（判据/归属） ──→ R1（crashKinds 过滤） ──→ M11（MCP 描述） ──→ M7（crashes/summarize）
                                     └──────→ U3（只看崩溃）
R4（聚合原语） ──→ U4（崩溃面板）/ M7 实现替换
R18/M17（可选符号） ──→ R7 / 任何新增 ABI 导出
U1（DLT 列） ──→ DLT 在 next 可用 ──→ R8（DLT 字段扩展）
U2（整结果集导出） ──→ next 可发版最小集合
```

## 5 待拍板问题（core 相关）

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。UI 宿主路线（Q1）与发版范围（Q5）见 `2026-12-05-UI-DIRECTIONS.md`。

**Q2 MCP 绑定策略（决定 core 新增导出的落地方式）**
- 原因：`binding.ts` 构造期全量硬绑，任何新增导出都会让旧 dll 上 MCP 整体不可用。
- 方案：甲 保持硬绑、新增符号时强制同步部署 dll；乙 引入可选符号（缺失即跳过能力并记日志）；丙 加 ABI 版本握手 + 明确最低版本。
- 偏向：乙 + 丙。乙让 M12 等增量可安全接入，丙让版本不匹配可诊断。

**Q3 崩溃统计落点（决定 R4 排期）**
- 原因：`mcp-crash-stats` 现在按宿主侧全量扫描实现；next 崩溃面板若同做会重复扫描，且 1 GB 外推 90–100 秒。
- 方案：甲 先宿主扫描、core 聚合后替换（当前 change 的选择）；乙 先做 core 聚合原语再统一实现；丙 两条都做。
- 偏向：甲（已立项在途）但把 R4 列为 P2，并明确「替换实现、契约不变」的 follow-up；避免两套扫描长期并存。

**Q4 崩溃类别是否需要 core 枚举化**
- 原因：core 仍裸 `u8`，MCP/C# 各自维护数字对照；新增类别时靠测试手工同步。
- 方案：甲 保持现状 + 对照表测试；乙 core 出 `CrashKind` 枚举与名字函数（需可选符号策略）；丙 只出取值集合常量。
- 偏向：乙，但必须等 Q2 的可选符号机制就绪；否则会抬高所有宿主的最低 dll 版本。

**Q6 工作树与测试夹具治理**
- 原因：`testdata/`（1 GB 级）未被忽略、四套 change 与四篇笔记未入库、DLT 归档产物未提交；既违反入库红线，也让审计链断裂。
- 方案：甲 补 `.gitignore` 模式并清理无关产物，归档产物一次性入库；乙 维持现状，仅在归档时补齐；丙 全部移出仓库。
- 偏向：甲。测试夹具若需复用，改为脚本生成或放仓库外样本目录，不随仓库分发。

## 6 交叉引用

- 同组笔记：`2026-12-05-UI-DIRECTIONS.md`（宿主路线 Q1、发版范围 Q5、U1–U20）、`2026-12-05-MCP-DIRECTIONS.md`（M1–M19、Q2/Q3/Q4 的调用方视角）
- 崩溃类别三层分工与 O1–O9 归属：`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`
- 崩溃类别契约对齐（R1–R5）：`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`
- 聚合扫描成本探针：`2026-12-03-MCP-CRASH-STATS-PROBE.md`
- 目录时间轴：`BACKLOG-DIR-TIMELINE.md`；错误聚类：`BACKLOG-ERROR-CLUSTERING.md`
- 规范：`openspec/specs/logcore/*`
- 在途 change：`openspec/changes/logcore-crash-filter`、`logcore-crash-kind-inheritance`、`mcp-crash-stats`；已完成待归档：`mcp-crash-kinds`
