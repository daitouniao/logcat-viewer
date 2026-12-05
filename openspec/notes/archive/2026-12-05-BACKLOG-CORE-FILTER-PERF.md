# core 过滤提速技术债（R11 / R12 / R13 落地笔记）

- 状态：**已归档**（R11/R12 已由 `filter-scan-perf` 落地；R13 取页批量读仍见 `2026-12-05-RUST-CORE-DIRECTIONS.md`）
- 日期：2026-12-05
- 关联：`2026-12-05-FILTER-PERF-PROBE.md`（对拍取证）、`2026-12-05-RUST-CORE-DIRECTIONS.md`（R11/R12/R13 条目）、`FILTER-PREFILTER-AND-RUST.md`
- 验收结论：不适用（纯方案沉淀，不改产品代码）

## 1 动机

用户反馈「新 UI 仅 message 过滤比旧 C# 慢」，对拍已坐实：**慢在 core，不在 UI**，且差距随文件增大而放大——37 MB 慢 1.7×、1.1 GB 慢 2.4×（数据与方法见对拍笔记）。提速收益覆盖 next 与 MCP 全部过滤/查询路径；旧 viewer 走自研 `FilterEngine`，不接 core，但对拍基线依赖它。

## 2 热点分解（代码事实）

| 热点 | 位置 | 现状 | 影响面 |
| --- | --- | --- | --- |
| 大小写敏感子串 | `filter.rs:583-585` `contains_bytes` | `hay.windows(needle.len()).any()` 朴素逐字节滑窗 | 单关键词主路径 |
| ASCII 忽略大小写 | `filter.rs:587-592` `contains_ascii_ci` | 同滑窗 + `eq_ignore_ascii_case` | 默认 case 模式（不敏感） |
| 非 ASCII 折叠 | `filter.rs:594-596` `contains_folded` | 每个关键词各做一次 `String::from_utf8_lossy(body).to_lowercase()` 分配 | 多关键词 × 非 ASCII 正文，分配次数 = k |
| 多关键词组合 | `filter.rs:464-483` `CompiledMsg::matches` | `And` 用 `.all()` / `Or` 用 `.any()`，每词独立一轮全行扫描 | k 个词 = k 轮 |
| 扫描循环 | `filter.rs:769-845` `scan_inner` | 单线程 `for row in 0..row_count`，逐行 `precheck` + 回读正文 | GB 级全量查询 |
| 正文读取 | `filter.rs:925` `ChunkReader::read` | `&mut self` + 256 KB 缓存，每线程需独立实例 | 并行切分约束 |
| 取页 | `page.rs:73-82,138-149` | 一页 4096 行 = 4096 次 `read_exact_at` | 滚动/导出放大（R13） |

同一匹配路径也被 `scan_live_from`（`filter.rs:654-746`，采集快照过滤）复用——**L1/L2 的改进自动覆盖静态文件与采集两条路径**。

## 3 提速方案

### 3.1 依赖现状（影响立项成本的关键事实）

以 `cargo tree` 实测（2026-12-05）：

| crate | 状态 | 来源 |
| --- | --- | --- |
| `memchr` v2.8.3 | **已在依赖树** | `aho-corasick` / `regex` / `regex-automata` / `serde_json` |
| `aho-corasick` v1.1.5 | **已在依赖树** | `regex` / `regex-automata` |
| `rayon` | 不在依赖树 | — |

结论：R11 在 `Cargo.toml` 显式声明 `memchr` / `aho-corasick` **不引入新的下载与编译负担**（已随 regex 编译）；按 §一.3「加依赖」字面仍属较大改动，走 change，但实际阻力和回归面都很小。R12 若用 `std::thread::scope` 可做到零新依赖。

### 3.2 分层落点

**L1 · 字节匹配换 SIMD 定位**（R11 前半，成本小）
- `contains_bytes` → `memchr::memmem::Finder::find`（SIMD 加速子串定位，替换 `windows()` 滑窗）。
- `contains_ascii_ci` → `memchr::memchr2` 定位 needle 首字节的大小写两种形式，仅对候选窗口做 `eq_ignore_ascii_case`。
- 硬约束：`needle_matches`（`filter.rs:563-581`）的 ASCII / 非 ASCII 分支边界不动；`logcore/filter` spec「正文大小写等价」9 个场景（含 eszett、开尔文符号、土耳其无点 i、重音、非法 UTF-8）是语义红线。

**L2 · 非 ASCII 折叠按行缓存**（R11 后半，成本小）
- 一行只折叠一次，k 个关键词复用同一份 `to_lowercase()` 结果，替代当前每词一次分配。
- 纯结构优化：折叠函数不变，语义天然等价；收益随关键词数线性放大。
- 实现边界：`CompiledMsg::matches` 接收 `&[u8]`，缓存需按行作用域传递或引入按行折叠的匹配入口。

**L3 · 多关键词单遍匹配**（R11 扩展，成本中，可选）
- `Or` 模式可用 `aho-corasick` 一遍扫完多模式；`And` 模式需覆盖计数，不能简单 `any`。
- 风险：忽略大小写 + 非 ASCII 折叠后，匹配位置到原文的映射复杂化；`exclude` 语义必须原样保留。
- 判断：先做 L1+L2 看实测，L3 列为条件项（见 Q3），不默认纳入首轮。

