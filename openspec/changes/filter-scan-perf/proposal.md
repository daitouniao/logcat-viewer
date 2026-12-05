# Proposal

## Why

新 UI（next）在「仅 message 过滤」场景比旧 C# 慢，且差距随文件增大而放大：实测 37 MB 慢 1.7×、1.1 GB 慢 2.4×（core 3294 ms，旧 C# 1375 ms）。慢点在 Rust core 的过滤热路径——子串匹配是朴素逐字节滑窗、非 ASCII 每个关键词各做一次整行折叠、全量扫描单线程；旧 C# 走 SIMD 块扫描 + 并行。该热路径同时服务 next 与 MCP 的全部过滤/查询，是当前最直接的用户可感性能欠账（方向清单 R11 / R12）。

## What Changes

- 正文子串匹配改为编译期构建的自动机匹配：多关键词单遍完成；忽略大小写时保持「按 Unicode 小写化后逐字节相等」的既有口径，ASCII 正文走 ASCII 不敏感快速路径，非 ASCII 正文每行只折叠一次并复用；自动机构建失败时回退既有实现。
- 文件源全量过滤与采集快照过滤的扫描按行区间分块并行：块内使用独立读取器，结果按块序合并，读取错误按块序确定性归因。
- `crates/core` 显式声明自动机依赖 `aho-corasick`（该 crate 已在依赖树中，由 `regex` 间接引入，不新增网络下载）。
- 不改变任何公开过滤语义、错误码、结果集形态、ABI 或 FFI。

**范围**

- `crates/core/src/filter.rs` 的匹配与扫描实现。
- `crates/core/Cargo.toml` 的依赖声明。
- 相关 Rust 测试（等价性与一致性回归）。

**非目标（out of scope）**

- R13 取页批量读（`page.rs`）：只影响滚动/导出取页延迟，不改善过滤耗时，另行处理。
- 正则档（`RegexSet`）性能优化。
- 修改过滤行为契约、新增过滤条件（如时间区间）、修改 ABI / FFI。
- 旧 viewer（不接 core，不受影响）。

## Capabilities

本 change 只替换性能实现，不改变任何规范级行为。

### New Capabilities

- 无

### Modified Capabilities

- 无

说明：`logcore/filter` 与 `logcore/query` 的行为契约保持不变，因此 change 元数据置 `skip_specs: true`，不产出 spec delta。

## Impact

- 代码：`crates/core/src/filter.rs`（`CompiledMsg` 匹配入口、`scan_inner`、`scan_live_from` 及读取器周边）；`crates/core/Cargo.toml`。
- 依赖：`aho-corasick`。已由 `regex` 间接引入并存在于 `Cargo.lock`，本次仅显式声明；按仓库规则「加依赖」仍属较大改动，故走本 change。
- 宿主：next 与 MCP 通过同一查询入口受益，绑定面不变；旧 viewer 不受影响。
- 对外描述面：不新增或变更工具能力、字段与过滤语义，MCP 工具描述、README 与字段注释无需同步；本 change 不涉及描述漂移。
- 性能基线：按既有探针口径复跑，37 MB 样本目标低于旧 C# 的 61 ms、1.1 GB 样本目标低于旧 C# 的 1375 ms。
- 语义红线：正文大小写等价、空词/排除、结果集升序不重复、块长不影响结论、读取错误不产出部分结果——均由现有测试与新增并行一致性测试守护。
