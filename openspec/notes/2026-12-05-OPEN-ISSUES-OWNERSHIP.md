# 开放问题的修改归属：core / mcp / 规范

- 状态：已定稿（归属判定，不实施）；**2026-12-06 复核：O1/O2/O4/O5/O9 已关闭，O8 仍开放**
- 日期：2026-12-05 起稿；2026-12-06 复核更新
- 关联：笔记 `2026-12-04-MCP-BLACKBOX-COVERAGE.md`（黑盒复验报告）、`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`（崩溃类别契约对齐）；change `mcp-crash-kinds`（已归档）、`logcore-crash-kind-inheritance`（已归档）、`logcore-crash-filter`（已归档）、`logcore-crash-attribution`（已归档）、`mcp-cache-maintenance`（已归档）、`mcp-crash-stats`（已归档）
- 验收结论：不适用（本文件只判定归属与落点，不含实现）

## 0 复核状态（2026-12-06）

| 编号 | 状态 | 落地证据 |
| --- | --- | --- |
| O1 `find_signal` 大小写 | ✅ 已关闭 | `cff40cb`（`eq_ignore_ascii_case`） |
| O2 崩溃类别归属外溢 | ✅ 已关闭 | `cff40cb` + `logcore/paging` 规范 |
| O3 首读缺崩溃字段 | 观察项（未复现） | 无改动 |
| O4 越界标记错误未字段化 | ✅ 已关闭 | `c7d7870` |
| O5 缓存泄漏 | ✅ 已关闭 | `mcp-cache-maintenance` 归档 + `50d6fb7` 次因修复 |
| O6 导出统一 LF | 既定行为，不改 | 有测试守护 |
| O7 单文档驻留 | 既定设计，不改 | — |
| O8 崩溃类别枚举化 | **仍开放** | core 仍为裸 `u8`，对应 R7，依赖 ABI 版本握手 |
| O9 宿主未跟进新类别 | ✅ 已关闭 | `logcore-crash-kind-inheritance` 归档 |

> 下文为 2026-12-05 的原始归属判定，保留作决策依据；状态以上表为准。

> 目的：把黑盒复验暴露的开放问题逐条落到**代码归属**上——改 `crates/`（core）、改 `mcp/src/`（mcp 对外行为）、还是改 `openspec/specs/`（规范）——避免「谁该改」在实现阶段才扯皮。
> 证据均为本机代码事实（行号可点），非推测。

## 1 归属判定口径

| 归属 | 判定标准 | 典型落点 |
| --- | --- | --- |
| **core** | 判据、判定逻辑、行切分、导出落盘、侧车写入等**引擎行为**在 `crates/` | `crates/core/src/*.rs`、`crates/cabi/src/lib.rs` |
| **mcp** | **对外呈现层**行为：工具入参校验、错误码与文案映射、引擎原语的接入与调度、缓存目录选择 | `mcp/src/**/*.ts` |
| **规范** | 行为契约本身需要改写（不改代码也要改） | `openspec/specs/<模块>/<capability>/spec.md`（经 change） |
| **无需改** | 既定设计或有测试守护的有意行为，只补文档/观察 | —— |

**硬约束**：`crates/` 与 `mcp/` 独立分发，`mcp/src/logcore/binding.ts` 在**构造期逐个硬绑**全部引擎符号（无「可选符号」机制）——新增一个引擎符号进 MCP 绑定表，等于把 MCP 的最低引擎版本抬高，且旧 dll 会让 MCP 整体不可用（见 O5 的取舍）。

## 2 归属总表

