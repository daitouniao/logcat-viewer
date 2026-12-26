# Proposal: rgsearch-description-compact

## Why

`rgsearch` 是唯一「描述体积」严重失衡的工具：`tools/list` 里它的工具描述 **6005 字符**，12 个参数描述合计 **3851 字符**，单次工具清单载荷 **9856 字符（≈2.5k tokens）**——每个会话、每次工具清单刷新都会进 agent 上下文。

体积主要来自**同一情报写两遍**：glob 语义（工具描述约 700 + `glob` 参数 1075）、allow-roots 与 `TOOL_PATH_FORBIDDEN`（ACCESS CONTROL 段约 700 + `path` 参数 333）、模式/上限/上下文规则、正则诊断文案，工具描述与参数描述各有一份完整叙述。agent 读 `tools/list` 时两处在同一响应里，重复不增加信息量，只增加噪声与截断风险（部分客户端会折叠超长工具描述，反而丢掉关键约束）。

## What Changes

- 工具描述与参数描述**双层去重**：详细取值域与细则只留参数描述；工具描述只留跨参数的流程性情报（实例语义、行号口径、模式选择、超时、截断、错误分类、访问控制摘要、确定性顺序、大结果工作流）。
- 工具描述改为**分段短句**（每段一个主题），并把三条最易踩的硬约束以摘要句留在工具描述里：上下文前后各至多 10 行且两侧独立、不存在 `context` 参数、`maxHits` 缺省 100 / 引擎硬帽 1000。
- 保留既有被断言的措辞锚点（`search-only server instance`、`Context lines: "before" and "after"`、`no "context" parameter`、`capped at 10 lines independently`、`not a line-number range` 等），避免无意义地推翻既有契约文字。
- 描述体积写成**测试固化的上限**：工具描述 ≤ 3800 字符、单个参数描述 ≤ 800 字符、工具+参数合计 ≤ 6600 字符，超限即红。实测落点 3602 / 2620 / 6222，较压缩前 6005 / 3851 / 9856 分别 -40% / -32% / **-37%**（合计约省 1 个 3.6k 字符的载荷）。
- 描述一致性断言从「逐句原文匹配」改为「情报点关键词断言 + 体积上限断言」，避免文案微调即红，同时保留情报覆盖度。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `mcp/file-search`：新增「描述情报覆盖与体积预算」要求（情报点必须全部覆盖、体积受上限约束、上限由测试固化）。

## Impact

- 代码：`mcp/src/tools/rgsearch.ts`（工具描述 + 12 个参数描述）。
- 测试：`mcp/test/rgsearch.test.ts`（逐句断言改情报点断言 + 体积上限）、`mcp/test/tool-description-sync.test.ts`（同上）、`mcp/dev/smoke-deploy.mjs`（描述与越界文案检查项保持）。
- 对外行为：仅描述文本变化，参数面、结果形态、错误码与文案**零变化**；`tools/list` 载荷约减半。
- 不做（范围外）：不改任何参数语义与取值域、不新增本地取值域校验（`maximum` 仍不写入 schema）、不压缩其他工具描述（另议）。
- 风险点：「去重」依赖客户端同时呈现工具描述与参数描述（MCP `tools/list` 的 `inputSchema` 是必带字段）；为兜底，三条硬约束仍在工具描述里以摘要句出现。
