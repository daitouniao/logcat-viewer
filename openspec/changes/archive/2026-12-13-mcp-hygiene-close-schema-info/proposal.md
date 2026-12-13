# Proposal

## Why

12-07 盘点确认的 MCP 侧三项卫生缺口至今仍未落地（已核实）：长会话无法主动释放驻留文档（manager 有 `closeAndFree` 通道、引擎句柄释放原语在位，缺对外工具面）；rows/context 运行时对超长行下发 `truncated`/`originalLength`（`truncateRow`）但出参 schema 均未声明，客户端拿到的声明面与实际行为不符；`info` 自述缺引擎运行时信息与缓存目录占用，排障时无法确认引擎库版本/路径与缓存磁盘开销。三项均为向后兼容的宿主侧增量，core 零改动，打包一个 change 收口。

## What Changes

- **MCP 新增 `close` 工具**：关闭当前驻留文档并经既有 `closeAndFree` 绑定释放引擎句柄，服务端与引擎加载态不受影响；无驻留文档时幂等成功（结果表明无关闭对象），不报错；关闭后对文档的后续访问走既有「无文档」错误通道。
- **MCP 截断字段声明补齐**：`rowSchema`（passthrough）显式声明 `truncated`（截断行在位）与 `originalLength`（仅截断行携带），`contextRowSchema` 经派生自动获得；运行时行为（`truncateRow`）与描述文案零变化，纯声明面修正——工具列举给出的出参 schema 与实际返回一致。
- **MCP `info` 自述扩展**：结果新增引擎运行时信息（ABI 版本、引擎版本、引擎库路径解析结果与当前加载状态，来自既有 `abiInfo` 绑定与 dll 发现链）与缓存目录占用（路径与字节数，按缓存落位规范定位）；`info` 保持只读自述性质，MUST NOT 因调用触发引擎 dll 加载。
- **契约版本同步**：新增工具属对外契约扩展，契约版本按语义化版本 minor 递增（`0.4.0` → `0.5.0`；规范仅强制不兼容变更递增，minor 递增使客户端可感知新增工具面）；`list` 工具清单新增 `close`，相关工具描述与描述断言测试同步更新。

## Capabilities

### Modified Capabilities

- `mcp/log-access`：新增「主动关闭驻留文档」（close 工具语义与幂等空态）与「超长行截断的出参声明」（rows/context 行记录的 truncated/originalLength 声明面与运行时一致）两条需求；既有打开/读行/导出语义不变。
- `mcp/server-shell`：「自述工具与契约版本标识」扩展——info 结果增加引擎运行时与缓存目录占用自述，且自述调用不得触发引擎加载；契约版本规则不变。

## Impact

- 代码：`mcp/src`（manager 关闭编排方法、close 工具定义与注册、rows/context schema 声明、info 工具扩展、契约版本常量）；`mcp/test`（close 单测/e2e、schema 声明断言、info 扩展断言、工具清单数、契约版本断言）。core 零改动。
- 对外描述面核查（防漂移）：`close` 工具标题与描述、`rows`/`context` 描述中截断表述与声明面一致性、`info` 描述补自述范围、README 与工具说明涉及工具清单与 info 字段的表述；对应描述断言测试同步更新。
- 部署：`mcp/` 改动按仓库部署约定执行（备份 → 同步 dist → 冒烟含工具清单数与关键描述断言）。

## Out of Scope

- 引擎改动：`abiInfo` 的 JSON 形状（abiVersion/engineVersion/capabilities）保持原样，不新增独立「页布局版本」字段——abiVersion 即布局版本标识。
- close 工具之外的生命周期扩展（多文档会话、自动闲置回收）。
- 截断阈值可配置化：保持既有服务端写死的截断上限口径。
- 缓存目录的清理动作：info 只报告占用，清理仍由启动维护承担。
- 引擎 close 的标记落盘结果透出：引擎 close 内 flush 为 best-effort 且不返回结果，宿主以描述披露口径兜底；引擎侧补 flush 结果属 core 改动，挂账后续 change。