| 编号 | 开放问题 | core | mcp | 规范 | 结论 |
| --- | --- | --- | --- | --- | --- |
| **O1** | `find_signal` 大小写敏感 → native / tombstone 整类漏判 | ✅ | — | — | **纯 core 改动**，不涉及 MCP 与规范 |
| **O2** | 崩溃类别由「头行向后 3 行窗口」判定，窗口内他行类别外溢到头行 | ✅ | — | ✅ | **core 改动 + 规范澄清**（`logcore/paging` 崩溃摘要归属语义） |
| **O3** | 首读缺崩溃字段 | ⚠️ 待定位 | ⚠️ 门禁已有 | — | **未复现**，列观察项；MCP 侧门禁已存在，无需改 |
| **O4** | 越界标记错误未字段化（`engine code 6 InvalidArg` 丢 `field`） | — | ✅ | — | **纯 mcp 改动**：引擎已带 `field=row`，是 MCP 映射把它丢了 |
| **O5** | 缓存无回收，3360 MB / 266 文件 | ⚠️ 次因 | ✅ 主因 | — | **已解决（2026-12-05）**：主因在 mcp 未接入 core 已有的维护原语（由 `mcp-cache-maintenance` 落地：可选符号接入 + 首次打开前维护 + 缓存改落部署目录）；次因（取消仍落盘完整侧车）在 core（由 `50d6fb7` 修复） |
| **O6** | 导出统一 LF | ⚠️ 若要改 | — | ⚠️ 若要改 | **既定行为（有测试守护）**；默认不改，改则 core + `logcore/export` 规范 |
| **O7** | 单文档驻留，切文档后旧 docId 失效 | — | — | — | **无需改**（既定设计） |
| **O8** | 崩溃类别枚举化（`u8` → 类型） | ✅ | ⚠️ 对照表 | ⚠️ | **core 为主**（R1），MCP 对照表随之同步 |
| **O9** | 宿主未跟进 core 新类别时的呈现 | — | ⚠️ | ✅ | **规范为主**（`logcore-crash-kind-inheritance` 在途已覆盖） |

## 3 逐项归属与证据

### O1 `find_signal` 大小写敏感 —— 纯 core

- 事实：`crates/core/src/crash.rs:130-166` 的 `find_signal` 只匹配小写字面量 `signal`；`SIGNAL` / `Signal` 一律不识别。
- 实测：`SIGNAL 11 (SIGSEGV), code 1` 整行**无任何崩溃字段**；小写同义行为 `crash:"native", crashKind:1, exception:"SIGSEGV"`。
- 影响面：native / tombstone **整类漏判**（不是判错类别，是完全不报）。
- 归属：**core**。改 `crates/core/src/crash.rs` 判据（大小写不敏感）+ `crates/core/src/crash.rs` 单测补大写反例。
- **MCP 侧无需改**：MCP 只做 `crashKind` 数字 → 名称映射（`mcp/src/logcore/crash-kind.ts`），判据修复后自动受益。
- **规范无需改**：`logcore/paging` 只约束类别编码取值集合，不约束判据文本形态。

### O2 崩溃类别归属语义（窗口外溢）—— core + 规范

- 事实：`crates/core/src/segment.rs:22` `LOOKAHEAD = 3`；`segment.rs:140-147` 以**含关键字的行**为崩溃头行建 `PendingCrash`；`segment.rs:202-238` 收集头行 + 后 3 行交给 `crash::try_extract`，命中任一判据即把类别记在**头行**上（`PendingCrash.row` = 头行行号）。
- 实测（`mixed10.log`）：
  - 第 5 行 `SIGNAL 11 (SIGSEGV)`（本行不满足 native 判据）向后 3 行内命中第 7 行 `ANR in com.example.app` → 头行被判 `anr` / `crashKind:2`，且 `pkg` 取自 ANR 行。
  - `tomb.log`：`*** *** ***` 头行判 `tombstone`/`3`，其下一行 `signal 6 (SIGABRT)` 判 `native`/`1` —— 同一次物理崩溃两种类别。
  - 崩溃摘要**只落在崩溃头行**（`java10.log` 第 3 行有字段，第 4/5/6 行无）。
- 归属拆两段：
  - **core（行为）**：判定窗口的语义——头行自身判据优先、类别不外溢；或明确「类别只归属头行、块内其余行不带类别」。这是引擎行为改动，须在 `crates/core/src/crash.rs` + `crates/core/src/segment.rs` 落地并补单测。
  - **规范（契约）**：崩溃摘要的**归属语义**（哪一行承载类别、块内是否共享类别、头行不满足判据时是否允许无类别）当前 `openspec/specs/logcore/paging/spec.md` 未明写 → 需经 change 补 delta。
- **注意**：`logcore-crash-kind-inheritance`（在途）**不覆盖**本项——它只补「宿主未跟进新类别时按未知呈现」的规则，不动判定与归属语义。
- **MCP 侧无需改**：MCP 透传 `crashKind` 原值，语义修正后自动受益。

