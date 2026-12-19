# logcat MCP 黑盒覆盖测试与复核报告

- 状态：已定稿（复核修订版）
- 日期：2026-12-04
- 关联：change `mcp-crash-kinds`（在途，待验收）、`logcore-crash-kind-inheritance`（在途）、`logcore-crash-filter`（在途）、`mcp-crash-stats`（在途）
- 被测部署：`D:/06.install/logcat-viewer/mcp/dist/src/index.js`（本机会话 MCP 实际注册路径）
- 验收结论：不适用（本文件为测试与复核记录，不实施）

> 本轮为**复核修订版**：2026-12-04 23:05 起对原报告逐条复验，纠正 1 条结论、定位 2 处根因、量化 1 项缓存问题。
> 复核对象与原报告同一份部署（见 §0 口径澄清）。
> 各问题的**修改归属**（core / mcp / 规范）见 `2026-12-05-OPEN-ISSUES-OWNERSHIP.md`。

- 被测对象：`logcat` MCP 服务（stdio），`node D:/06.install/logcat-viewer/mcp/dist/src/index.js`
- 服务端自述（复核时经 `info` 实测）：serverVersion 0.1.0，contractVersion 0.2.0，协议 2025-11-25（宿主协商），transport stdio
- 测试方式：仅通过 MCP 协议调用 7 个工具（`info` / `list` / `search` / `rows` / `context` / `export` / `marks`），不读服务端源码做断言；复核阶段辅以引擎源码定位根因（根因定位不属黑盒断言）
- 用例总数：原轮约 60 条 + 本轮复核约 30 条，覆盖 7 个工具的全部正常路径、错误路径与边界

## 0 口径澄清（复核新增）

本机存在**两份互不同步的 MCP 部署**，原报告未区分：

| 路径 | 性质 | 最后构建 |
| --- | --- | --- |
| `D:\06.install\logcat-viewer\mcp` | 本机会话 MCP 实际注册路径（`mcp.json` 的 `args`），本报告实测对象 | 2026-12-04 22:51 |
| `D:\06.install\LogcatUse\logcat-mcp` | `AGENTS.md` §2.7 记载的部署目标 | 2026-12-03 21:38（落后一个构建周期） |

原报告的实测结论只对前者成立。后续引用本报告时须写明被测路径，否则会与规范记载的部署目标混淆。

## 夹具

原轮夹具文件已随上一会话工作区回收（缓存目录中仅残留其侧车 `utf8_*` / `gbk_*` / `empty_*` / `startup_*`，可作存在性佐证）：

| 文件 | 用途 |
| --- | --- |
| `utf8.log` | 10 行 logcat 格式 UTF-8，覆盖多 level、多 pid/tid、多 tag、FATAL 异常、SIGSEGV、ANR |
| `gbk.log` | 3 行 GBK 中文日志 |
| `binary.bin` | 12 字节二进制 |
| `empty.log` | 0 字节空文件 |
| `Log/startup.log` | 真实项目日志 147 行（非 logcat 格式） |

