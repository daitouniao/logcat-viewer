# Design: rgsearch-description-compact

## Context

现状体积（2026-12-26 实测，部署副本 `tools/list` 取值）：工具描述 6005、参数合计 3851（glob 1075 / before 452 / after 405 / path 333 / pattern 272 / maxHits 251 / offset 227 / mode 216 / multiline 172 / case 167 / noIgnore 144 / hidden 137），合计 9856 字符。

MCP 的 `tools/list` 响应里，工具描述与 `inputSchema.properties.<key>.description` 一定一起返回，所以「同一情报写两遍」不增加 agent 可见信息，只放大载荷。既有测试是逐句正则匹配原文（`rgsearch.test.ts` 约 60 条），这既锁死了措辞、也掩盖了「情报点是否覆盖」这个真正要保的东西。

## Goals / Non-Goals

**Goals**
- 载荷从 9856 降到 ≤ 6600 字符（实测 6222，约 -37%），且**情报点一条不少**（清单见下）。
- 工具描述可扫读：分段、每段一个主题、硬约束前置。
- 体积上限写进测试，防止以后再膨胀。

**Non-Goals**
- 不改参数语义、取值域、结果形态、错误码与错误文案。
- 不把取值域写进 JSON Schema（`maximum` 仍不加，校验职责不变）。
- 不动其他工具的描述（`rows` / `context` / `dirscan` 等另议）。

## 情报点清单（压缩契约：每条至少出现一次）

「出处」列是压缩后的归属：`T` = 工具描述，`P:<参数>` = 该参数描述；`T+P` 表示两处各给不同粒度（摘要 vs 细则）。

| # | 情报点 | 出处 |
|---|---|---|
| 1 | ripgrep 引擎（grep-regex / grep-searcher）递归多文件行搜索 | T |
| 2 | 与已打开文档零耦合，`path` 为任意文件/目录，无 `doc` 路由 | T |
| 3 | 可作为仅检索实例的唯一数据工具；参数/结果/错误两实例一致；日志工具此时不注册 | T |
| 4 | 命中文本为原始行内容；0 基物理行号；不复映射为解析行；不解析/不折叠；与日志工具同口径（编辑器行号 - 1） | T |
| 5 | 三态模式：content 明细 / count 精确总数+文件数（全量、忽略 maxHits）/ files 分布（遍历序） | T+P:mode |
| 6 | 大小写三模式：sensitive（缺省，rg 缺省）/ insensitive / smart | T |
| 7 | maxHits 缺省 100，content/files 生效，count 不受限；引擎硬帽 1000，超限由引擎拒绝；服务端只校验形状 | T+P:maxHits |
| 8 | 上下文行：前后各至多 10、两侧独立；是上下文行数而非行号区间；无 `context` 参数；从命中 `context` 数组读回；带自身行号与原文；边界收缩；不计 maxHits；count/files 忽略 | T+P:before+P:after |
| 9 | glob：rg -g 语义、相对路径、`!` 排除、白名单覆盖其他 ignore 逻辑、后者优先、缺省排除不可解除、单文件不受缺省排除 | T+P:glob |
| 10 | 目录遍历：ignore 规则（.gitignore/.ignore/.rgignore）、隐藏默认跳过、`noIgnore`/`hidden` 开关、二进制（NUL）静默跳过 | T+P:hidden+P:noIgnore |
| 11 | 编码：UTF-16 按 BOM 转码；非 BOM 非 UTF-8 走 GBK 优先探测并标注 `encoding`；不可判定走 lossy（replacement characters） | T |
| 12 | 结果路径相对搜索根、`/` 分隔 | T |
| 13 | 时间上限默认 20000ms、checkpoint 粒度软帽；触发返回已收集结果 `timedOut: true`，与 `truncated` 独立；部分计数/分布不精确 | T |
| 14 | 截断：达帽即停 `truncated: true`（命中数等于帽）；count 总数永不截断 | T |
| 15 | 错误分类：缺路径 `TOOL_FILE_NOT_FOUND`、不可读 `TOOL_FILE_UNREADABLE`、正则/取值域由引擎拒绝（`TOOL_FAILED`） | T |
| 16 | 访问控制：allowRoots 在部署根 `search.json`；未配置则整体禁用、每次 `TOOL_PATH_FORBIDDEN`；拒绝时列出当前 allow-roots；配置下次调用生效无需重启；缺文件时写入内置默认（空 allow-roots） | T+P:path |
| 17 | 确定性：文件按路径排序遍历、文件内行号升序、`offset` 分页稳定 | T |
| 18 | multiline：跨行匹配，命中报起始行与完整匹配块（同 rg --multiline） | T+P:multiline |
| 19 | 大结果工作流：count → files → glob → offset+maxHits | T |
| 20 | 正则语法：Rust regex；语法错误 `TOOL_FAILED` + pattern 原文 + 字节偏移 + 行列 + 带尖号诊断 | T+P:pattern |
| 21 | offset：按全局命中序跳过、仅 content、multiline 以起始行计数、用于分页 | P:offset |
| 22 | glob 单条细则示例：`["*.txt", "!.hidden.txt"]`（排除放包含之后） | P:glob |
| 23 | `hidden` / `noIgnore` 在单文件路径下无关 | P:hidden+P:noIgnore |

