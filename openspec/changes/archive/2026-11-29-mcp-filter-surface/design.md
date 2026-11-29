# Design: MCP 查询条件如实暴露

## 现状事实（2026-11-29 核对代码）

- **透传已是全量**：`mcp/src/tools/search.ts` 的 `query` 与 `rows.ts` 的 `filter` 均为
  `z.record(z.unknown())` 原样透传，经 `docs/manager.ts` 的 `openQuery` → 引擎
  `logcore_open_query`。引擎 `crates/core/src/filter.rs` 的 `FilterExpr` 支持
  `levels` / `pids` / `tids` / `minutes` / `tags` / `msg` / `markedOnly`，`msg` 支持
  `mode:"substring"|"regex"`、`op:"and"|"or"`、`case`、`exclude`。
- **缺口一（描述不完备）**：`search` 描述首句 "Count log rows matching a **substring**
  filter"，正文虽提及 tags/pids/tids 形状，但正则模式、数组列（`levels`/`minutes`）与
  `markedOnly` 未提及；`rows` 描述只回指 "same column-keyed shape as search"。MCP 客户端
  （LLM）能力发现完全依赖描述——描述不提 = 能力等于不存在。
- **缺口二（spec）**：`mcp/log-access` 需求「子串计数查询」只承诺子串 + 多值 + 组合 +
  排除 + 大小写，未提正则与列条件。
- **缺口三（空条件判定 bug）**：`isEmptyCondition` 遍历 `Object.values(query)`，对「列值
  本身是数组」的列（`levels`、`minutes`）取 `column.values` 得 `undefined` → 判空 →
  `{"levels":[3]}` 被误拒。引擎接受该条件，属误伤。

## 决策

### D1 空条件判定口径：`markedOnly` 算有效条件

- **原因**：`markedOnly:true` 单独提交时引擎按标记快照过滤——已核实引擎自身归一化空判定
  （`crates/core/src/filter.rs` `normalized_is_empty` 附近，215–221 行）把
  `marked_only == Some(true)` 算作**非空条件**，扫描走 `marked_snapshot`（611–612 行）；
  本代 MCP 无标记来源 → 命中 0。空条件规则的存在意义是防止「计数退化成全量」；
  `markedOnly` 单传结果必为 0，无退化风险。
- **方案**：
  - a) 算有效条件，放行（镜像引擎语义）——判定规则与引擎「无有效条件返回恒等视图」
    口径对齐；
  - b) 不算，单独提交判空拒绝——保守，但与「原样透传不做形状改写」的既有承诺矛盾，
    且标记暴露 change 落地后还得改回来。
- **偏向（已采纳）**：a。判定白名单与引擎判空谓词逐键一致：有效 = 任一数组列
  （`levels`/`minutes`）元素非空 ∨ 任一对象列（`pids`/`tids`/`tags`/`msg`）`values`
  非空 ∨ `markedOnly === true`。标记暴露 change 落地时若需收紧，修订该规则即可。

### D2 spec 需求改名方式：REMOVED + ADDED

- **原因**：需求名「子串计数查询」本身就是错误承诺，保留旧名改内容会留下名实不符的需求。
- **方案**：
  - a) REMOVED 旧需求 + ADDED「条件计数查询」；
  - b) MODIFIED 保留旧名。
- **偏向**：a。OpenSpec delta 语义下改名走 REMOVED+ADDED，归档时主 spec 中旧需求整块
  替换；仓库已有 REMOVED 先例（remove-mcp-proxy、rust-core-msg-regex）。

### D3 工具描述详略：写全条件形状

- **原因**：描述是 MCP 客户端唯一的能力发现渠道；只补一句 "regex supported" 不足，
  客户端仍不知道列键名与 `op`/`exclude`/`case` 键位。
- **方案**：
  - a) 描述写全：列键名、`msg.mode` 双模式、各开关键位、空条件拒绝口径、
    `markedOnly` 现状说明；
  - b) 描述只补正则一句，细节让客户端试错。
- **偏向**：a。描述变长是可接受的代价；语义仲裁仍以 `crates/core/src/filter.rs` 为准
  （描述不复制引擎边界数值，如 16 值 / 2000 字符上限，避免双源漂移——超限错误由引擎
  拒绝并透传）。
- `rows` 描述同步：把 "same column-keyed shape as search" 保留，补正则模式提及即可，
  不在 `rows` 重复完整形状（单一事实源）。

### D4 `rows` 空 filter 收口：与 `search` 口径统一拒绝

- **原因**：`rows` 的 `filter` 无空条件判定——空对象 `{}` 传引擎 → 恒等视图 → 全量行
  分页 + `hitCount`=总行数，等效于未携带 filter。与 `search` 的空条件拒绝口径不一致，
  LLM 客户端易误用（以为在筛，实际在全量翻页）。
- **方案**：
  - a) `rows` 复用同一判定函数拒绝空 filter（`TOOL_FAILED`），spec「分页读行」需求同步
    修订；
  - b) 维持现状，仅描述里写明「空 filter 等效全量」；
  - c) Node 层把空 filter 静默规范化为未携带。
- **偏向（已采纳，2026-11-29 用户拍板）**：a——两工具一个判定函数，行为可预期；
  c 违背「显式拒绝优于静默改写」的既有口径；b 留下语义陷阱。
- **实施批注（2026-11-29）**：错误消息不逐字复用 `search` 文案（其中指代 "search"/"list"
  在 rows 语境下误导），改为同一模板按工具语境产出——谓词判定同一函数，消息指代各自
  工具名与替代动作（rows 为「省略 filter 即全量分页」）。

### D5 `rows` 校验顺序：参数错误优先，与 `search` 对齐

- **原因**：`search` 现状为参数错误优先（先判空条件再查 doc），`rows` 现状为 doc 优先。
  加入空 filter 拒绝后，「无文档 + 空 filter」并存时两顺序返回不同错误
  （`TOOL_DOC_NOT_FOUND` vs `TOOL_FAILED`）。
- **方案**：a) rows 参数校验（空 filter、`start=0`）提前到 doc 校验之前，与 search 对齐；
  b) rows 维持 doc 优先。
- **偏向（已采纳，2026-11-29 用户拍板）**：a——两工具行为模型一致；spec 不约束顺序，
  影响面仅为错误返回优先级。

## 影响面与边界

- **不改**：`docs/manager.ts`（透传路径零改动）、绑定层、engine-worker、错误映射
  （无效正则已归 `TOOL_FAILED` + 引擎原文保留，补测试钉住即可）。
- **判定函数位置**：`isEmptyCondition` 从 `search.ts` 提为共享（导出供 `rows.ts` 复用；
  仍在 `tools/` 层，不下沉 manager）。
- **契约版本**：不递增。行为变化为放宽（误拒 → 接受）+ 收口（rows 空 filter 从「等效
  全量」变为显式拒绝）——收口面无既有合法用法被破坏（空 filter 无合理用例），描述变化
  非 breaking。
- **测试口径**：`isEmptyCondition` 为纯契约单测（无 dll 必跑）；正则 / 列条件 / 多条件
  相交 / 无效正则为 dll 门控 e2e（`log access e2e` 系列），dll 缺失时 skip 计数。
- **风险**：描述改长后截断风险——MCP 工具描述无硬性长度上限，现有 `rows` 描述已数行，
  按同量级写法无风险。
