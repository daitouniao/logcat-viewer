# Design

## Context

现状（实测，2026-12-05）：

- `mcp/log-access` 的「条件计数查询」需求枚举的条件列为 `msg` / `tags` / `pids` / `tids` / `levels` / `minutes` + `markedOnly`，**无 `crashKinds`**；而 MCP 工具描述（`search` / `export`）已对外写明支持 `crashKinds`，引擎侧也已实现（`crates/core/src/filter.rs` 的 `crash_kinds` 字段，值域 0..=3，另有归档 change `logcore-crash-filter` 落规范）。即：对外说明 > 权威规范。
- 服务端的空条件判定在 `mcp/src/tools/search.ts` 的 `hasValidCondition`：数组列元素非空即算有效、对象列 `values` 非空即算有效、`markedOnly === true` 即算有效。引擎的判定（`FilterExpr::normalized_is_empty`）另有一条：**级别条件恰好覆盖全部合法取值（1..=7）时该列视为不生效**。两者口径不一致——服务端判为有效，引擎判为空条件。
- 后果：`{"levels":[1,2,3,4,5,6,7]}` 这类请求，服务端放行并提交引擎，引擎按恒等（全部行）执行，计数结果等于文档总行数——恰是 `mcp/log-access` 明文禁止的「退化为全量行数统计」。
- 全部数据工具（`list` / `search` / `rows` / `context` / `export` / `marks`）都接受可选的文档标识入参，但 7 个工具的描述散文中无一提及该参数。
- 过滤条件的取值域在描述中只写「plain numeric arrays」，未写范围；引擎对越界取值直接以参数错误拒绝（级别 1..=7、分钟 0..=59、崩溃类别 0..=3）。

约束：引擎侧过滤语义与判定口径均已就位且归 `logcore/filter` 规范；本 change 只对齐 MCP 宿主侧的判定与对外披露，不动 Rust 代码。

## Goals / Non-Goals

**Goals:**

- `mcp/log-access` 的条件列清单与工具描述、引擎实现三者一致。
- 服务端空条件判定与引擎判定口径一致，「等价于空」的组合按空条件拒绝。
- 描述披露过滤条件的取值域与文档标识入参的语义。

**Non-Goals:**

- 不新增过滤列、不改任何列的匹配语义、不改引擎侧行为。
- 不实现 `crashes` / `summarize`（在途 change `mcp-crash-stats` 承担）。
- 不动任何工具的入参字段集合与结果形状。
- 不做全量描述文案的统一重写。

## Decisions

**D1 `crashKinds` 进 `mcp/log-access` 规范，写在「条件计数查询」需求内**：该需求已是全部过滤条件列的权威清单（其余工具的过滤语义都指向它），列清单缺 `crashKinds` 是本缺口的最短修法。取值集合按引擎的数字编码口径写（`0` Java / `1` Native / `2` ANR / `3` Tombstone），与行记录所携带的崩溃类别取值集合同源（`mcp/log-access` 已有该集合的记载）。理由：与既有「条件列清单 + 引擎为准（以 `crates/core/src/filter.rs` 为准）」的写法同构，不新增另一处条件契约。备选「新建 capability 专写过滤条件」被否——会把同一份契约拆两处，且与 `logcore/filter` 的模块归属重复。

**D2 空条件判定改为与服务端口径一致，且判定逻辑收敛到单一处**：服务端的有效条件判定函数当前同时服务 `search` 与 `rows`（`rows` 复用 `isEmptyCondition`），是单一入口，改造面收敛在一处。做法：以引擎的逐列判定为事实源补齐服务端判定——级别列元素集合恰好覆盖全部合法取值时视为该列不生效；其余列维持「元素/值非空即有效」。理由：判空谓词本就该与被调用的引擎一致（既有代码注释即如此声明，只是实现漏了一条），现在逐键对齐是修正而非引入新规则。备选「反过来把引擎口径放宽为『非空即有效』」被否——那会改引擎行为、波及 `logcore/filter` 规范与 C# 侧过滤，且「全选等价于不筛」在过滤语义上本就是引擎的有意设计（`compile` 对全选级别产出 `None`）。

