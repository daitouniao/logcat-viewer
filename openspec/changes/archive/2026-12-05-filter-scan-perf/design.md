# Design

## Context

- 过滤热路径现状（`crates/core/src/filter.rs`）：`CompiledMsg::matches` 走三个辅助函数——`contains_bytes`（`windows()` 朴素滑窗）、`contains_ascii_ci`（滑窗 + `eq_ignore_ascii_case`）、`contains_folded`（每个关键词各做一次整行 `to_lowercase()` 分配）。`scan_inner` 单线程逐行扫描，正文经 `ChunkReader`（`&mut self`，256 KB 缓存）定位回读；`scan_live_from` 复用同一套匹配与读取。
- 关键词在编译期已按大小写口径归一：忽略大小写时存的是 `to_lowercase()` 后的字节（`CompiledMsg::new_substring`）。因此匹配期只需折叠正文，不需要再折叠关键词。
- 定位读是位置参数化的（`identity::read_exact_at` → `FileExt::seek_read`），`&File` 可跨线程共享；`seek_read` 带偏移本身不移动共享游标，但同一文件对象上的并发读可能串行。
- 查询入口 `query::open` 在调用线程同步完成扫描；并行只能发生在 core 内部，宿主无需改动。
- 约束：`logcore/filter`、`logcore/query` 的行为契约不变（本 change 已置 `skip_specs: true`）；结果集升序不重复、块长不影响结论、读取错误不产出部分结果、正文大小写等价 9 个场景都是硬红线。

## Goals / Non-Goals

**Goals:**

- 用一次结构替换同时拿到「SIMD 级子串搜索 + 多关键词单遍 + 非 ASCII 每行只折叠一次」。
- 文件源与采集快照两条扫描路径都按行区间并行，结果与串行逐行一致。
- 默认参数下 37 MB 与 1.1 GB 单次全量过滤追平旧 C#（分别 < 61 ms、< 1375 ms）。

**Non-Goals:**

- 正则档（`RegexSet`）的匹配提速。
- 取页批量读（R13）、读取器缓存策略变更。
- 采集增量路径的 `doc_end` 重算优化（当前每次 O(总行数)）；本 change 不展开，另行处理。
- 线程池 / 全局并发配额；本 change 只做单次调用的内部并行。

## Decisions

### D1 以 aho-corasick 自动机统一承载子串匹配

在 `CompiledFilter::compile` 阶段为 `CompiledMsg` 构建一个自动机（`aho_corasick::AhoCorasick`）；构建成功时子串档匹配不再逐词滑窗（`contains_*` 仅保留给正则字面量短路与构建失败回退）：

- 区分大小写：对原始关键词建 `ascii_case_insensitive(false)` 的精确自动机。
- 忽略大小写：对编译期已折叠的关键词建 `ascii_case_insensitive(true)` 的自动机。折叠词本身已小写，`ascii_case_insensitive` 对 ASCII 字节的等价关系与「Unicode 小写后逐字节相等」在 ASCII 域完全一致；非 ASCII 字节按原样比较，与既有 `contains_folded` 行为一致。
- `Or`：`is_match` 提前退出。
- `And`：`find_overlapping_iter` 收集命中的模式 id，全部命中即停。用重叠迭代而不是 `find_iter`，避免短模式被长模式的非重叠匹配吞掉；`And` 下空词本就不否决，保持现状。空词不进入自动机；重复关键词、忽略大小写后折叠相同的词按「pattern id → needle 下标集合」映射计数，`And` 以 needle 下标集合是否全部命中为准，避免自动机去重导致漏判。
- `always_true`、`exclude`、空词过滤仍走现有分支，自动机只回答「这一行是否满足正文条件」。

**备选与取舍**：

- 只用 `memchr::memmem`：只能覆盖区分大小写的精确子串；默认的不敏感路径要么逐行折叠后再搜（需要额外拷贝缓冲），要么仍留滑窗，无法解决主路径。多关键词也仍需 k 轮。
- `memchr2` 定位首字节再逐窗 `eq_ignore_ascii_case`：减少扫描步数但校验仍是标量，多关键词仍是 k 轮，收益上限低。
- aho-corasick 是唯一能同时覆盖「精确 / ASCII 不敏感 / 多模式」且已随 `regex` 在依赖树中的选项，故只显式声明 `aho-corasick`，不单独声明 `memchr`。

### D2 非 ASCII 正文每行折叠一次并复用缓冲

- 每行先做 `body.is_ascii()` 判定（标准库按字宽批量比较，成本可忽略）。
- ASCII 正文：直接把原始字节交给自动机，不折叠、不分配。
- 非 ASCII 正文：`String::from_utf8_lossy(body)` 后按字符小写追加进一个**扫描上下文自带的 `String` 缓冲**（`clear()` 复用），再用同一自动机扫描折叠结果。
- 缓冲按「扫描游标」持有：串行时一个，并行时每块一个，互不共享，避免锁。

**理由**：既保住「非法 UTF-8 按替换字符参与比较」的既有口径，又把分配次数从「关键词数」降到「非 ASCII 行数」，且不改变折叠函数。

