# Proposal

## Why

两处正则拒绝入口（core 过滤路径与 rgsearch 路径）目前给出的错误信息形态不一致且都不可定位：core 过滤路径只回一个语义枚举（`syntax`），把出错的 pattern、错误位置与引擎诊断原文整个丢弃；rgsearch 路径则把整段诊断原文塞进语义键 `reason`，位置还因内核把 pattern 包装成 `(?:...)` 而系统性偏移 3。调用方拿到这类错误时无法判断是哪条 pattern、哪一字符出错，只能反复试改。本 change 把两处的拒绝形状统一为「语义原因 + 附注诊断」，并让诊断位置与用户原文对齐。

## What Changes

- **BREAKING**：`REGEX_INVALID`（错误码 17）的 `params` 语义统一：`reason` 恒为语义枚举（`syntax` / `too_long` / `too_many` / `too_size`），不再是自由文本；rgsearch 侧不再把诊断原文塞进 `reason`。
- 语法类拒绝（`reason="syntax"`）额外携带诊断附注键：出错 pattern 原文、错误位置的字节偏移、行列号、以及带指示符（caret）的引擎诊断原文。
- 诊断位置以**用户提交的 pattern 原文**为基准：core 过滤路径直接取解析器给出的 span；rgsearch 路径在内核已拒绝后，用同一解析器对原始 pattern 重新解析以取得与 core 侧可比的偏移与指示符文本，不再直接采用内核包装形态下的文本。
- rgsearch 侧的**接受/拒绝判定权不变**：仍以内核判定为准，诊断重算只在内核已拒绝后发生，不改变现有接受集。
- 诊断附注键以附注形式携带（不进错误码参数键集表），与既有的「序号」附注键同形；错误码参数键集表不变。
- 引擎自述新增一项增量能力标识，供宿主判断当前引擎产物是否携带诊断附注键。
- MCP 侧：正则非法改为专用消息形态（pattern + 位置 + 指示符诊断），不再埋在通用失败前缀之后；契约版本递增。
- 对外描述面同步核查：rgsearch / search 工具描述、错误映射注释、以及断言这些描述的测试。

### 非目标（out of scope）

- 不改 core 过滤路径与 rgsearch 路径各自的正则**方言与接受集**：两处引擎不同（core 用 `regex` / `regex-syntax`，rgsearch 用 ripgrep 内核），已实测存在接受集差异（如 `(?-u:\W)` 一侧接受、另一侧拒绝），本 change 不收敛该差异、不改任一处的判定结论。
- 不改正则匹配语义、命中判定、结果集形态、过滤档位能力（捕获组抽取、命中位置回传等）。
- 不新增 GUI 正则入口：GUI 侧本就无正则过滤入口，本 change 不引入。
- 不改子串档（`SUBSTR_INVALID` / 错误码 18）的参数形状与「不携带文案」口径。
- 不改正则错误的**错误码取值**（17 码不变），不新增错误码。
- 不改引擎页布局版本、列池、ABI 版本号本身。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `logcore/filter`: 「非法正则条件被拒绝」——参数形状由「只携带语义键」调整为「语义原因 + 语法类诊断附注键」，并写明诊断附注键的取值口径与「有则全有、无则全无」的成组出现规则。
- `logcore/raw-search`: 「非法正则与只读边界」——rgsearch 的拒绝形状统一为同一语义原因与诊断附注键，并写明诊断以调用方提交的 pattern 原文为基准。
- `mcp/file-search`: 「搜索结果与错误通道」——正则非法的错误码与错误描述形态（专用形态，含 pattern、位置与指示符诊断）写明；工具描述须同步该形态。
- `mcp/log-access`: 「条件计数查询」——条件不满足引擎校验（含正则非法）时的错误码与错误描述形态写明。

已核对**不需要 delta** 的 spec：`logcore/query`（其「非法正则不产生查询」场景只要求「返回正则无效并标明原因」，错误形状由过滤契约给出，查询开启侧不另立口径，语义自动对齐）；`mcp/server-shell`（契约版本递增由其「不向后兼容变更时递增」的既有要求承载）；`logcore/query` 之外的正则方言类 requirement（`logcore/filter` 的方言边界条款不受本 change 影响）。

## Impact

- **代码（Rust）**：`crates/core/src/filter.rs`（正则语法拒绝处保留解析错误并组装诊断附注键）、`crates/core/src/raw_search.rs`（内核拒绝后重算诊断）、`crates/core/src/error.rs`（新增诊断附注键常量，参数键集表不变）。
- **代码（TypeScript）**：`mcp/src/logcore/codes.ts`（正则非法的专用错误形态）、`mcp/src/contract.ts`（契约版本递增）、`mcp/src/tools/rgsearch.ts` 与 `mcp/src/tools/search.ts`（工具描述与错误形态同步）。
- **代码（C#）**：无需改动——宿主侧无正则入口，且错误参数为透传；诊断附注键经 C ABI 的 JSON 错误载荷透传，宿主不消费即不渲染。
- **引擎产物**：本 change 改动 Rust 引擎（编入 `logcore.dll`），按 AGENTS.md §2.7 须同步 `logcore/target/<profile>/logcore.dll` 至部署目标 `vendor/logcore.dll`，并在汇报中注明来源 profile；改动 `mcp/` 亦须按 §2.7 从 worktree 部署至部署目标并做冒烟验证。
- **测试**：Rust 侧 `crates/core/src/filter_regex_tests.rs`、`crates/core/src/raw_search_tests.rs`、`crates/cabi/src/lib.rs`；MCP 侧 `mcp/test/logcore-error-map.test.ts`、`mcp/test/rgsearch.test.ts`、`mcp/test/tool-description-sync.test.ts`、`mcp/test/contract.test.ts`、`mcp/test/server.test.ts`、`mcp/test/engine-parity.test.ts`、`mcp/test/e2e.test.ts`。
- **文档**：`docs/TESTING.md`（用例数联动）；双 README 徽章与测试数字按 AGENTS.md §3.3 联动核对。
- **公开内容**：本 change 的产物与 specs 均为公开入库内容，不得出现本机绝对路径或用户名。
