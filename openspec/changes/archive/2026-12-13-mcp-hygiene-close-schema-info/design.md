# Design

## Context

MCP 当前九工具（info/list/search/rows/context/export/marks/crashes/summarize），单驻留文档模型。三项卫生缺口的宿主面均已具备：`binding.closeAndFree(slot)` 为必选导出绑定（manager 换文档路径与会话收尾 `dispose()` 已在用）；`truncateRow`（tools/rows.ts）运行时对超长 text 加 `truncated`/`originalLength`，rows 与 context 均经其映射，但 `rowSchema`（passthrough）与 `contextRowSchema`（派生）未声明；`abiInfo` 绑定返回 `{abiVersion, engineVersion, capabilities}`，dll 发现链独立于引擎加载（`logcore-discovery` 测试面在位），缓存落位与容量上限由 `mcp/cache-maintenance` 规范覆盖。动机与范围见 proposal。

## Goals / Non-Goals

**Goals**：close 工具面、截断声明与运行时一致、info 补运行时自述；三项均向后兼容，core 零改动。

**Non-Goals**：不改引擎 abiInfo JSON 形状；不做多文档/自动回收生命周期；不做截断阈值配置；info 不承担缓存清理。

## Decisions

**D1 close 语义：幂等空态成功，入打开互斥队列串行，复用 closeAndFree。**
manager 新增关闭编排方法，**入既有 `openQueue` 互斥队列**（取证：`openInner` 装载完成后才置 `resident`，先建后切）——装载进行中调用 close 自然排队到装载完成后执行，无并发竞态，且不取消调用方刚请求的打开（spec 场景已定）。方法持锁清驻留引用（沿 dispose 的先清后关次序），经 `closeAndFree` 释放句柄；无驻留文档直接返回「无关闭对象」。工具结果用 `closed: boolean` 表明**宿主侧是否释放了驻留文档**（受理口径）：binding 层 close 失败被吞（既有注释口径「失败不阻断释放」），宿主拿不到引擎关闭真值，`closed` 不承诺引擎侧成功。引擎不卸载（懒加载语义不受影响）。**导出作业交互（E1 探针结论，代码取证非猜测）**：`QueryHandle` 持 `payload: Arc<Payload>` 等独立 Arc 克隆，源 close 的 `cleanup_resources` 只释放源自己的强引用与文件/临时目录资源（`crates/core/src/source.rs` cleanup_resources + query.rs QueryHandle 定义），作业数据存活照常完成——宿主不加守卫，spec 写「关闭不中断进行中导出作业」。**标记落盘披露（E3 甲）**：引擎 close 内 `marks_writer.stop_and_flush()` 同步落盘但返回值被丢弃，宿主拿不到 flush 真值——在 close 工具描述写明 best-effort 口径（可能丢失自上次成功落盘后的标记），引擎透出 flush 结果挂账（proposal Out of Scope）。替代方案（无文档报 TOOL_DOC_NOT_FOUND、装载中走 cancelAndFree 取消）均不取：前者把「本来没文档」变错误诱发重试，后者取消用户刚请求的打开且引入竞态窗口。

**D2 截断声明：rowSchema 显式声明两字段，运行时零变化。**
`rowSchema` 加 `truncated: z.boolean().optional()`（声明为可选，仅截断行在位）与 `originalLength: z.number().int().positive().optional()`；`contextRowSchema` 经 omit 派生自动获得。`.passthrough()` 保持——声明是为了让 `z.toJSONSchema` 的列举面与运行时一致，不收紧校验（避免历史客户端或引擎侧额外字段被拒）。行为、上限、描述文案均不动；断言路径走工具列举的 outputSchema JSON（含字段）+ 截断行返回形状（两字段在位）+ 未截断行（无 truncated 字段）。

**D3 info 自述：engine + cache 两个对象字段，全部宿主侧可得。**
- `engine`: `{ available, abiVersion, engineVersion, dllPath, loaded }`——`available:false` 表示引擎库解析失败或 abiInfo 自省不可用（此时 abiVersion/engineVersion/dllPath 降级为 null，不编造取值，与 cache 的 available 先例同构）；可用时 abiVersion/engineVersion 取既有 `abiInfo` 绑定结果（能力自省已缓存的值），`dllPath` 来自 dll 发现链的解析结果（纯路径计算，不加载引擎），`loaded` 取绑定实例的加载状态。
- `cache`: `{ path, bytes, available }`——路径按 `mcp/cache-maintenance` 的缓存落位规范解析；bytes 为只读目录遍历的字节和（规模受容量上限约束，遍历开销可接受）；不可访问时 `available:false` 且 bytes 置空。
- `info` 工具描述同步补自述范围（「reports engine runtime and cache directory usage」口径）。
替代方案（info 触发引擎加载以取真实版本）违背自述工具只读性质与懒加载语义，不取。

**D4 契约版本 minor 递增 0.4.0 → 0.5.0。**
`mcp/server-shell` 规范只强制「不向后兼容变更时递增」；本 change 三项均为加法（新工具、声明补齐、info 增字段），无破坏。仍递增 minor：契约版本的用途之一是客户端感知契约面变化，新增工具属可感知的外扩，不递增会让 0.4.0 覆盖两种工具面。沿既往 0.3→0.4 的 minor 口径。

**D5 测试与部署口径。**
单测：close 编排（有文档/无文档/关闭后再访问报既有错误/关闭后重开/打开排队/导出作业不被中断——导出用例等首个轮询事件再 close，对应 spec 的「已受理进行中」口径；close 与导出**受理**窗口的并发属既有暴露面，受理失败按既有无文档错误通道重试，不新增守卫）、截断声明三断言（列举 schema 含字段、截断行在位、未截断行缺省）、info 扩展（字段在位、未加载态、缓存不可用降级）；e2e：close 真链路（打开→close→rows 报错→重开）沿既有 e2e 启用口径。描述断言测试同步（close 标题/描述、info 描述新口径）；工具清单数断言从九更新为十。部署沿 §2.7：备份 → 同步 → 冒烟（工具清单 + 关键描述断言）。

## Risks / Trade-offs

- [close 与换文档路径并发竞争] → manager 单线程使用既有约定（binding 注释明示），close 沿 dispose 的先清引用后关句柄次序，编排方法内聚不新增并发面。
- [缓存遍历在大缓存目录下的耗时] → 容量上限规范已约束目录规模；遍历在 info 调用内同步执行，实测超预期时再议异步化（挂账不阻塞）。
- [声明补齐后客户端对 truncated 字段产生新依赖] → 字段本就在实际返回中，声明只是如实呈现；语义在描述文案中已存在，无行为变化。

## Migration Plan

实施在独立 worktree（`wt/mcp-hygiene-close-schema-info`），按 tasks 顺序：close 工具 → 截断声明 → info 自述 → 契约版本与描述面 → 测试收口 → 部署冒烟 → wt 合入。回滚：部署备份整目录还原；无数据迁移。

## Open Questions

无阻塞性未知。abiInfo 绑定值与 dll 发现链均为既有面，info 扩展无引擎依赖。