本轮复核新增夹具（位于 `%TEMP%\logcat-bb-20261204\`，可随时重建）：

| 文件 | 内容要点 | 用途 |
| --- | --- | --- |
| `java.log` | 3 行 Java 崩溃块（头行 / Process 行 / 异常行） | 单类崩溃基线 |
| `java10.log` | 10 行，崩溃头在第 3 行 | 验证「首读是否缺崩溃字段」 |
| `nat_lower.log` | `signal 11 (SIGSEGV), code 1`（小写 signal） | native 归类基线 |
| `nat_upper.log` | `SIGNAL 11 (SIGSEGV), code 1`（大写 SIGNAL） | 大小写敏感性 |
| `anr.log` | `ANR in com.example.app (com.example.app/.Main)` | ANR 归类基线 |
| `tomb.log` | `*** *** ***` 头 + `signal 6 (SIGABRT)` | tombstone 块内类别一致性 |
| `mixed10.log` | Java 块 + 大写 SIGNAL 行 + ANR 行同窗 | 复现原报告「问题 2」 |
| `big.log` | 30 万行 / 20.9 MB，崩溃头在第 15 万行 | 大文件装载与崩溃摘要 |
| `crlf.log` | 3 行 CRLF | 导出行尾一致性 |

夹具重建（PowerShell，UTF-8 无 BOM；崩溃行前缀 `01-01 00:00:00.000  1000  1000 E <Tag>: `）：

```powershell
$dir = Join-Path $env:TEMP 'logcat-bb-20261204'; New-Item -ItemType Directory -Force -Path $dir | Out-Null
$enc = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText("$dir\nat_lower.log", "01-01 00:00:00.000  1000  1000 F libc: signal 11 (SIGSEGV), code 1, fault addr 0x0`n", $enc)
[System.IO.File]::WriteAllText("$dir\nat_upper.log", "01-01 00:00:00.000  1000  1000 F libc: SIGNAL 11 (SIGSEGV), code 1, fault addr 0x0`n", $enc)
[System.IO.File]::WriteAllText("$dir\anr.log",      "01-01 00:00:00.000  1000  1000 E ActivityManager: ANR in com.example.app (com.example.app/.Main)`n", $enc)
[System.IO.File]::WriteAllText("$dir\tomb.log",      "01-01 00:00:00.000  1000  1000 F tombstone: *** *** *** *** *** *** *** *** *** *** *** *** *** *** *** ***`n01-01 00:00:00.001  1000  1000 F tombstone: signal 6 (SIGABRT), code -6`n", $enc)
[System.IO.File]::WriteAllText("$dir\crlf.log",      "line one`r`nline two`r`nline three`r`n", $enc)
```

`mixed10.log` / `java10.log` / `big.log` 同法构造（`big.log` 为 30 万行 filler + 第 15 万行处插入 Java 崩溃块）。

## 覆盖结果

### info
- [x] 返回 serverVersion / protocolVersion / contractVersion / capabilities / transport（复核实测值与原报告一致）

### list
- [x] 打开 UTF-8 日志 → rowCount/encoding=Utf8/identity 哈希
- [x] 打开 GBK 日志 → encoding=Gbk
- [x] 打开空文件 → rowCount=0
- [x] 省略 path → 返回当前驻留文档
- [x] 二进制文件 → `TOOL_FORMAT_UNSUPPORTED`
- [x] 目录 → `TOOL_FORMAT_UNSUPPORTED`（"Input is a directory"）
- [x] 文件不存在 → `TOOL_FILE_NOT_FOUND`
- [x] 相对路径 → `TOOL_FAILED`（明确要求绝对路径）
- [x] 空字符串 path → `TOOL_PATH_REQUIRED`

### search
- [x] msg 子串（默认大小写不敏感）→ count=3
- [x] msg `case:true` → count=1
- [x] msg 正则 `FATAL.*Exception` → count=1
- [x] msg 正则语法错误 → `TOOL_FAILED`（Logcore syntax）
- [x] msg `op:or` → count=4；`op:and` → count=1
- [x] msg `exclude:true` → count=7（10-3）
- [x] msg 只匹配消息体，不扫 tag（搜 tag 名 → 0 命中），符合文档说明
- [x] tags `exact` → 7；tags `substring` → 7
- [x] pids → 8；tids → 1；levels `[3]` → 3；minutes `[0]` → 10
- [x] 空 query `{}` → 拒绝并提示改用 `list`
- [x] resolve 模式：anchor=5→row 2（平局取小）、anchor=100→row 9（越过末命中）、anchor=0→row 2、无命中→row null
- [x] markedOnly 过滤与 marks 写入联动

### rows
- [x] 正向翻页 `start`/`count`
- [x] 负数尾读 `start:-3` → 返回末 3 行
- [x] 反向翻页 `end:5,count:2` → 第 3-4 行
- [x] `start:0` → 明确报错
- [x] 带 filter → 返回 hitCount 与命中行
- [x] 空 filter `{}` → 拒绝并提示省略 filter
- [x] 越界 page size（3000）由 schema 层拦截（上限 2000）

### context
- [x] 正常窗口
- [x] 头尾越界自动裁剪（anchor=1 / anchor=10）
- [x] anchor 超出总行数 → 报错
- [x] before/after=0 → 仅锚点行
- [x] before=-1 由 schema 层拦截

### marks
- [x] mark / unmark / clear，markedCount 计数正确
- [x] next / prev 导航（含带 anchor，导航严格排除锚点本身）
- [x] 无更大/更小标记 → row null 而非报错
- [x] row=0 → 友好报错（复核实测：`row must be an integer line number >= 1 (1-based, matching the total row count)`）
- [x] row=99（超出总行数）→ 报错，但错误信息为引擎原始码（见问题 3，复核复现）
- [x] 标记落盘到 `*.lcm`，重新打开同一文件后 markedCount 正确恢复（跨会话持久化生效）

### export
- [x] 整篇导出 → 10 行 / 676 字节，内容为原始记录文本，无表头无 BOM
- [x] 带 filter 导出 → 3 行
- [x] 空结果集 → 0 字节文件且成功
- [x] 目标已存在且未给 overwrite → 拒绝（field: path）
- [x] 目标为当前源文件 → 拒绝
- [x] 目标父目录不存在 → 拒绝
- [x] overwrite=true → 成功覆盖
- [x] 真实日志导出 147 行 / 14648 字节
- [x] 复核补测：CRLF 源（32 字节）→ 导出 29 字节，CR 被逐行去除（见问题 5）

## 发现的问题

### 1. ~~冷启动首读缺少崩溃字段~~ → **复核未复现，降级为待观察**（状态：未复现）
原报告称「同一文档首次 `rows` 全量读取中，崩溃行没有 `crash` / `crashKind` 字段；随后的任何一次读取都会补上」。

复核做了 5 组独立验证，**全部首读即带完整崩溃字段**：

| 场景 | 结果 |
| --- | --- |
| `java.log`（3 行，崩溃块在文首）首读 | 第 1 行即带 `crash:"java", crashKind:0, exception, pkg` |
| `java10.log`（10 行，崩溃头在第 3 行，与原报告同形）首读 | 第 3 行即带完整崩溃字段 |
| `mixed10.log` 首读 | 第 2、5、7 行均带崩溃字段 |
| `big.log`（30 万行）首读 + 定位读 | 第 150002 行带 `crash:"java"` |
| 重新打开（命中已落盘侧车）首读 | 崩溃字段仍在 |

机制侧也能解释为何「首读缺字段」不应发生：MCP 侧 `awaitLoaded` 以 `rowCount` 调用成功作为 Loaded 判定（`mcp/src/docs/manager.ts:321-329`），而崩溃摘要在引擎装载阶段即随侧车 payload 定稿（`crates/core/src/segment.rs:140-238`），Loaded 之后读到的必然是定稿结果。

**结论**：当前构建下原结论不成立，降级为「一次性观察，待后续版本复核」。若再现，最可能的解释是当时的构建早于 `mcp-crash-kinds`（崩溃字段尚属 passthrough 暗字段）或装载未完成时即被读取。规避建议（先用 `search` 定位再读）仍然有效，可保留。

### 2. 崩溃类型归类不准 → **复现并定位到两个独立根因**（状态：确认，根因已明确）
原报告的现象（SIGSEGV 行被判为 `anr` / `crashKind:2`）在 `mixed10.log` 上**原样复现**：

```
第 5 行  SIGNAL 11 (SIGSEGV), code 1, fault addr 0x0
         → crash:"anr", crashKind:2, pkg:"com.example.app"
