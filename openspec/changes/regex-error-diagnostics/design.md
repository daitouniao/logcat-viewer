# Design

## Context

现状（事实以代码与探针实测为准，见 `openspec/notes/2026-12-17-regex-error-diagnostics-probe.md`）：

- **两条正则路径，引擎不同**。过滤路径在 `crates/core/src/filter.rs` 用 `regex_syntax::parse` 校验正则，失败时错误被整体丢弃，只回一个 `reason="syntax"`；原始搜索路径在 `crates/core/src/raw_search.rs` 用 `grep_regex::RegexMatcherBuilder`（ripgrep 内核，regex-automata 0.4.19）编译正则，失败时把 `e.to_string()` 整段塞进 `reason`。
- **现有 reason 语义不统一**。过滤路径 `reason` 是枚举（`syntax` / `too_long` / `too_many` / `too_size`），原始搜索路径 `reason` 是 caret 长文本。`crates/core/src/error.rs` 的 `param_keys` 表里 `REGEX_INVALID` 只登记 `["reason"]`。
- **附注键先例已有**。`REGEX_ERROR_INDEX_KEY = "index"`（`crates/core/src/error.rs`）说明「附注键不进 param_keys 表」的写法在本仓已有落地路径。
- **MCP 侧只有一个映射点**。`mcp/src/logcore/codes.ts` 的 `mapEngineError` 是同步调用链上的唯一错误映射点；`mcp/src/docs/manager.ts` 的 `engineCodeToToolError` 管异步事件通道，正则非法走不到。
- **契约版本** `mcp/src/contract.ts` 的 `CONTRACT_VERSION` 当前为 `0.7.0`。

proposal 已给出动机与范围（Why / What Changes），此处不重复。

## Goals / Non-Goals

**Goals:**

- 让正则非法错误在两条路径上给出**同构**的结构化诊断：语义原因 + 位置 + 可读诊断文本。
- 位置以**调用方提交的原文**为基准（字节 offset + line/col 双给），caret 指示符指向原文内出错字符。
- MCP 层把诊断渲染为**专用形态**，不再被通用失败文案包裹。
- 对旧宿主/旧引擎保持**可降级**：能力位缺失时退回通用文案而非报错。

**Non-Goals:**

- 不改变任何路径的**接受集**：哪条正则被接受仍以各路径现有引擎的判定为准（过滤路径 `regex_syntax`、搜索路径 `grep-regex`）。诊断重算只在引擎已拒绝之后发生。
- 不统一两条路径的方言（`(?-u:\W)` 在搜索路径被接受、在过滤路径被拒，这是既有行为，本次不动）。
- 不改 GUI（C# 侧无正则入口）。
- 不改子串档 `SUBSTR_INVALID` 的参数形状与「不携带文案」口径。

## Decisions

### D1：判定权威仍是 grep-regex，诊断只是重算

搜索路径保留 `grep-regex` 做编译判定；仅当它已拒绝后，再用 `regex_syntax::parse` 重算一份诊断。过滤路径本就以 `regex_syntax` 判定，直接复用其诊断。

- **理由**：诊断引擎与判定引擎分离，会引入「诊断说合法但判定拒绝」或反之的自相矛盾。若改判定引擎，接受集会变化——那是另一个变更的事。
- **备选**：① 两路径判定统一到 `regex_syntax`（改变接受集，且丢失 `grep-regex` 的性能特性）——否；② 只用 grep-regex 的错误文本（caret 指向 `(?:...)` 包装形态，偏移系统性 +3，对用户原文不成立）——否。

### D2：诊断走附注键，不进 `param_keys` 表

`REGEX_INVALID` 的 `param_keys` 仍为 `["reason"]`；诊断以独立附注键承载，例如 `diagnostic`（文本）与 `diagnosticOffset` / `diagnosticLine` / `diagnosticColumn`（位置）。

- **理由**：`param_keys` 表是错误码到**必选参数**的登记；诊断是可选增强，沿 `REGEX_ERROR_INDEX_KEY` / `DIRECT_OPEN_ERROR_KEY` 的先例走附注键，不改变错误码的必选参数形状，宿主侧旧代码不必同步改。
- **备选**：① 把诊断键写进 `param_keys`（会让「必选」语义失真，且要求所有宿主同步）——否。

### D3：`reason` 恒为语义枚举

`reason` 取值固定为 `syntax` / `too_long` / `too_many` / `too_size` 之一；搜索路径不再把 caret 长文本塞进 `reason`，长文本移入诊断附注键。

- **理由**：`reason` 是可被客户端分支的对外契约，语义枚举可稳定依赖；长文本是展示材料。
- **影响**：rgsearch 的 `reason` 内容对客户端可见地改变 → 契约版本 `0.7.0` → `0.8.0`（不向后兼容）。
- **备选**：保留 `reason` 长文本并另加枚举键（枚举反而成了可选字段，分支不稳定）——否。

### D4：位置单位为字节 offset + line/col 双给

字节 offset 为 0 基（与 `regex_syntax` 的 `Span::start.offset` 一致，是字节而非字符）；line/col 为 1 基（与 `regex_syntax` 的 `Span::start.line/column` 一致）。

- **理由**：offset 便于程序化定位与截取；line/col 便于人读。二者同时给出可覆盖两类消费者。
- **备选**：只给 line/col（多字节字符下无法精确回指原文）——否。

### D5：caret 以用户提交的原文为基准

