# Design

## Context

MCP 服务端经 koffi 绑定引擎 FFI（`mcp/src/logcore/binding.ts`，25 个导出），工具面现有 `info / list / search / rows / context / export`。引擎侧标记写（`logcore_mark` / `logcore_unmark` / `logcore_clear_marks`）、标记导航（`logcore_next_mark` / `logcore_prev_mark`）与查询定位（`logcore_query_resolve`）已落地但未绑定；标记持久化由引擎侧标记写触发后台写入器承担（`crates/core/src/source.rs` 的 `marks_context` + `writer.notify()`），宿主零参与。see proposal.md 的 Why。

## Goals / Non-Goals

**Goals:**

- 补绑 6 个引擎导出，新增 `marks` 工具与 `search` 的 `resolve` 模式，工具面与引擎能力对齐。
- 错误映射、行号口径、文档引用缺省语义全部沿用既有工具模式，不引入新约定。

**Non-Goals:**

- 批量标记写入；引擎导出为单行口径，批量留待后续决策（见 proposal Out of Scope）。
- 标记变更对 `list` 元信息 `markedCount` 的实时化——该字段保持打开时快照语义，本 change 不动。

## Decisions

**D1：单工具 `marks` + `action` 参数，不拆多工具。**
`action` 取 `mark` / `unmark` / `clear` / `next` / `prev`。五个动作全部作用于同一文档的标记子面，输入形状高度重叠（`doc` + 少数行号参数），拆成五个工具会使工具清单膨胀而信息密度不增。项目现有模式支持两种形态：`rows` 用参数区分正向/反向取页（参数化形态），`export` 是单职责工具（拆分形态）。标记五动作是一族而非一个职责，取参数化形态。

**D2：`search` 增 `resolve` 模式，不建新工具。**
`search` 输入 schema 已有 `mode` 字段且注释标明「v0 仅支持 count 模式」——字段本身是为扩展预留的。定位与计数共享同一输入形状（`query` + `doc`）、同一条件校验与错误通道，仅输出形状不同（`row` + 概况 vs `count` + 概况）。建独立工具会复制整套条件校验与描述文案。

**D3：行号换算集中在工具层。**
引擎标记与定位接口均为 0 基 `u32/i64`，MCP 工具面统一 1 基。换算只在工具入口/出口做一次（`row - 1` 进引擎，`row + 1` 出引擎），binding 层保持引擎原值不换算——与 `rows` 对 `start` 的处理先例一致（负数语义在工具层归因）。

**D4：导航无结果以 `row: null` 表达，不用哨兵 -1。**
引擎与 cabi 用 `-1` 表达无结果，但 MCP 结果信封面向 LLM 调用方，`null` + 明确的字段语义比魔数更不易误读（`export` 先例：取消传播用显式状态而非错误码值表达）。spec 以「指示无导航结果的成功结果」冻结。

**D5：错误映射沿用 export 的受理守卫先例。**
引擎 `invalid_arg("row"/"anchor")` → `TOOL_FAILED`（描述回显参数与原因）；句柄不可恢复 → `TOOL_ENGINE_HANDLE_INVALID`；引擎缺失 → `TOOL_ENGINE_UNAVAILABLE`。不新增错误码。装载未完成的情形在 manager 编排下不会以引擎状态门禁形态出现：文档装载完成才驻留（`ensureFresh` 串行化重建），无驻留文档先于引擎触碰返回 `TOOL_DOC_NOT_FOUND`（spec 已按此冻结）；引擎侧 INVALID_STATE 若出现，沿用既有「状态错归句柄类」映射（error-map 钉死），仅作兜底。