```

但原报告推测的「块级归类把整块类型落到末尾行」**不成立**。实际是两个可分别修复的缺陷：

**根因 A：`find_signal` 大小写敏感，native / tombstone 整类漏判**（`crates/core/src/crash.rs:130-166`）

判定只认小写字面量 `signal`，`SIGNAL` / `Signal` 一律不识别。实测：

| 夹具 | 结果 |
| --- | --- |
| `nat_lower.log`：`signal 11 (SIGSEGV), code 1` | `crash:"native", crashKind:1, exception:"SIGSEGV"` ✅ |
| `nat_upper.log`：`SIGNAL 11 (SIGSEGV), code 1` | **无任何崩溃字段** ❌ |

即真实 native 崩溃若以大写形式出现，会被完全漏掉（不是「判成别的类」，是「什么都不报」）。原报告「native / tombstone 两类在本次样本中从未出现」正是这个原因，而非样本缺失。

**根因 B：类别由「崩溃头行向后看 3 行」的窗口判定，窗口内他行类别会外溢到头行**（`crates/core/src/segment.rs:22,202-238`）

判定顺序为 java → native → anr，任一命中即定案并记在**头行**上（`PendingCrash.row` = 头行行号）。头行本身不满足判据时，窗口内后续行的类别会被记到头行：

- `mixed10.log` 第 5 行（大写 SIGNAL，本行不满足 native 判据）向后 3 行内命中第 7 行的 `ANR in com.example.app` → 头行被判为 anr，且 `pkg` 取自 ANR 行 → 与原报告观测完全一致。
- 连带效应：`tomb.log` 中 `*** *** ***` 头行判 `tombstone`/`3`，其下一行 `signal 6 (SIGABRT)` 判 `native`/`1` —— **同一次物理崩溃在相邻两行给出两种类别**。

补充事实：崩溃摘要**只落在崩溃头行**（`java10.log` 第 3 行有字段，第 4、5、6 行无），调用方不应假定整块崩溃行都带类别。

**修复方向（待决）**：A 为判据文本的大小写放宽（core 侧 `find_signal` 改大小写不敏感 + 补测试）；B 为「头行自身判据优先、类别不外溢」或「崩溃块只归属头行」的确切语义定稿 —— 涉及 `logcore/paging` 的崩溃摘要契约语义，属需走 OpenSpec change 的较大改动。注意在途 change `logcore-crash-kind-inheritance` **不解决本问题**（它只补规范文本，不动判定逻辑）；`logcore-crash-filter` 只做崩溃条件过滤下推，也不覆盖归类正确性。

### 3. 越界标记的错误信息未做字段化 → **复核复现**（状态：确认）
`marks` 的 `row=99`（超出总行数）返回引擎原始错误：`Logcore operation failed (engine code 6 InvalidArg)`，未指出是 `row` 字段；而 `row=0` 反而有友好文案（`row must be an integer line number >= 1 ...`）。同一工具内两类越界的错误口径不一致，与 export 的 `field: path` 风格也不统一。

### 4. 缓存目录缺少清理策略 → **复核复现，且规模远超原报告**（状态：确认，量级修正）
`%LOCALAPPDATA%\logcat-mcp\cache` 实测 **266 个文件 / 3360 MB**：

| 类别 | 数量 | 体积 | 说明 |
| --- | --- | --- | --- |
| `cancel_big_*.lcs` | 27 | **2918 MB** | 单个均 114.4 MB —— **被取消的打开仍留下完整侧车**（不只是临时文件） |
| `*.lcs.tmp-0` | 53 | 214 MB | 最早的 11/28，最新的 12/4 22:03；临时文件同样不被回收 |
| 其他 `*.lcs` | 183 | 228 MB | 正常侧车 |
| `*.lcm` | 3 | ~0 | 标记侧车 |

补充事实：

- 原报告把 `big_*` / `cancel_big_*` 统称为「`.lcs.tmp-0` 临时文件」，实际**体积主体是已完成侧车（`.lcs`）而非 tmp** —— 泄漏的主因是取消路径仍然落盘完整侧车，而不是临时文件残留。
- 每次打开新文件都会新增一条侧车：本轮探针本身即新增 12 条（`java_*.lcs`、`mixed10_*.lcs`、`big_*.lcs` 8.58 MB 等），缓存无上限、无过期、无容量回收。

**建议**：① 取消路径不得落盘侧车，或落盘后立即删除；② 临时文件按 mtime 设过期回收；③ 缓存总量设上限（按 LRU 淘汰）；④ 取消路径与侧车写入的时序需在设计层对齐（`crates/core/src/source.rs:2197` 的 `spawn_pending_save` 与取消路径）。

### 5. 导出统一为 LF 行尾 → **复核复现**（状态：确认）
`crlf.log` 源 32 字节（3 行 CRLF）→ 导出 29 字节，差值恰为 3（每行一个 CR 被去除）。与 `rows` 返回文本一致（rows 不含 CR），但与源文件非逐字节相同，下游按字节比对需注意。

### 6. 单文档驻留模型 → **复核复现**（状态：确认，属设计而非缺陷）
打开新文档后旧 `docId` 立即失效（`TOOL_DOC_NOT_FOUND: No open document matches doc id: doc-17`，复核实测），docId 单调递增不复用。调用方若缓存了 docId，切文件后全部失效，需按路径重新打开。

## 复核新增的正面确认

- 崩溃类别取值与 core 编码一一对应：`java=0` / `native=1` / `anr=2` / `tombstone=3`，未知编码按 `unknown` 呈现且保留原数字，与 `openspec/notes/2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md` 的对照表一致。
- 契约版本 `0.2.0`、`crash`（命名枚举）+ `crashKind`（数字）双字段已在**实测部署**中生效 —— 原报告的实测对象已包含 `mcp-crash-kinds` 的成果。
- 工具数量仍为 7，工具清单未变。

## 与在途 change 的关系

| change | 状态 | 与本报告的关系 |
| --- | --- | --- |
| `mcp-crash-kinds` | 15/15 完成（待验收/归档） | 已在被测部署中生效；本报告实测的 `crash`/`crashKind` 形态即其契约 |
| `logcore-crash-kind-inheritance` | 在途（仅改规范文本） | **不覆盖**问题 2（不改判定逻辑）；只补「宿主未跟进新类别时按未知呈现」的规则 |
| `logcore-crash-filter` | 在途（崩溃条件过滤下推） | 不覆盖问题 2；解决的是「只筛崩溃行」当前不可用（`filter` 无 crash 列） |
| `mcp-crash-stats` | 在途（崩溃清单/统计聚合） | 与本报告无直接冲突；问题 2 的根因若不修，统计聚合会把错误类别带入统计 |

**建议**：问题 2 的两个根因（core 判据大小写、类别归属语义）尚未被任何在途 change 覆盖，值得单独立一个 change。

## 结论

7 个工具的全部正常路径与错误路径均按文档描述工作，带码失败（`TOOL_*`）与结构化输出稳定，GBK 转码、标记持久化、导出守卫、翻页与导航语义全部通过。

复核修订后的状态：

| 编号 | 结论 | 修订 |
| --- | --- | --- |
| 1 | 首读缺崩溃字段 | **未复现**，降级为待观察（5 组场景首读均带完整字段；`awaitLoaded` 以 rowCount 为完成门禁） |
| 2 | 崩溃类型归类不准 | **确认并细化**：根因 A（`find_signal` 大小写敏感 → native/tombstone 整类漏判）+ 根因 B（向后 3 行判定窗口导致类别外溢到崩溃头行）；原报告的「块级归类落到末尾行」推测不成立 |
| 3 | 越界标记错误未字段化 | 确认，复现 |
| 4 | 缓存缺清理策略 | 确认，规模修正为 3360 MB / 266 文件；泄漏主因是**取消路径落盘完整侧车**（27 × 114 MB = 2918 MB），非临时文件残留 |
| 5 | 导出统一 LF | 确认，复现（32 → 29 字节） |
| 6 | 单文档驻留模型 | 确认，复现；属设计而非缺陷 |

未发现功能性阻断缺陷；需要后续版本处理的是问题 2（归类正确性，影响任何以崩溃类别为输入的统计与筛选）与问题 4（缓存卫生），问题 3、5 为一致性改进项。
