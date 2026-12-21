# Design

## Context

见 `proposal.md` 的「Why」。需要落地的事实如下（均已核对代码）：

- 过滤条件的形状由 `mcp/src/tools/search.ts` 的 `logFilterSchema`（`z.record(z.string(), z.unknown())`）承载；`marks.filter` 与 `export.filter` 复用它，而 `rows.filter` 与 `summarize.filter` 各自复制了一份等价的 `z.record(...)`。空条件判定集中在 `mcp/src/tools/filter-condition.ts`。
- 引擎 `FilterExpr` 带 `deny_unknown_fields`：反序列化失败（列名拼错、嵌套键拼错、`values` 非数组、`timeRange` 传字符串、`markedOnly` 传非布尔）统一落到 `CoreError::invalid_arg("filter")`；MCP 侧只做错误码映射，描述不含形状线索。`{"timeRange":"..."}` 与 `{"markedOnly":1}` 更会被判为「不含有效条件」，报成空条件被拒。
- `marks` 的写入路径在 `mcp/src/docs/manager.ts`：`marksWrite`（单行，只返回 `markedCount`，`written` 由工具层硬编码 `1`）、`marksWriteRange`（区间，循环计数）、`marksWriteByFilter`（按条件，循环计数）。
- 引擎已有 `logcore_mark_count` 与 `logcore_mark_bits`，无需新增 ABI。
- 契约版本常量在 `mcp/src/contract.ts`，当前 `0.9.0`；`info` 自述断言散见 `contract.test.ts` / `server.test.ts` / `engine-parity.test.ts` / `e2e.test.ts`。

## Goals / Non-Goals

**Goals:**

- 形状/列名错误在宿主侧被明确拒绝，文案自带列名、期望形状与一条可复制的正确示例。
- `marks` 的 `written` 在单行、区间、按条件三条路径上同口径，且与「幂等成功、标记总数不变」自洽。
- 描述面（工具描述、字段注释、`mcp/README.md`）与行为同批对齐，并用描述断言测试固化。
- 契约版本按壳层口径递增，调用方可据版本分支。

**Non-Goals:**

- 不在宿主重复实现引擎的取值级校验与嵌套键校验（越界、非法正则、`values` 元素类型、嵌套键拼写等仍交引擎，错误描述保留引擎原因）。
- 不新增/改动引擎 ABI，不改 `logcore` 侧任何行为。
- 不改变导出「空条件即全量」的口径；不改变标记的持久化时机与失败表现。

## Decisions

### D1 形状与列名校验放在共享判定模块，不在 zod schema 里做

在 `mcp/src/tools/filter-condition.ts` 增加两个共享函数：容器形状校验与顶层列名校验。五个入口在「空条件判定」之后、调用 manager/引擎之前调用；同时把 `rows` / `summarize` 各自的 `z.record(...)` 副本改为复用 `search.ts` 的 `logFilterSchema`，让「条件形状」只有一处定义。

- 不放 zod schema 的理由：zod 的报错文案由框架生成，无法携带「正确示例」与中文说明；且 `export` 允许省略条件（`undefined`），在 schema 层做必填化会误伤。
- 不在 `manager.ts` 做的理由：形状/列名属参数面错误，应在触碰引擎前拒绝；放在共享工具模块可让五个入口天然一致，避免逐处复制。
- 顺带统一 schema 的理由：副本已存在漂移风险，本次既要加共享校验，留着副本会让「共享」名不副实。

### D2 校验边界：容器与顶层列名归宿主，取值与嵌套键归引擎

宿主只判两件事：**容器形态**（对象列是否为对象、数组列是否为数组、`timeRange` 是否为对象、`markedOnly` 是否为布尔）与**顶层键是否属已知集合**。`values` 元素类型/取值域、`values` 拼写、`match` / `exclude` 等嵌套键是否正确，全部继续交引擎。

理由：宿主与引擎两套取值校验必然漂移；取值级与嵌套键诊断本来就是引擎的强项，保留引擎原因即满足既有规范。顶层的 `timeRange` / `markedOnly` 则必须归宿主——它们的形状错误当前会被误报成「空条件被拒绝」，引擎侧根本到不了形状诊断。

### D3 报错文案与示例映射

固定列序（与有效性判定白名单同序）取首个不合规项，报一条 `TOOL_FAILED`：