诊断文本由 `regex_syntax` 自行生成（其 Display 已是 caret 形态），但作用于**用户原文**而非 grep-regex 的 `(?:...)` 包装形态。

- **理由**：grep-regex 的 caret 偏移相对用户原文系统性 +3，直接透出会让用户「按指示符去原文里找」找不到对应字符。

### D6：仅 `reason="syntax"` 带诊断附注键

规模类三值（`too_long` / `too_many` / `too_size`）只带 `reason`（及既有的 `index` 附注键），不带诊断附注键。

- **理由**：规模类错误没有「出错位置」这一语义；附注键成组出现/成组缺失，客户端可用「诊断附注键存在」判断是否可展示定位信息。

### D7：ABI 能力位 `regexDiagnostics`

`crates/cabi/src/lib.rs` 的 `ABI_CAPABILITIES` 新增 `regexDiagnostics`（现有 10 项，含 `rawSearch`）。宿主侧读到该位才请求并渲染诊断；缺失则降级为通用文案。

- **理由**：Rust 引擎与 MCP 宿主可不同代（见 `mcp/log-access` 既有场景「引擎产物不同代不影响会话」）；能力位是本仓既有的版本协商手段。
- **落地**：宿主侧的降级判据是**诊断附注键是否成组出现**（引擎带 `regexDiagnostics` 能力位即会附带）；附注键缺失时错误描述只说明「正则无效」，不携带位置与诊断原文，也不伪装成带定位信息的形态。

### D8：MCP 侧专用形态落在 `mapEngineError` 一处

`mcp/src/logcore/codes.ts` 的 `mapEngineError` 中，`REGEX_INVALID`（引擎码 17）单独分支，输出 `Invalid regex` + pattern 原文 + 位置 + caret 块。`manager.ts` 的 `engineCodeToToolError` 不动（异步事件通道走不到正则非法）。

- **理由**：同步调用链上只有这一个映射点，改一处即可覆盖 rgsearch 与计数查询两条工具路径。
- **实现要点**：诊断文本里的换行需以多行形式保留在错误描述中，不得被通用前缀 `Logcore operation failed: ` 包裹。

### D9：契约版本递增到 `0.8.0`

`mcp/src/contract.ts` 的 `CONTRACT_VERSION` 由 `0.7.0` 改为 `0.8.0`；`mcp/test/` 中 4 处 `'0.7.0'` 断言同步（`contract.test.ts`、`server.test.ts`、`engine-parity.test.ts`、`e2e.test.ts`）。

### D10：实现落点（Rust 侧）

- `crates/core/src/error.rs`：新增诊断附注键常量（与 `REGEX_ERROR_INDEX_KEY` 并列），`REGEX_INVALID` 的 `param_keys` 不变。
- `crates/core/src/filter.rs`：把 `regex_syntax::parse` 的错误从「丢弃」改为「提取 kind + span + Display」并写入附注键；`regex_invalid` 增加附注键参数。
- `crates/core/src/raw_search.rs`：`grep-regex` 拒绝后调用 `regex_syntax::parse` 重算诊断，`reason` 改为语义枚举，长文本入附注键。
- `crates/core/src/query.rs`：既有断言 `reason == "syntax"` 保持成立。
- `crates/cabi/src/lib.rs`：能力位新增 `regexDiagnostics`。

### D11：实现落点（MCP 侧）

- `mcp/src/logcore/codes.ts`：`mapEngineError` 增加 `REGEX_INVALID` 分支，渲染专用形态。
- `mcp/src/contract.ts`：`CONTRACT_VERSION` → `0.8.0`。
- `mcp/src/tools/rgsearch.ts` / `mcp/src/tools/search.ts`：工具描述与 pattern 参数描述写明正则语法口径与错误形态（与实现一致）。
- `mcp/test/`：4 处版本断言同步 + 新增专用形态断言。

## Risks / Trade-offs

- **[过滤路径与搜索路径的方言分歧依旧存在]** → 诊断附注键只在「该路径已拒绝」时出现，不承诺两路径接受集一致；在 design 与工具描述里点明各路径的语法口径。
- **[`regex_syntax` 与 `grep-regex` 对同一 pattern 可能给出不同的错误 kind]** → 诊断文本以 `regex_syntax` 为准（用户原文基准）；`reason` 只区分到 `syntax` 这一层，不暴露具体 kind 枚举，避免新的对外契约面。
- **[契约版本递增影响下游客户端]** → 在 proposal 标 BREAKING，并在发版说明中写明 `0.8.0` 的 `reason` 语义变化。
- **[诊断重算带来一次额外解析开销]** → 仅在已被拒绝的路径上触发（失败路径），正常路径零开销。
- **[宿主与引擎不同代时诊断缺失]** → 能力位 `regexDiagnostics` 协商，缺失即降级为通用文案，不报错。
- **[多字节字符下 offset 语义易误解]** → 文档与工具描述写明 offset 为**字节**偏移，line/col 为字符列。

## Migration Plan

1. 先落 Rust 侧（诊断生成 + 能力位 + 枚举化 `reason`），跑 Rust UT。
2. 再落 MCP 侧（专用形态 + 版本递增 + 描述文案 + 断言），跑 `mcp/test`。
3. 契约版本递增属不向后兼容变更，按发版流程发布。
4. 回滚策略：Rust 侧与 MCP 侧可分别回滚；`reason` 回退到长文本不兼容旧客户端，故回滚需与版本号一起回退。

## Open Questions

无。（方言统一、规模类是否也带位置等信息，均已在 D1–D10 中定案。）