**L4 · 扫描并行化**（R12，成本中-大）
- 按行区间分块，每块一个独立 `ChunkReader` 实例（`read` 是 `&mut self` 且有缓存，不可共享）。
- 可安全共享的不可变数据：`&CompiledFilter`（内含 `RegexSet`，Sync）、`marked_snapshot`、`crash_hits`、`tag_hits`、`payload`。
- 结果集**按块序拼接**，不能无序收集——spec「结果集升序不重复」是硬契约。
- IO 错误取第一个并确定性返回；线程数取 `min(核数, 16)`，与 C# 对拍口径一致。
- 覆盖两条路径：`scan_inner`（静态文件）与 `scan_live_from`（采集快照）。

**L5 · 取页批量读**（R13，成本小，可独立）
- 整页一次定位读或按段 `pread`，替代逐行 `read_exact_at`；与 L1–L4 无耦合。

### 3.3 建议顺序

L1 + L2（小、确定收益）→ L4（大收益、大改动）→ L5（独立小件）。L3 视 L1+L2 实测再定。

## 4 语义等价验证（黄金集对拍）

- **基线**：当前实现的命中行号集合；对拍笔记中已与 C# `FilterEngine` 对齐的组合可作交叉验证（装载行数与命中数一致）。
- **黄金集维度**：关键词数（1 / 多）× 模式（substring / regex / exact）× BoolOp（And / Or）× case（敏感 / 不敏感 / exclude）× 语种（ASCII / 非 ASCII / 非法 UTF-8 / 空正文 / 空词）× 编码（Utf8 / GBK），覆盖 `logcore/filter` 全部 24 条需求。
- **硬断言**：结果集升序不重复；块长不影响结论（spec 明文两条）。并行化后这两条必须逐条回归。
- **性能回归**：复用 `.tmp-test/FilterPerfProbe/` 口径（装载排除、预热 2 轮、正式 5 轮交替取中位数），1.1 GB 样本 core 从 3294 ms 降到低于 C# 的 1375 ms 才算追平。
- **测试口径**：Rust 全量 `cargo test` 通过；CI 按 en-US 区域（见 `docs/TESTING.md`）。

## 5 行为契约影响面

- 预期 **零 spec delta**：L1/L2/L4/L5 均为纯性能实现替换，`logcore/filter` 与 `logcore/query` 公开行为不变。
- 不得因并行分块让「块长不影响结论」失效——若失效必须改回，不允许反过来改 spec。
- L3 若改变 Unicode 折叠口径即触犯「正文大小写等价」，必须回退。

## 6 实施边界

- 属较大改动（加依赖 / 跨多文件 / 超 100 行）：独立 OpenSpec change，在独立 worktree 实施；**先 propose 评审，不直接 apply**。
- 受益面：next（Avalonia 宿主）与 MCP 的过滤/查询；旧 viewer 不受影响，但对拍基线依赖它，探针工程需保留。
- 改动仅涉及 `crates/core` 与 `Cargo.toml`；若按 §2.7 涉及引擎产物更新，MCP 部署副本需同步 `vendor/logcore.dll`（本方向不改 ABI，通常不需要）。

## 7 待拍板问题

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。

**Q1 第一刀切多大**
- 原因：L1/L2 小改动收益确定；L4 收益大但改动面大，一次性全做会拉长评审与回归周期。
- 方案：甲 先 L1+L2 单独 change，实测后再决定 L4；乙 L1+L2+L4 一次到位；丙 只做 L4。
- 偏向：甲。`memchr` 已在依赖树，L1+L2 成本低风险小，实测数据能为 L4 提供决策依据。

**Q2 并行实现方式**
- 原因：`rayon` 不在依赖树；`std::thread` 零依赖但需手写分块与错误归并。
- 方案：甲 `std::thread::scope` + 手工分块；乙 显式加 `rayon`。
- 偏向：甲，手写调度代码量可控；与 C# 16 线程上限对齐便于对拍。

**Q3 L3 aho-corasick 是否纳入**
- 原因：多关键词 `Or` 理论收益大，但 `And` + `exclude` + Unicode 折叠的正确性复杂，易触犯语义红线。
- 方案：甲 不做，L1+L2 已覆盖主要场景；乙 仅 ASCII + Or + 多词走快速路径，其余回落现有路径；丙 全做。
- 偏向：乙（条件式），限制快速路径的适用面以保住语义等价。

## 8 交叉引用

- 对拍取证与复跑命令：`openspec/notes/2026-12-05-FILTER-PERF-PROBE.md`
- 条目定义与全局排期：`openspec/notes/2026-12-05-RUST-CORE-DIRECTIONS.md`（R11/R12/R13）
- 早期判断：`openspec/notes/FILTER-PREFILTER-AND-RUST.md`
- 行为契约：`openspec/specs/logcore/filter/spec.md`、`openspec/specs/logcore/query/spec.md`
- 测试口径：`docs/TESTING.md`