### O3 首读缺崩溃字段 —— 未复现，列观察项

- 复验：5 组场景首读均带完整崩溃字段（文首崩溃块 / 第 3 行崩溃块 / 混合类型 / 30 万行大文件 / 侧车命中重开）。
- 机制：`mcp/src/docs/manager.ts:321-329` 以 `rowCount` 调用成功为 Loaded 门禁，引擎装载完成时崩溃摘要已定稿（`crates/core/src/segment.rs`）。
- 归属：**暂无归属**。若再现，先查 core 装载时序（崩溃摘要在装载中途是否可见）与 MCP 门禁是否被绕过；**当前两侧都不需要改**。

### O4 越界标记错误未字段化 —— 纯 mcp

- 事实：**core 已经带字段**——`crates/cabi/src/lib.rs:320` 注释明写「越界返回 `INVALID_ARG("row")`」，`crates/core/src/error.rs:87-92` 规定 `INVALID_ARG` 的 `field` 为必带键。
- 丢失点：`mcp/src/logcore/codes.ts` 的 `mapEngineError` default 分支只取 `params.reason`，**不取 `params.field`** → 文案退化为 `Logcore operation failed (engine code 6 InvalidArg)`。
- 对照：`export` 的路径类拒绝能显示 `field: path`，差别就在于 export 走的是引擎**受理守卫**（`manager.ts:786`）而非这条错误码映射。
- 归属：**mcp**。改 `mcp/src/logcore/codes.ts` default 分支，把 `params.field` 纳入文案（形如 `Invalid argument: row`）；同步 `mcp/src/logcore/codes.ts` 的单测与描述断言。
- **core 无需改**（引擎信息已足）；**规范**：`mcp/log-access` 的错误文案一致性是否需明写，待定（可选，不强制）。

### O5 缓存泄漏 —— 主因已在 mcp 侧解决（2026-12-05），次因已在 core 侧修复

**这是本轮归属判定中最重要的一条反转：core 早已提供维护能力，缺的是 MCP 侧接入。**

> **2026-12-05 更新**：MCP 侧主因已解决——change `mcp-cache-maintenance` 归档（规范 `mcp/cache-maintenance`）：MCP 以「可选符号」方式接入 `logcore_startup_maintain`，并在首次打开文档前执行一次启动维护；缓存与配置同时改落 MCP 自身部署目录（`logcat-mcp/cache`），旧的 `%LOCALAPPDATA%\logcat-mcp\cache`（实测曾达 4243.6 MB）不再使用、无迁移。core 侧次因（取消打开仍落盘完整侧车）已由 `50d6fb7`（fix(logcore): 取消装载不再落盘完整侧车）修复。下文为当时的判定原文，保留作决策依据。

- core 已有原语：`crates/cabi/src/lib.rs:667` 导出 `logcore_startup_maintain(request{cacheDir, tempDir, entryLimitBytes?, dirLimitBytes?})`；实现 `crates/core/src/maintain.rs:102-186`：
  - 删除含 `.tmp-` 的临时写入残留（`maintain.rs:132-140`）；
  - 删除超过单条目上限的 `.lcs`（`maintain.rs:153-161`）；
  - 按 last-used LRU 淘汰到目录总量上限（`maintain.rs:171-186`）；
  - 删除损坏条目、清 tempDir。
- C# 两侧**均已接入**：`logcat-viewer/Services/Logcore/LogcoreSource.cs:339`（`StartupMaintain`）、`logcat-next/Next.Interop/LogcoreMaintenance.cs:64`，且有集成测试（`tests/logcat.Tests/SourceAcquireCaptureITs.cs:288+`）。
- **MCP 侧完全没有接入**：`mcp/src/` 全文无 `maintain` 字样；`mcp/src/logcore/binding.ts` 逐个硬绑 30+ 符号，其中**没有** `logcore_startup_maintain`。
- 而泄漏恰好发生在 MCP 的缓存目录：`mcp/src/server.ts:62-66` 把 `cacheDir` 解析为 `%LOCALAPPDATA%\logcat-mcp\cache` —— 正是积压 3360 MB 的那个目录。
- 实测构成：27 个 `cancel_big_*.lcs`（**已完成**侧车，各 114.4 MB，合计 2918 MB）+ 53 个 `*.lcs.tmp-0`（214 MB）+ 183 个普通 `.lcs`（228 MB）。每次打开新文件还会新增一条侧车（本轮探针即新增 12 条）。

