# Design

## Context

见 `proposal.md` 的 Why。现状事实：

- `crates/core/src/page.rs` 已有 `page_rows_for` / `read_page_bytes`：按结果集序号映射文档行号、装配列值、按编码批量回读原文、编码为既有页布局；`ResultSet::identity` 可把「结果集序号 = 文档行号」。
- `crates/core/src/source.rs` 的 `page(start, count)` 做状态门禁与参数校验，单页上限为 `MAX_PAGE_ROWS = 4096`。
- `crates/cabi/src/lib.rs` 的 `logcore_page` 返回 core 分配的连续缓冲，宿主用 `logcore_free_page` 释放；`logcore_abi_info` 已返回能力标识集合。
- `mcp/src/docs/manager.ts` 的 `window` 以 `MAX_PAGE_ROWS = 2000` 分批调用 `page` 后拼接；`mcp` 的 `context` 契约（入参、出参、单侧上限、错误码）已在 `mcp/log-access` 固定，本次不改。
- `binding.ts` 对核心符号多数硬绑，对 `logcore_startup_maintain` / `logcore_abi_info` 使用可选绑定。
- MCP 的引擎调用经 `engine.ts` 的 op 通道分发到 `engine-worker.ts`；能力查询本身也是一个 worker op（`encodingOverrideCapability` 即此模式）。

## Goals / Non-Goals

**Goals:**

- 一次引擎调用返回裁剪后的上下文窗口，省去宿主多次取页与拼接。
- 行内容、崩溃摘要、标记状态、编码归一与分页读取逐字节一致。
- MCP 在旧引擎上保持现有行为，不做强制升级。

**Non-Goals:**

- 不识别崩溃块边界，不自动扩展整段堆栈；只按锚点与前后行数取窗口。
- 不改 `context` 工具的对外契约与描述。
- 不改页布局版本、分页入口与单页上限。

## Decisions

### D1 原语做成通用锚点窗口，而不是崩溃专用

输入为锚点序号 + 前窗 + 后窗，宿主可传任意行号；崩溃上下文只是其中一个用法。

理由：MCP `context` 本身就是通用锚点工具；做成崩溃专用会迫使调用方先判断锚点是否崩溃，并把崩溃块边界规则复制进原语。通用窗口能直接复用现有页行装配，且未来 UI 的「看某行上下文」同样可用。

替代方案：仅接受崩溃头行、返回崩溃块 + 前后 N 行。需要额外的崩溃表查询与块边界定义，收益不覆盖通用场景，不采用。

### D2 ABI 形态镜像 `logcore_page`

新增导出 `logcore_context(handle, anchor, before, after, out_ptr, out_len)`，返回与分页读取相同的页布局缓冲，宿主仍用 `logcore_free_page` 释放。锚点与前后窗使用 0 基文档行号，与 `logcore_page` 的 `start` 口径一致；MCP 在调用前把 1 基锚点减一。

理由：复用同一布局解码与释放约定，宿主无需新增解码器；0 基与既有 ABI 一致，避免同一层混用两套行号基准。

### D3 窗口裁剪与参数边界

- `start = max(0, anchor - before)`，`end = min(row_count - 1, anchor + after)`。
- `anchor < 0`、`before < 0`、`after < 0` → `INVALID_ARG`，`field` 分别为 `anchor` / `before` / `after`。
- `before` 或 `after` 超过 `MAX_PAGE_ROWS`（4096）→ `INVALID_ARG`，指明对应字段。
- 窗口总行数 `end - start + 1` 超过 `MAX_PAGE_ROWS` → `INVALID_ARG`，`field` 取 `count`；`count` 为「窗口总行数」的合成字段，不是入参，调用方据此按「窗口过大」处理。
- `anchor >= row_count` → 返回空窗口（合法），与分页「起始越界返回空页」一致。
- 计算顺序：先判 `anchor >= row_count` 并返回空窗口，再计算 `anchor ± before/after`，避免加法溢出。
- 空窗口仍编码为 0 行页，页起始字段按既有 `encode_page` 口径写 0；调用方以宿主侧的窗口起止为准。

分层口径：core 原语按 0 基序号，`anchor >= row_count` 返回空窗口；MCP 的 `context` 工具按 1 基锚点并在工具层先拒绝 `anchor > N`，因此不会把越界锚点转成空窗口。next 等直连 ABI 的宿主按 core 的空窗口口径处理。

理由：单侧上限沿用分页上限，调用方已有认知；总行数上限取 `MAX_PAGE_ROWS`，使单次缓冲规模与一页同量级，不引入新的内存风险。MCP 当前单侧 2000、总窗口最多 4001，稳定落在上限内，可保证一次调用。

### D4 复用页行装配与文本批量读

窗口读取内部构造 `ResultSet::identity(row_count)`，按 `start` 作为序号起点调用既有页行装配与文本批量读，最后编码为页布局。窗口内崩溃摘要、标记状态、GBK 归一因此与分页读取共用同一实现。

理由：R19 的价值是减少往返，不是新建一套行记录语义；复用可让一致性由既有测试自然覆盖。

### D5 状态与错误口径与分页一致

沿用分页的错误通道与关闭/作废判定，但额外限定仅 `Loaded` 可读：采集三态（`Running` / `Stopping` / `Stopped`）返回非法状态，不复用分页的采集态分支。源文件读取失败、区间越界、布局编码失败沿用既有错误通道，整次请求失败且不返回部分窗口，句柄状态不变。

### D6 MCP 以可选符号接入并保留兜底

- `binding.ts` 把 `logcore_context` 作为可选符号绑定；`logcore_abi_info` 能力集新增 `contextWindow`。
- 门控以能力标识为准：`contextWindow` 为 `supported` 时一次调用原语；`unsupported` / `unknown`（含符号缺失、自省不可用）回退现有 `page` 分批拼接。符号绑定是调用前提。两条路径返回相同的行序列与窗口起止值。
- 原语调用与能力查询经 worker op 通道承载；`engine.ts` / `engine-worker.ts` 及测试 fake 同步更新。
- 工具层不做改动；`context` 的入参 schema、默认值、单侧上限、错误码与描述保持不变。

理由：MCP 对旧引擎仍可用；能力探测避免「符号缺失导致整体不可用」。ABI 兼容版本不递增，新增导出属加法变更。

### D7 不 bump 页布局版本

复用既有布局，行字段与顺序不变；新增的是读取入口而非布局。宿主现有的页解码逻辑可直接处理窗口缓冲。

## Risks / Trade-offs

- [窗口缓冲比单页略大] → 总行数上限与单页上限相同（4096 行），不放大单次缓冲上界；MCP 当前窗口最多 4001 行。
- [窗口语义与分页语义漂移] → 复用同一装配与编码路径，并补「窗口行与分页同行逐字节一致」用例。
- [旧引擎无该符号] → 可选绑定 + 能力标识，`manager` 自动回退分批路径，工具行为不变。
- [锚点行号基准混用] → ABI 明确 0 基，MCP 在唯一调用点做 1 基转换，并用 e2e 用例锁定窗口起止。

## Migration Plan

1. 引擎先发：新增导出与 `contextWindow` 能力标识。
2. MCP 后发：可选符号存在时走一次调用，否则保持分批；无需配置开关。
3. 回滚：回退 MCP 即回到分批路径；引擎导出保留不影响旧宿主。

## Open Questions

无。