### D3 按行区间分块并行，块序合并

- 新增内部辅助函数负责分块调度：把 `0..row_count` 按行边界切成 `C` 段，`C = min(available_parallelism(), 16, row_count)`。
- 单块执行体：自建 `ChunkReader`（缓冲仍用 `DEFAULT_CHUNK_BYTES`，测试可覆盖）、`ReadStats` 与折叠缓冲，产出一个**有序**的命中行号 `Vec<u32>` 与 `Result`。
- 使用 `std::thread::scope` 借用共享只读数据：`&CompiledFilter`（自动机、`RegexSet` 均为 `Sync`）、`&Payload`、`&File`、`doc_end`、`marked_snapshot`、`crash_hits`、`tag_hits`。
- 合并阶段**按块索引顺序**遍历：遇第一个 `Err` 即整体返回该错误（不产出部分结果）；否则依块序拼接行号，天然满足「升序不重复」。
- 并行门控：仅当正文条件存在且非恒真、`row_count >= PARALLEL_MIN_ROWS`（默认 4096）时并行；`row_count` 低于阈值、`C <= 1`、无正文条件或 `available_parallelism` 失败时走现有单线程循环，保证小文档、结构化查询与采集增量批次不为线程开销买单。

**备选与取舍**：

- `rayon`：需要新增依赖并引入线程池语义，且与「上限 16、便于与 C# 对拍」的显式调度不一致；`std::thread::scope` 零新依赖、调度可控。
- 按字节块而不是按行块：正文回读以行区间为自然单位，按行切分可直接复用行循环；按字节切还需处理行边界归属与正文跨界，复杂度更高。

### D4 采集快照路径复用同一调度

`scan_live_from` 与 `scan_inner` 的差异只在「行 → 段内下标」的映射与 `from_row` 起点。做法：

- 先按段的 `start_row` 计算全局行边界；分块后，每块从起始行二分/线性定位到所属段，再段内推进。
- 其余（预筛、正文回读、折叠、匹配、错误归并）与文件源共用同一块执行体，保证两条路径语义同源。
- 采集增量批次通常行数小，会自然落到串行阈值以下。

### D5 测试可注入线程数与块长

- 复用现有 `scan_with_chunk` 的测试钩子思路，新增仅测试可见的「指定线程数 / 块长 / 强制并行」入口；指定线程数时**绕过并行阈值与门控**，确保小样本也真实走并行路径。
- 现有 `filter.rs` 内 111 条测试与 `filter_regex_tests.rs` / `filter_substr_tests.rs` 同模块用例原样保留，作为语义回归网；其中断言 `ReadStats`（`reads` / `bytes` / `last_start`）的用例靠默认阈值保持串行。
- `ReadStats` 仅为测试诊断，不是对外契约：串行路径维持现有断言，并行路径不承诺统计值。

### D6 依赖声明与回退策略

`crates/core/Cargo.toml` 显式加入 `aho-corasick = "1"`。`Cargo.lock` 中已有 1.1.5（经 `regex`），不会引入新的下载与编译负担；仍按仓库「加依赖」规则走本 change。

自动机构建失败（`BuildError`）时回退既有滑窗匹配器，保证查询可用性不受性能优化影响；回退沿用现有 `needle_matches` 与 `contains_*` 实现。另提供仅测试可见的「强制回退」开关，用于断言两条路径结果一致。

## Risks / Trade-offs

- [短模式 + `And` 时重叠迭代可能产生较多匹配事件] → `And` 全部命中即停；单关键词直接走 `is_match`，不进入重叠迭代。
- [非 ASCII 行的折叠缓冲需要按线程隔离] → 缓冲挂在块执行体上，随线程创建与销毁，不跨线程共享。
- [同步句柄上并发定位读可能在 Windows 文件对象上串行，削弱并行收益；`seek_read` 带偏移本身不移动共享游标] → 先按块序实测；若 IO 成为瓶颈，再考虑对每块 `File::try_clone()`（仍绑定装载时的句柄，满足「轮转后仍按装载内容判定」），不在本 change 改为按路径重开。
- [宿主并发发起多次查询时线程数叠加] → 单次上限 16，与 C# 对拍口径一致；全局配额留作后续优化，不在本次引入。
- [并行改变读取顺序，可能让读取错误的「首个」含义变化] → 错误归并固定按块索引顺序，保证同一文件多次执行结论一致。
- [自动机构建成本随关键词数增长，极端组合可能构建失败] → 关键词上限 16、单条上限 2000 字符，构建发生在编译期、每次查询一次，成本可忽略；构建失败走 D6 回退，不新增失败面。

## Migration Plan

- 单 change 内完成，无数据结构、侧车或 ABI 变更，无需迁移。
- 回滚 = 回退本次提交；旧实现仍在 git 历史中。
- 部署：仅 Rust 引擎；若合并构建产物，按既有惯例同步 `vendor/logcore.dll` 并注明来源 profile。

## Open Questions

- 无。并行度、阈值、错误归并顺序与依赖范围已在本设计内确定。