```
filter "pids" must be an object such as {"values":[123]} (the "pids" column is not a bare array); see the "search" tool description for the full filter shape
filter "levels" must be an array such as [3]; ...
filter "timeRange" must be an object such as {"from":"12-21 10:00:00"}; ...
filter "markedOnly" must be a boolean (true or false)
filter "pid" is not a known filter column; valid columns are pids, tids, tags, ... (check the spelling)
```

示例按列类型分叉：数值列用 `123`、字符串列用 `"example"`、数组列用 `[3]`、`timeRange` 用 `{"from":"..."}`。

理由：固定列序让同一输入得到稳定文案（便于断言），单条错误避免文案冗长；示例可直接复制，是模型客户端自我纠正的关键；未知列名必须回列名清单，否则拼写错误仍无从纠正。

### D4 `written` 用动作前后 `markCount` 差值，三条路径同一处收口

- 单行：`manager.marksWrite` 从「只返回 `markedCount`」改为同时返回 `written`（写入前读一次 `mark_count`，写后取实时值做差；`clearMarks` 分支不产生 `written`），工具层不再硬编码 `1`。
- 区间与按条件：在既有「写后读 `mark_count`」旁增一次写前读取，`written = |after − before|`。
- 为什么不用 `mark_bits` 逐行比对：单行/区间可行，但按条件命中的行号离散，逐行读要 N 次引擎调用；差值法与「实际发生状态变化的行数」等价（mark 与 unmark 各自单调），一次额外调用即可。
- 为什么保留错误路径的循环计数：写入中途失败时集合可能已部分变更，错误文案里的「已写入 N 行」保持处理行数口径（用于提示重试边界），不改为差值——避免同一数字在成功/失败两条路径语义漂移。
- 前置条件：`before` / `after` 都取引擎实时值（与既有 `markedCount` 同通道），不用 resident 缓存。

### D5 契约版本 0.9.0 → 0.10.0

`written` 语义属不兼容变更，按 `mcp/server-shell`「契约版本随不兼容变更递增」的口径递增 minor；同步 `contract.ts` 的版本注释与常量，以及四处 `info` 自述断言（`contract.test.ts`、`server.test.ts`、`engine-parity.test.ts`、`e2e.test.ts`）。

- 备选：维持 `0.9.0` 并在描述里说明——放弃，违反壳层规范且调用方无从区分语义代次。

### D6 描述面与冒烟脚本

- `marks` 工具描述与 `written` 字段注释：改为「本次实际发生状态变化的行数；重复标记已标记行、重复取消未标记行为 0；清空与导航不带该值」。
- `search` / `rows` / `summarize` / `export` 的条件描述各补一句「对象列需为 `{"values":[...]}` 对象形态，未知列名会被拒绝」，与新增校验一致。
- `mcp/README.md` 新增「`marks` 写入返回值语义」小节（含契约版本标注），因为这是对调用方可见的 BREAKING 语义，README 是 tools/list 之外唯一的对外说明面。
- 断言固化：`tool-description-sync.test.ts`、`tool-schema-surface.test.ts` 增补对新文案的断言。
- 部署冒烟落进 `mcp/dev/smoke-deploy.mjs`（既有脚本已断言工具清单与关键描述）：新增形状错误文案、未知列名文案与「重复标记 `written:0` 且 `markedCount` 不变」三项断言，保证冒烟可复跑。

## Risks / Trade-offs

- [依赖 `written` 判断「本次是否真的写入」的既有客户端会看到 0] → 属有意的语义修正；契约版本递增 + 工具描述 + README 三处同步，调用方可用版本分支。
- [宿主拒绝未知列名可能误伤引擎将来新增的列] → 列名清单与 `FilterExpr` 字段一一对应，且列名本身是契约的一部分；引擎加列时须同批改宿主清单，已在 tasks 中作为核对项。
- [多一次 `mark_count` 调用使写入多一个往返] → 相对写入本身可忽略；读路径不变。
- [形状校验过严可能误拒引擎本可接受的写法] → 只校验容器形态与顶层键，嵌套内容一律放行；`{"pids":{"values":[123]}}`、`{"levels":[3]}` 等合法写法有专门用例保证不被拒。
- [文案随列类型分叉，描述断言易漏] → 用例覆盖数值列、字符串列、`timeRange`、`markedOnly`、未知列各一条，并对「数组列传对象」的反向提示单独断言。
- [`openspec validate --strict` 对 MODIFIED「标记写入」报超长需求警告] → 文本继承自主规范，产物规则不允许为过长度拆分 MODIFIED；保留警告，另可立「拆分长需求」卫生 change 清账。