**归属拆分：**

| 子项 | 归属 | 落点 | 说明 |
| --- | --- | --- | --- |
| 未调用维护原语 → 缓存无上限 | **mcp（主因）** | `mcp/src/logcore/binding.ts` + `mcp/src/server.ts` / `mcp/src/docs/manager.ts` | 启动时调用 `logcore_startup_maintain`，传 `cacheDir`/`tempDir` 与容量上限 |
| 取消打开仍落盘完整侧车 | **core（次因）** | `crates/core/src/source.rs:2197` `spawn_pending_save` 与取消路径 | 取消即应不落盘，或落盘后删除；否则每次取消都留 114 MB |
| 临时文件残留 | core 已有能力 | `crates/core/src/maintain.rs` | 只要 MCP 调用维护即被清掉；无需 core 改动 |

**接入方式有取舍（须拍板）：**

- **硬绑**（与 C# 侧一致）：把 `logcore_startup_maintain` 加进 `binding.ts` 的绑定表。代价：`binding.ts` 是构造期全量硬绑，缺该导出的旧 dll 会让 **MCP 整体不可用**（不只是跳过维护）→ 等于抬高 MCP 的最低引擎版本。
- **可选符号**：给 `binding.ts` 增加「可选绑定」形态，符号缺失时跳过维护并记日志，不影响可用性。代价：改动 MCP 的绑定结构，触及 `mcp/server-shell` 的引擎可用性契约（需规范 delta）。
- 建议：**可选符号**（与 `2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md` §R2 的「MCP 不宜强绑新增 core 名字函数」同一顾虑）。

### O6 导出统一 LF —— 既定行为，默认不改

- 事实：导出行文本与行尾由 core 决定——`crates/core/src/export.rs:305-316` 写出 `normalize(源字节切片)` + `\n`；`crates/core/src/encoding.rs:30` 的 Utf8 路径零拷贝借用。实测 CRLF 源（32 B）→ 导出 29 B，差 3 = 每行一个 CR。
- 既定性证据：`crates/core/src/export.rs:744` `export_content_matches_page_text`、`778` `export_matches_page_text_bytes` —— 「导出内容与 `rows` 文本一致」是有测试守护的**有意行为**。
- 归属：**默认不改**。若确需「与源文件逐字节一致」，则改 **core**（写出源字节切片，不做行尾归一）+ 改 **`logcore/export` 规范**（导出内容契约）；**MCP 无需改**（只转发路径与字节数）。
- 现状判定：**文档口径问题**，不是缺陷。下游按字节比对需注意（已写进黑盒报告）。

### O7 单文档驻留 —— 无需改

- `doc` 参数只对单驻留文档有效，切文档后旧 docId 立即 `TOOL_DOC_NOT_FOUND`（复核实测）。属既定设计（先建后切），调用方按路径重新打开即可。
- 归属：**无需改**；若要改（如多文档会话）属新能力，需另立 change。

### O8 崩溃类别枚举化（R1）—— core 为主

- 现状：`crates/core/src/crash.rs:10-13` 类别仍是裸常量 `u8`（`KIND_JAVA=0` / `KIND_NATIVE=1` / `KIND_ANR=2` / `KIND_TOMBSTONE=3`），代码层无类型约束。
- 归属：**core**（`u8` → `CrashKind` 枚举，改 `crates/`、跨 3+ 文件，属较大改动）→ 连带 **mcp** 对照表与单测（`mcp/src/logcore/crash-kind.ts`）→ 连带 **规范**（若同步新增名字函数导出，则触及 R2 的绑定耦合顾虑）。
- 现状：**仍开放**，无在途 change 覆盖。

### O9 宿主未跟进新类别（R4）—— 规范为主，已覆盖

- `logcore-crash-kind-inheritance`（在途）已把「宿主未同步时按未知呈现、不得自行推断」写入 `logcore/paging`，并补明文 `logcore/query` / `logcore/capture-read` 的取值集合继承。
- 归属：**规范**（在途 change 已覆盖）；**mcp** 侧只需保证 `unknown` 呈现与原数字码保留（`mcp-crash-kinds` 已实现并有断言）。