**D3 取值域写进工具描述散文，不进规范**：取值域是「当前实现状态」（引擎常量），按项目的规范冻结粒度不进 specs，只进面向模型的描述。理由：config 明确「当前实现状态（当前实现取舍）不写进规范，归 design.md」；且取值域已由 `logcore/filter` 规范在引擎侧约束，MCP 侧只需如实披露、不必另立契约。

**D4 文档标识入参的语义写进工具描述散文**：同上，属描述层披露。该参数的失败形态（引用不存在或不匹配的文档标识返回文档不存在错误）在 `mcp/log-access` 已有记载（多处 `TOOL_DOC_NOT_FOUND` 场景），本 change 只把既有语义搬到描述面，不新增契约。

**D5 描述补写采用「在既有段落内追加」的最小 diff 方式**：沿 `mcp-tool-docs-sync`（已归档）确立的模式——以既有描述为准绳、只替换或追加必要句子，不整段重写。理由：既有描述已通过多轮断言测试看护，整段重写会放大漂移风险与评审面。

**D6 「等价于空」的补齐范围只限级别列**：引擎的 `normalized_is_empty` 只对级别列有「全选即不生效」的特判（分钟列与崩溃类别列的全选均按有效处理），故服务端判定也只补这一条，不泛化为「任意列全选即空」。理由：逐键对齐引擎事实，不发明更宽的规则；泛化会与引擎产生新的不一致。

**D7 描述面同步核查范围**：本次核查覆盖 7 个工具描述中与过滤条件、文档标识相关的全部表述，以及既有描述断言测试的覆盖情况；核查结论写入 design.md 的 D8 明细。

**D8 核查明细（tasks 4.1–4.4 的结论落档处）**

**D8.1 条件列的三处对齐核查（task 4.1）**：逐列核对「权威规范（`mcp/log-access` 主规范 + 本 change 的 specs delta）／工具描述散文／引擎实现（`crates/core/src/filter.rs`）」三处：

| 条件列 | 规范 | 描述 | 引擎 | 结论 |
| --- | --- | --- | --- | --- |
| `msg` | 「条件计数查询」需求已列 | `search` 描述已写子串／正则、只扫正文列 | `FilterExpr.msg` | 三处一致，本 change 不改 |
| `tags` | 已列 | 已写 `match` 取值与正文列的区别 | `FilterExpr.tags` | 三处一致，本 change 不改 |
| `pids` / `tids` | 已列 | 已写 `values` / `exclude` 形状 | `FilterExpr.pids` / `tids` | 三处一致，本 change 不改 |
| `levels` | 已列 | 此前只写「plain numeric arrays」，未披露取值域 | `FilterExpr.levels`（取值 1..=7，越界按参数错误拒绝） | 取值域缺口 → 本 change 按 D3 补入描述 |
| `minutes` | 已列 | 同上，未披露取值域 | `FilterExpr.minutes`（取值 0..=59） | 同上 |
| `crashKinds` | **主规范原缺**，本 change 的 delta 补入 | `search` / `export` 描述已写 0–3 与四个类别 | `FilterExpr.crash_kinds`（取值 0..=3） | 规范缺口 → 本 change 的 delta 补齐 |
| `markedOnly` | 已列 | 已写布尔语义与标记来源 | `FilterExpr.marked_only` | 三处一致，本 change 不改 |

结论：补齐后三处对齐，无冲突项；取值域按 D3 只进描述面、不进规范（属当前实现状态）。

**D8.2 `crashKinds` 取值集合的同源性（task 4.2）**：描述中的「0 Java / 1 Native / 2 ANR / 3 Tombstone」与行记录所携带的对外命名枚举（`mcp/src/logcore/crash-kind.ts` 的 `CRASH_KIND_NAMES`，编码映射 0→java、1→native、2→anr、3→tombstone）同源；引擎侧常量由既有 `mcp/test/crash-kinds.test.ts` 扫描 `crates/core/src/crash.rs` 断言。本 change 新增断言：描述中出现的类别名集合必须等于 `CRASH_KIND_NAMES` 集合（大小写不敏感），并逐个断言编码—名称对应（0→Java、1→Native、2→ANR、3→Tombstone）。

