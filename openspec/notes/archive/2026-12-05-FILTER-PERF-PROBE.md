# message 过滤热路径对拍探针（new UI / core vs 旧 C# FilterEngine）

- 状态：**探索完成**（取证探针，不改产品代码）
- 日期：2026-12-05
- 关联：`2026-12-05-RUST-CORE-DIRECTIONS.md`（R11/R12/R13）、`2026-12-05-UI-DIRECTIONS.md`、`FILTER-PREFILTER-AND-RUST.md`
- 验收结论：不适用（纯取证；产物为 `.tmp-test/FilterPerfProbe/` 临时工程，不入 git）

## 1 结论先行

- 用户反馈「新 UI 仅 message 过滤比旧 C# 慢，热路径慢一倍」——**属实，且实际差距更大**：
  - 37 MB / 646,845 行：core **104 ms** vs 旧 C# **61 ms**，core 慢 **1.7×**
  - 1.1 GB / 17,832,213 行：core **3,294 ms** vs 旧 C# **1,375 ms**，core 慢 **2.4×**
- **慢在 core 引擎，不在新 UI 层**：`FilterController.Elapsed` 只计 `open_query` 这一次 FFI 调用（在 `Task.Run` 内，不占 UI 线程），它等于 core 的全量扫描时间。UI 只发一次查询、显示 core 返回的耗时。改 UI 不会让它变快。
- 核心成因（代码事实）：core 子串匹配 `contains_bytes` = `hay.windows(needle.len()).any()` 朴素逐字节滑窗（`filter.rs:583-585`），无 SIMD / 无 memchr；`scan_inner` 单线程逐行回读；`Cargo.toml` 无 `rayon` / `aho-corasick` / `memchr` 依赖。旧 C# `FilterEngine` 用 `Vector256` AVX2 块扫描 + `Parallel.For`（上限 16 线程）+ mmap 零拷贝视图。
- 对应方向笔记的性能欠账 R11（子串匹配提速）/ R12（扫描并行）/ R13（取页批量读），其中 R11/R12 是本差距的主因。

## 2 探针方法与公平性

- 工程：`.tmp-test/FilterPerfProbe/`（已 gitignore），同时引用 `logcat-viewer/logcat.csproj` 与 `Next.Interop`。
- 口径：同一份文件、同一组关键词（`error`，`or` / 忽略大小写 / 只匹配正文）；两边**装载与建索引全部排除在计时外**；各 warmup 2 轮消除 JIT 与页缓存冷启动；正式 5 轮交替先后抵消缓存冷热偏向，取中位数。
- 计时边界：core = `source.OpenQuery(payload)` + `query.RowCount`（一次全量查询）；C# = `FilterEngine.ApplyFilter(doc, spec, ...)`（一次全量过滤）。均为「从已装载文档做一次 message 全量过滤并产出命中行号集」。
- **正确性锚点**（证明比的是同一份工作负载、非语义错配）：
  - 37 MB：装载行数 core=C#=646,845；命中数 core=C#=13,099
  - 1.1 GB：装载行数 core=C#=17,832,213；命中数 core=C#=362,895
- 引擎口径：release `logcore/target/release/logcore.dll`；C# 侧 Release 构建。

## 3 实测数据（中位数 / 最快）

| 样本 | 行数 | 命中数 | core 中位 | C# 中位 | 比值 C#/core | 结论 |
| --- | --- | --- | --- | --- | --- | --- |
| m_test.log 37 MB | 646,845 | 13,099 | 104 ms | 61 ms | 0.59× | core 慢 1.7× |
| big_test.log 1.1 GB | 17,832,213 | 362,895 | 3,294 ms | 1,375 ms | 0.42× | core 慢 2.4× |

- 比值 C#/core < 1 表示新 UI（core）更慢；文件越大差距越大——大文件触发 C# 的块扫描并行路径，而 core 始终单线程朴素滑窗。
- 1.1 GB 五轮明细（ms）：core 3610/3351/3268/3294/3252；C# 1329/1375/1429/1327/1403。离散度小，结论稳定。

## 4 成因定位（代码事实）

| 层 | core（慢） | 旧 C#（快） |
| --- | --- | --- |
| 子串匹配 | `windows().any()` 逐字节滑窗（`filter.rs:583-592`） | `Vector256` AVX2 + `Span.IndexOf`（.NET 已向量化） |
| 并行 | 无（`scan_inner` 单线程，无 rayon） | `Parallel.For`，上限 `min(核数,16)` |
| 正文读取 | 逐行 `ChunkReader.read` / `read_exact_at` | mmap 零拷贝视图，裸指针块扫 |
| 大小写折叠 | ASCII 走 `eq_ignore_ascii_case`；非 ASCII 每词整行 `to_lowercase` 分配（`filter.rs:594-596`） | ASCII 行字节折叠；非 ASCII 整行 `ToLowerInvariant` 回退 |
| 多关键词 | k 词 k 轮全量扫描（`CompiledMsg.matches`） | 每词一轮 `Parallel.For` 全量扫描 |

## 5 建议（未执行，待评审）

- 提速落点按收益排序：R11 子串匹配（memchr / aho-corasick 单遍多关键词，非 ASCII 折叠按行缓存）→ R12 扫描并行化（分块多线程 + 有序合并）→ R13 取页批量读。
- R11+R12 是本差距的直接解药；加 `memchr` / `aho-corasick` 依赖属较大改动，按 §一.3 须走独立 OpenSpec change，并用黄金集保证命中行号集合不变（两边命中数一致已证明当前语义对齐，可作为对拍基线）。
- 若要复跑探针：在仓库根执行 `.tmp-test/FilterPerfProbe/bin/Release/net10.0-windows/FilterPerfProbe.exe <样本> <关键词> <迭代> [dll]`；需先 `dotnet build .tmp-test/FilterPerfProbe/FilterPerfProbe.csproj -c Release`。
