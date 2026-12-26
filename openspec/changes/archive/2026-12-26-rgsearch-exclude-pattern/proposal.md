# Proposal

## Why

`rgsearch` 的 `pattern` 只能表达「包含」，不能表达「排除」。引擎是 Rust 正则（grep-regex），不支持 lookaround，因此「匹配 A 但不含 B」这类检索（排除心跳、健康检查、噪声 tag）在当前能力下**无法表达**——调用方只能先用 `count` 摸规模、再拉全量明细人工筛。日志排障场景里这类需求高频出现，路径层的 `glob` 排除帮不上忙（它排除的是文件，不是行）。

## What Changes

- 引擎新增可选入参 `excludePattern`（行内容排除正则，Rust 正则语法）：命中行文本被该正则匹配时，该命中被剔除。
- **三态统一生效**：被剔除项不计入 `count` 总数与 `filesMatched`、不产生 `files` 分布条目、不进 `content` 明细；也因此不占 `offset` 分页序号、不占 `maxHits` 上限。
- 大小写口径与 `case` 共用；排除正则在两个正则都非法时，报 `pattern` 的错误。
- MCP 工具 `rgsearch` 暴露该参数并原样透传；工具描述与参数描述同步写明语义，描述体积上限随之上调。
- **BREAKING**：无。参数可选，缺省不启用排除，既有调用行为完全不变。

### 范围

- 引擎层：`RawSearchParams` 新增字段、命中回调处二次筛选、被剔除命中的上下文归属处理。
- MCP 层：schema 新增参数、透传、描述与描述断言同步。
- 契约层：`logcore/raw-search` 新增一条需求；`mcp/file-search` 修改参数面与描述要求。

### 非目标（out of scope）

- 不改 `glob` / `defaultExcludes` 的路径过滤语义，不合并、不改名、不加参数。
- 不做「只返回被排除项」或「反转匹配」模式（不引入单正则反转搜索）。
- 不新增排除计数、不新增 `excluded` 类回显字段，输出形状保持不变。
- 不为排除正则提供独立的大小写开关或独立的多行开关（与 `pattern` 共用 `case` 与 `multiline` 口径）。
- 不改 `count` / `files` 的其他语义（精确性、超时部分结果、截断口径）。
- 不改搜索配置 `search.json`（排除模式是调用方入参，不是服务端策略）。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `logcore/raw-search`：新增《命中内容排除》需求——排除正则的匹配对象、三态统一生效、分页与上限不计入、上下文归属、非法正则的错误通道与字段归属、全命中被排除的文件不计入命中文件数。
- `mcp/file-search`：修改《搜索工具参数面》（参数清单加入 `excludePattern`）；新增《排除参数的描述披露》（描述须写明三态统一、不计入上限与分页、共用大小写、多行按整块判定、错误归属可辨识，并以断言固化）；修改《描述情报覆盖与体积预算》的体积上限数值使其与断言一致。剔除语义本身归 `logcore/raw-search`，`mcp/file-search` 的结果形状与错误码集合不变。

## Impact

- **引擎**：`crates/core/src/raw_search.rs`（入参结构、matcher 构造、命中回调）；`crates/core/src/raw_search_tests.rs`（行为用例）。引擎 ABI 入参为 JSON，新增字段不改变既有字段语义；**部署时须同步引擎产物**，否则新参数会被静默忽略（旧产物不认识该键）。
- **MCP**：`mcp/src/tools/rgsearch.ts`（schema、透传、描述）；`mcp/test/rgsearch.test.ts`（描述情报点与体积上限常量）、`mcp/test/rgsearch.e2e.test.ts`（端到端透传）。
- **需同步核查的对外描述面**：① `rgsearch` 工具描述；② `excludePattern` 参数描述；③ 既有 `pattern` / `glob` 参数描述（确认与新参数不产生语义歧义，不重述）；④ 描述情报点清单与体积上限断言；⑤ 相关字段注释——cabi 的通用搜索入口注释只写「参数面见 spec mcp/file-search」，不枚举参数，确认结论后无需改动。另有两处硬断言须同批更新：`mcp/test/rgsearch.test.ts` 的参数名集合断言（硬编码 12 个键）、`mcp/test/tool-description-sync.test.ts` 的既有描述断言（含「不得出现 1 基口径」的否定断言）。`mcp/README.md` 不枚举工具参数（只指向工具描述），本次不改；两份 README 未描述该参数，本次不改；`docs/BUILDING.md` 已含引擎动态库同步步骤（本次为例行动作），不改。以上描述一致性均由既有描述断言测试固化，不同步更新即失败。
- **mcp 契约取舍**：`mcp/file-search` 的《搜索结果与错误通道》不做修改——结果形状与错误码集合不变，剔除语义由 `logcore/raw-search` 承载，mcp 侧只新增参数与描述义务。
- **依赖**：无新增依赖（复用 grep-regex 既有 matcher 能力）。
- **公开契约**：新增一个可选入参，工具名、既有参数、结果形状、错误码集合均不变。