**D8.3 描述面同步核查（task 4.3）**：核查本 change 未触及的其余表述，仍与实际行为一致，本 change 不改：

- 缺省值：`rows` 页大小缺省 500、`context` 前后窗缺省 50、`marks` 的 `next`/`prev` 缺省取首／末标记 —— 与实现一致。
- 页大小上限：`rows` 与 `context` 的单侧上限 2000、超限按参数错误拒绝 —— 与 `MAX_PAGE_ROWS` 一致。
- 截断口径：单行正文超限截断并显式标记 `truncated` 与 `originalLength` —— 与 `MAX_TEXT_CHARS` 截断实现一致。
- 标记来源与持久化口径：打开时从侧车恢复 + 会话内写入的实时值、落盘异步且尽力而为、失败不作为写入错误上报 —— 与 `marks` 工具描述及既有断言一致。

本次改动触及的表述共两处新增：过滤条件取值域（levels 1–7、minutes 0–59、crash kinds 0–3，越界按参数错误拒绝）与文档标识入参语义（缺省作用于当前驻留文档，标识无匹配时按 `TOOL_DOC_NOT_FOUND` 失败）；另在 `search` / `rows` 描述中补入「级别条件覆盖全部合法级别时视为无有效条件」这一新判定口径，与 D2 的行为改动对齐。

**D8.4 与在途 change `mcp-crash-stats` 的边界（task 4.4）**：对方的 specs delta 落在 `mcp/analysis` 能力（新增「崩溃事件清单」「统计分布聚合」「聚合与清单的扫描代价可观察」「聚合口径与分页读行一致」四条需求），只消费崩溃类别取值集合，不修改 `mcp/log-access` 的「条件计数查询」需求原文；条件列的权威清单与有效条件判定口径由本 change 定义。核对结论：两者无重复定义同一需求，边界互补。

**D8.5 `list` 工具的一致性核查与描述长度核对（task 3.6 / 3.7）**：`list` 的入参只有 `path`（无文档标识入参），故无需补写文档标识语义，其描述本次未改动。描述长度（字符数，改动前 → 改动后）：`search` 2040 → 2459、`rows` 1845 → 2283、`context` 1086 → 1257、`export` 1778 → 2077、`marks` 1262 → 1453、`list` 877 → 877、`info` 275 → 275。增幅均来自本 change 的取值域披露与文档标识语义追加（每个工具 +170 至 +440 字符，占比均低于 25%），未出现显著膨胀，本 change 不做描述重写；更长描述的专门处理留待后续轮次。

## Risks / Trade-offs

- [判定收紧后，依赖「全选级别 = 取全部行」这一写法的调用方开始收到参数错误] → 该写法与 `mcp/log-access` 明文相抵（规范禁止退化为全量行数统计），且等价于调用 `list` 读总行数；属修正。缓解：归档前在部署副本上跑冒烟，并按 `TOOL_FAILED` 消息定位受影响调用。
- [描述补写使工具描述变长，模型侧 token 成本上升] → 只在语义缺口处追加句子，不重写既有段落，增幅有限。缓解：补写后核对描述总长，若某工具描述显著膨胀则拆分到下一轮专门处理。
- [`crashKinds` 写进 `mcp/log-access` 后，与在途 change `mcp-crash-stats` 的边界可能重叠] → 后者只消费崩溃类别取值集合、不定义过滤条件列，本 change 定义的是过滤条件列，边界互补不冲突。缓解：在 `mcp-crash-stats` 的归档流程中核对其 specs delta 不与本 change 的 delta 重复定义同一需求。
- [服务端判定与引擎判定再次漂移（引擎未来新增列或调整特判）] → 本次把判定收敛到单一函数并以引擎为事实源对齐，但两处仍是两份实现。缓解：在服务端判定函数的注释中锚定「以引擎过滤的判空谓词为准」的约定，并在规范 delta 中写明「判定口径 SHALL 与服务端判定一致」，使漂移时能被规范变更捕获。
