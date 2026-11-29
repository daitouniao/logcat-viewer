# Proposal: MCP 查询条件如实暴露（mcp-filter-surface）

## Why

MCP 数据工具的过滤条件是**原样透传**引擎 filter JSON 的：正则模式（`msg.mode="regex"`）、
列条件（`levels` / `pids` / `tids` / `minutes` / `tags`）、多条件相交、排除与大小写开关，
引擎侧全部可用。但对外面有三处没有如实暴露，导致 MCP 客户端（LLM agent）实际用不出这些能力：

1. **工具描述不完备**：`search` 描述首句写死 "substring filter"，正文虽提及 tags/pids/tids
   形状，但正则模式、数组列（`levels` / `minutes`）与 `markedOnly` 完全未提及；`rows` 只说
   "same column-keyed shape as search"。客户端从描述无法发现这些能力。
2. **spec 窄于实现**：`mcp/log-access` 的「子串计数查询」需求只承诺子串语义，正则与列条件
   属于实现超出 spec 的部分——行为没有契约保障。
3. **空条件判定误伤数组列**：`isEmptyCondition` 把列值本身为数组的条件
   （`{"levels":[3]}`、`{"minutes":[5]}`）判为空条件误拒——这是引擎接受的有效条件，
   属于实现缺口。

本次只把 MCP 对外面与实现对齐，不改引擎、不改透传机制。

## What Changes

- **REMOVED + ADDED**（「子串计数查询」撤销，替换为「条件计数查询」）`search` 的计数条件
  契约：条件形状与引擎过滤 JSON 全量一致——`msg` 支持子串与正则模式，`tags` / `pids` /
  `tids` / `levels` / `minutes` 列条件可用，多条件相交、值间逻辑组合（`op`）、排除
  （`exclude`）与大小写（`case`）语义与引擎既有过滤语义一致；空条件拒绝口径修正为
  「任一列条件非空，或 `markedOnly=true`」，数组列不再误拒。
- **MODIFIED** `rows` 的 `filter` 收口：空 filter（不含任何有效匹配条件，如空对象）以
  参数错误拒绝（`TOOL_FAILED`），SHALL NOT 等效为全量行分页——与 `search` 的空条件口径
  统一（共用同一判定函数）；`filter` 条件形状的描述同步（含正则），分页契约行为本身不变。
- **ADDED** 工具描述如实写全条件形状：列键名、`msg.mode` 双模式、`op` / `exclude` / `case`
  键位与取值——MCP 客户端的能力发现完全依赖工具描述，描述即契约的一部分。
- 引擎错误透传不变：无效正则（引擎码 17）经既有错误映射归 `TOOL_FAILED` 并保留引擎原文，
  本次补测试钉住。

### 范围与非目标

- 范围：`mcp/src/tools/search.ts` / `rows.ts` 的描述与空条件判定（`rows` 复用 `search`
  的判定函数收口空 filter）；spec delta；测试。
- 非目标（out of scope）：
  - 新增独立查询工具或改工具名、入参形状（`mode` 仍仅 `count`）。
  - 改引擎过滤语义或 crates 代码。
  - 标记相关工具与 `markedOnly` 的标记来源（本代 MCP 无标记来源，`markedOnly` 仅原样透传，
    单独提交时命中数为 0；待标记暴露 change 另行处理）。
  - 契约版本递增（无不兼容变更：空条件判定为放宽，描述变化非 breaking）。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `mcp/log-access`：「子串计数查询」需求撤销，替换为「条件计数查询」——计数条件从子串
  语义扩展为引擎过滤 JSON 全量镜像（正则模式、列条件、多条件相交），空条件判定口径修正；
  「分页读行」需求修订——空 filter 以参数错误拒绝（与条件计数查询口径一致），其余分页
  契约不变。

## Impact

- **代码**：`mcp/src/tools/search.ts`（`isEmptyCondition` 修正 + 描述改写）、
  `mcp/src/tools/rows.ts`（空 filter 拒绝复用同一判定函数 + 描述改写）。不改
  `docs/manager.ts`、绑定层与引擎。
- **spec**：`openspec/specs/mcp/log-access/` 随归档更新（唯一入口为本 change 的 delta）。
- **测试**：`mcp/test/` 补空条件判定单测（数组列、`markedOnly`、真空条件，search 与 rows
  双工具口径）与 dll 门控 e2e（正则计数、列条件相交计数、无效正则错误透传）；既有用例
  不受影响。
- **依赖**：不新增。
- **兼容性**：对外行为只有放宽（数组列条件从误拒变为接受），无持久化格式变化。