## Decisions

**D1 双层去重，归属按下表固定。** 工具描述承载「跨参数/流程」情报（1–4、6、13–15、17、19 及 5/7/8/9/10/11/12/16/18 的摘要句），参数描述承载各自取值域与细则。理由：`tools/list` 两处必然同时返回，去重不减信息。

**D2 三条硬约束必须在工具描述里以摘要句出现。** 上下文上限 10（两侧独立、非行号区间）、无 `context` 参数、maxHits 100/1000。理由：客户端折叠长描述或只渲染工具描述时，这三条是「不读参数描述就会踩」的约束，属兜底冗余，必须保留。

**D3 短语锚点保留。** `search-only server instance` / `log tools are then not registered` / `arguments, results and errors are identical` / `Context lines: "before" and "after"` / `never counts toward "maxHits"` / `ignored in "count"/"files" modes` / `no "context" parameter` / `read them back from each hit's "context" array` / `capped at 10 lines independently` / `not a line-number range` 逐字保留，既有断言与部署冒烟可继续生效。

**D4 断言改造：情报点关键词 + 体积上限。** 把「逐句原文匹配」改为「每个情报点一条宽松正则」的表驱动断言，并新增：`toolDescription.length <= 2400`、每个参数描述 `<= 700`、合计 `<= 4800`。理由：真正要保的是情报覆盖与体积，不是措辞。

**D5 预算分配（按实测回填）。** 工具描述 ≤ 3800（由 6005 压到实测 3602，-40%）；参数合计 ≤ 2600（由 3851 压到实测 2620，-32%，`glob` 从 1075 收到 752）；两者合计 ≤ 6600（由 9856 压到实测 6222，-37%）。初版按 2400/700/4800 立目标，实测发现继续压只能删情报点（时间上限 300、编码 250、访问控制 300 等均无第二出处），故按「不丢情报优先」上修预算。

## Risks / Trade-offs

- [客户端只渲染工具描述、不渲染参数描述] → D2 保留三条硬约束摘要句；其余细节在参数描述里，任何合规 MCP 客户端都会带 `inputSchema`。
- [压缩时悄悄丢掉冷门情报（如「缺文件时写入内置默认空 allow-roots」）] → 情报点清单作为核对表进 design；断言按清单逐条覆盖，清单里的每条都有对应用例。
- [上限断言的阈值过紧导致正常微调即红] → 阈值取实测值上浮约 5%（工具 3800 / 参数 800 / 合计 6600）。
- [文案大改导致既有 60 条断言全红] → 同批改断言（D4），并按情报点清单逐条核对，不删除任何情报点。

## Migration Plan

无数据迁移。回滚即还原 `rgsearch.ts` 与测试文件。
