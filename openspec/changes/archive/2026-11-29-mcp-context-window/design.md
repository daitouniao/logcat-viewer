# Design

## Context

- 引擎侧零改动：`logcore_query_page(handle, start, count)` 起点任意（1 基，`query.rs` / `binding.ts` 已接通），窗口读取只需要服务端做区间换算与（必要时）分批拼接。
- 服务端现状：工具在 `mcp/src/tools/` 下各自成文件（`info` / `list` / `rows` / `search`），行记录经 `DocumentManager.presentRow` 展开列视图、超长文本经 `truncateRow` 截断并显式标记（`MAX_TEXT_CHARS = 2000`）；页大小上限 `MAX_PAGE_ROWS = 2000`；`doc` 缺省驻留文档 + 不匹配报 `TOOL_DOC_NOT_FOUND` 是 `rows` / `search` 已有模式。
- 合并稿（`openspec/notes/archive/2026-11-28-MCP-FUNCTIONALITY.md` §5.1）已为该工具预留 `context` 之名与「按行窗口、N 有上限」的语义口径。

## Goals / Non-Goals

- Goals：`context` 工具一次调用返回锚点行前后原文窗口；契约面（信封、错误码、只读、降级）与既有数据工具完全同构；引擎与 FFI 零改动。
- Non-Goals：同 tag/pid/tid 邻近限定过滤、时间窗锚点、filter 自动多锚点（proposal 非目标）；不改 `rows` 既有行为。

## Decisions

### D1 工具名与参数形状

- **命名 `context`**，入参 `doc?` / `anchor`（必填，1 基正整数）/ `before?` / `after?`（非负整数，缺省 50，单侧上限沿用 `MAX_PAGE_ROWS = 2000`）。
- 理由：合并稿草案 A 已定名，客户端提示词成本低；`before`/`after` 显式分离比「单个 N」表达力强（崩溃场景常要「前 5 行、后 200 行」），且对称缺省覆盖大多数用法。缺省 50 与崩溃堆栈常见长度匹配，也不至于一次挤爆对话上下文（`rows` 缺省 500 是「批量读」语境，`context` 是「围绕锚点」语境，取小值）。
- 备选：复用 `rows` 加 `context: N` 参数——被否：`rows` 已同时承担全量分页与 filter 命中分页两种语义，再叠第三种会让该工具的参数组合矩阵失控；独立工具与引擎调用路径也更直白。

### D2 spec 落位：MODIFY `mcp/log-access`，不新建 capability

- 理由：`log-access` 的 Purpose 已声明覆盖「数据访问的对外契约」，窗口读取是同一契约下的又一种读取形状；新建 `context-window` capability 会造成同一契约面拆两处、后续只读边界 / 降级等共用需求无处挂靠。
- 备选：新 capability——否，近重复命名，违反项目「cohesive boundary」的 capability 划分口径。

### D3 窗口计算与分批读取

- `start = max(1, anchor − before)`，`end = min(rowCount, anchor + after)`；边界收缩在服务端换算层完成，收缩是正常结果不是错误（spec 已冻结）。
- `anchor < 1 || anchor > rowCount` → `TOOL_FAILED` 参数错误（与 `rows` 的 `start = 0` 同一错误通道与文案风格）；`before`/`after` 传 0 合法（该侧不取行），超 `MAX_PAGE_ROWS` 拒绝。
- 窗口区间可达 `before + after + 1 ≤ 4001` 行，超过引擎单次调用的服务端页上限：**按区间分批调用 `page`（每批 ≤ 2000 行）顺序拼接**，对调用方仍是一次工具调用、一份行序列。理由：引擎 `page` 的 count 参数服务端侧已约定上限，不为 context 特例放宽；分批只是服务端内部循环，无额外引擎语义。
- 备选：把「前后合计 ≤ 2000」写进契约——否：无谓收紧行为面，让大后窗场景（崩溃堆栈）被迫多次调用。
- 备选：一次大 `count` 直调引擎、赌引擎无上限——否：服务端页上限是既有约定（design D7 沿袭），擅自突破会让上限口径失去单一事实源。

### D4 输出形状

- `{ rows, anchor, windowStart, windowEnd, returned, elapsedMs }`：`rows` 为行记录序列（形状 / 截断标记与 `rows` 工具一致），`windowStart`/`windowEnd` 为实际返回的窗口起止行号（收缩后的真值，调用方无需自己 clamp），`anchor` 回显便于客户端核对。
- 理由：与 `rowsOutputSchema` 风格同构（行序列 + 概况字段），`windowStart`/`windowEnd` 让「边界收缩」可观察，替代让客户端从行号推断。

### D5 工具注册与描述

- 在服务端工具清单注册 `context`，描述用英文（D3 已有先例：固定英文 JSON 契约），明写：anchor 必须 ≥1 且 ≤ 总行数；`before`/`after` 缺省 50、上限 2000、传 0 为该侧不取行、负数拒绝；边界自动收缩；行文本截断行为与 `rows` 一致。
- **既有工具描述互链**：在 `rows` 工具描述末尾补一句「To read the surrounding lines of a specific hit, prefer the "context" tool」。理由：工具描述是 AI 客户端的唯一提示来源，不互链则 AI 仍按旧习惯用 `rows` 翻页取上下文，新工具的实际命中率取决于这句话。`search` 描述已有「use "rows" to read matching lines」句式，顺势在 `rows` 侧补 `context` 即可，不叠加。
- `mcp/README.md` 工具清单同步一行。

### D6 契约版本不递增

- 新增工具属向后兼容的加法变更：既有客户端的工具列举、既有工具调用与结果形状均不受影响，按 `mcp/server-shell` spec「契约发生不向后兼容的变更时递增」的条文，自述工具的契约版本标识**不递增**。递增留给将来破坏结果形状、删除工具或改错误码语义的变更。

## Risks / Trade-offs

- [窗口合计超引擎单次上限] → D3 分批循环，每批 ≤ 页上限，批间无状态。
- [锚点行号在源文件外部变化后漂移] → 沿用 `log-access` 既有「源文件变化后重建文档」语义，锚点按重建后的行号解释，不做额外快照；工具描述明示行号口径与 `rows` 一致。
- [AI 把 `rows` 的负数尾部语义误用于 `anchor`] → 入参 schema 收紧为正整数 + 工具描述明写，传 0 / 负数直接参数错误，不做静默换算。
- [大窗口挤占对话上下文] → 单侧上限 2000 兜底；缺省 50 足够小；是否再收由实际使用观察，不预先特判。

## Migration Plan

纯新增工具，无数据 / 契约迁移；回滚 = 移除工具注册与用例，spec delta 随归档合入后如需回退再立反向 change。

## Open Questions

（无——缺省 50、上限沿用 `MAX_PAGE_ROWS` 均为实现取舍，不阻塞。）