## 4 与契约对齐笔记遗留项（R1–R5）的归属对应

| 遗留 | 内容 | 归属 | 与本笔记的关系 |
| --- | --- | --- | --- |
| R1 | crates 侧无枚举类型 | **core** | = O8 |
| R2 | MCP 不宜强绑新增 core 名字函数 | **mcp（绑定策略）** | 直接约束 O5 的接入方式选择 |
| R3 | host 表达层无规范绑定 | 规范（明确不建立） | 决策已定，守护靠对照表单测 |
| R4 | core 新增类别时宿主跟进无强制机制 | 规范（`logcore-crash-kind-inheritance` 部分覆盖） | = O9；**强制同步机制仍未解决** |
| R5 | 归档 change 的跳过痕迹 | 仅记录 | 无需改 |

## 5 建议的改动切分

| 归属 | 建议 change | 覆盖 | 备注 |
| --- | --- | --- | --- |
| **core** | `logcore-crash-attribution`（新） | O1（判据大小写）+ O2 的行为部分（归属语义） | 改 `crates/core/src/crash.rs`、`crates/core/src/segment.rs` + 单测；**引擎侧 dll 需同步到部署目录** |
| **规范** | 并入上述 change 的 specs delta | O2 的契约部分 | 改 `logcore/paging`（崩溃摘要归属语义）；涉及 `logcore/query` / `logcore/capture-read` 的继承表述按需同步 |
| **mcp** | `mcp-error-field-mapping`（新，小） | O4 | 改 `mcp/src/logcore/codes.ts` + 描述/单测断言；契约版本是否递增待定（非不兼容变更，倾向不递增） |
| **mcp** | `mcp-cache-maintenance`（新，小） | O5 主因 | 改 `mcp/src/logcore/binding.ts`（可选符号）+ 启动流程调用维护原语；**需拍板绑定策略**，倾向可选符号 |
| **core** | 可并入 `logcore-crash-attribution` 或单列 | O5 次因（取消仍落盘完整侧车） | `crates/core/src/source.rs` 取消路径；影响面比 O1 大，建议单列 |
| **规范** | `logcore/export`（可选） | O6 | 仅当决定改「导出与源逐字节一致」才动；默认不动 |

**边界提醒**：`mcp-crash-stats`（在途）会消费崩溃类别做统计聚合 —— 在 O1/O2 修复前上线，统计结果会把漏判与错类带进去。建议 `mcp-crash-stats` 的 apply 依赖 O1/O2 先落地，或在其 design 中写明「类别准确性依赖上游修复」。

## 6 最小行动清单（按成本 / 收益排序）

| 序 | 动作 | 归属 | 成本 | 收益 |
| --- | --- | --- | --- | --- |
| 1 | `find_signal` 大小写不敏感 + 单测 | core | 极小（1 文件） | 消除 native / tombstone 整类漏判 |
| 2 | `codes.ts` default 分支带出 `params.field` | mcp | 极小（1 文件） | 越界错误可读、与 export 口径统一 |
| 3 | MCP 启动调用 `logcore_startup_maintain`（可选符号） | mcp | 小（2 文件） | 立停 3360 MB 缓存增长；需先定绑定策略 |
| 4 | 取消打开不落盘完整侧车 | core | 中（取消路径 + 侧车时序） | 消除 114 MB / 次 的主要泄漏 |
| 5 | 崩溃类别归属语义定稿（core + `logcore/paging` 规范） | core + 规范 | 中偏大 | 消除「同一次崩溃两种类别」与类别外溢 |
| 6 | `CrashKind` 枚举化 | core | 大（较大改动） | 类型安全；可后置 |

## 7 交叉引用

- 黑盒复验报告（现象、夹具、复现步骤）：`openspec/notes/2026-12-04-MCP-BLACKBOX-COVERAGE.md`
- 崩溃类别三层分工与已拍板决策（D1–D5、遗留 R1–R5）：`openspec/notes/2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`
- 涉及 change：`mcp-crash-kinds`（在途，15/15）、`logcore-crash-kind-inheritance`（在途）、`logcore-crash-filter`（在途）、`mcp-crash-stats`（在途）