**D6：binding 补绑签名要点。**
`logcore_mark/unmark/clear_marks` 为 `int32_t(SourceHandle*)`；`logcore_next_mark/prev_mark` 为 `int32_t(SourceHandle*, int64_t, _Out_ int64_t*)`；`logcore_query_resolve` 为 `int32_t(QueryHandle*, int64_t, _Out_ int64_t*)`。后三者 out 指针在句柄错误时也会被 cabi 置 `-1`（guard 先写缺省），binding 层仍按错误码优先、成功才读 out。注意 `next_mark`/`prev_mark` 是 SourceHandle 上的操作而非 QueryHandle——导航不需要过滤条件，与 `mark_count` 同一挂载点。

**D7：缺省锚点按接口方向归一，显式整数锚点一律透传。**
`resolve` 缺省锚点传引擎 0：引擎 clamp 语义下 `resolve(0)` 返回首个结果行。导航缺省锚点按方向取值——`next` 必须传引擎负值（如 -1），因为引擎 `next` 为严格排他 `> anchor`，传 0 会漏掉引擎 0 号行（MCP 1 基行 1）被标记的情形；引擎对负锚点定义为取首个，正是缺省语义的落点。`prev` 传引擎口径的文档总行数（1 基 N+1 换算），因引擎 `prev` 为严格排他 `< anchor`，传 0 会得到无结果而非末个标记行。显式整数锚点（含负数与越界）一律透传引擎，不因取值拒绝：next 负值→首个、prev 非正值→无结果、resolve 越界→首/末 clamp，即引擎语义就是对外语义（spec 已按此冻结）。

**D8：工具描述文案同步更新。**
`search` 描述中「Marks come from the companion mark file ... this server never writes marks」及「Check "markedCount" via "list" first, then page the marked rows with "rows"」的引导需改为：标记可经 `marks` 工具读写、当前标记数以 `marks` 结果为准。描述是 LLM 的工具选择依据，语义变更不同步会误导调用方。

**D9：锚点取值域透传、clear 无守卫、不暴露持久化状态（评审拍板）。**
整数锚点（含负数与越界）透传引擎语义，不做取值域校验（spec 已冻结）；`clear` 直接清空不加确认参数——工具调用本身即显式意图，与桌面 UI 同口径；结果不暴露持久化状态指示——notify 与落盘间有时序窗口，暴露 boolean 反而误导，且与 `list` 元信息 `markedCount` 快照口径一致。

**D10：结果字段清单给足上下文（评审拍板）。**
写入与导航动作的结果均含当前标记总数 `markedCount`；`search` resolve 模式结果含命中总数 `count`、定位行号 `row`（无定位时 `null`）与查询概况。理由：MCP 往返成本高于字段冗余，AI 调用方拿到总数才能直接决定后续翻页与导航策略；与 `rows` 附截断标记、`search` 附扫描概况的"给足"风格一致。

## Risks / Trade-offs

- [标记写入改变既有只读印象] → 规范层已在 `mcp/log-access` 显式移除「不提供标记写入通道」条款并改写 `markedOnly` 语义；`mcp/marks` 的引擎降级需求显式保留「不修改日志文件本身」边界，写入只及标记集。
- [标记持久化为异步尽力而为，落盘时序不可观测] → e2e 的「持久化后重开恢复」冒烟不得紧跟写入立即重开：测试需轮询重试或显式等待落盘窗口，避免时序竞争造成假失败；契约层不对落盘时机断言（spec 冻结为「持久化由引擎承担、失败不报错」）。
- [导航基于动态标记集，LLM 缓存旧标记位置] → 工具结果每次返回当前标记总数，导航结果与锚点均按当前集算；描述中提示导航基于当前标记集。
- [`markedCount` 元信息快照与实时标记数并存，两处口径不同] → 已在 proposal Out of Scope 声明；`marks` 工具结果字段命名区分（`markedCount` 当前值），避免与 `list` 元信息混淆。
- [e2e 依赖真实引擎 dll] → 与 mcp-export 先例一致：契约单测全量覆盖参数校验与映射，e2e 由 `LOGCAT_LOGCORE_DLL` 指向引擎时启用；运行期失败路径（引擎拒绝类）以单测映射断言兜底，如实记录覆盖口径。
