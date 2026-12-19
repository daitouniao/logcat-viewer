# MCP 服务端可扩展功能盘点

- 状态：待评审（探索结论，不含实施）；**2026-12-06 晚按 master @ `7c9097b` 二次复核**；**2026-12-07 增补：C9 文件代理方向拍板（MCP 复用 UI 设置存储），与 UI 线 A13 同一 change 批次交付，见 `2026-12-07-FILE-PROXY-ADOPTION.md`**
- 日期：2026-12-06
- 关联：无在途 change（`mcp-crash-stats`、`mcp-tool-schema-surface`、`mcp-engine-host-parity` 均已归档）；笔记 `archive/2026-12-05-MCP-DIRECTIONS.md`（M1–M19 原始方向）、`archive/2026-12-05-RUST-CORE-DIRECTIONS.md`（core R 编号与依赖）、`2026-12-06-NEXT-ALIGNMENT-GAP.md`（UI 线差距，对照口径）
- 验收结论：不适用（只做功能盘点与归属划分，不实施）

> 口径：以当前工作树 `master` 代码为事实来源，逐项核对 `mcp/src/tools/` 现有工具、`binding.ts` 已绑符号与 core 导出面；与 2026-12-05 方向笔记有出入处按今日代码复核。无法由代码证实的内容显式标【推测】。
> 归属标记：**MCP** = 服务端/宿主侧补齐；**core** = 引擎需补能力；**双方** = 契约与宿主都要动。
> 成本粗估：小 ≤1 人日、中 1–4 人日、大 ≥5 人日（主观，不含评审与测试排期）。
> 本文不替代任何 change：契约变更须同步 `mcp/server-shell` 的契约版本规则，实施前按流程建 OpenSpec change。

## 0 结论速览

当前 MCP 为**单驻留文档、检索面稳定、分析面已落地、声明面已落地、运维面不足**。

- 已注册 **9 个工具**：`info` / `list` / `search` / `rows` / `context` / `export` / `marks` / `crashes` / `summarize`；规范 capability 6 个；`docs/TESTING.md` 最新记录 MCP **184** 条用例（引擎 e2e 启用）。
- 检索链路完整：打开/查看、计数与定位、分页取行、上下文窗口、过滤导出、标记读写与导航；过滤条件原样透传引擎。
- **分析面**（崩溃清单、分布聚合）已由 `mcp-crash-stats` 落地（直接绑定引擎 `aggregate`/`crashes` 原语，2026-12-06 归档）；**声明面**（出参模式通告、属性描述、严格入参）已由 `mcp-tool-schema-surface` 落地（同日归档）；**引擎/宿主不同代诊断**已由 `mcp-engine-host-parity` + `logcore-abi-introspection` 落地（能力守卫三态降级）。
- **显式编码**已落地（随 `logcore-encoding-detection`）：`list` 支持 `encoding`（Utf8/Gbk）入参，前置能力探测，不支持/无法确认时 `TOOL_ENGINE_UNAVAILABLE` 拒绝，不静默退化。
- 剩余可扩展项分三类：A 类 MCP 侧无阻塞可做；B 类已全部归档（勿重复立项）；C 类依赖 core 原语落地或宿主接入。另有一组**既有决策明确排除**的方向（见 §5）。

**优先建议**（2026-12-07 修订）：原最高杠杆的 C3 导出形态与 A1 timeRange 已分别由 `mcp-export-formats`、`mcp-core-alignment` 落地（均 2026-12-06 归档，§1/§2 相关行的缺口描述以归档记录为准）；当前优先 = **C9 文件代理（随 UI 线 A13 同一 change）**，其次 A 批卫生项打包。

## 1 现状盘点（按工具）

| 工具 | 已具备 | 现状缺口 |
| --- | --- | --- |
| `info` | 服务端/协议/契约版本、能力集、传输形态；**引擎运行时（可用性/ABI 版本/引擎版本/dll 路径/加载状态）与缓存目录占用已落地**（`mcp-hygiene-close-schema-info` 2026-12-13） | 无已知缺口 |
| `list` | 打开/查看驻留文档：docId、path、rowCount、encoding、markedCount、identity、elapsedMs；显式 `encoding`（Utf8/Gbk）入参 + 能力守卫；**多档驻留全景 + `active` 标记已立项实施**（change `mcp-multi-doc-session`） | 输出缺 descriptor 的 format/columns/loadMode/sourcePath（manager 已取 format 但 `toDocEntry` 丢弃）；身份判断已用 headHash/tailHash（A2 残余仅元信息输出）；显式编码枚举未含 UTF-16 轴 |
| `search` | count/resolve 两模式；透传 msg/tags/pids/tids/levels/minutes/crashKinds/markedOnly；anchor 就近定位 | 描述未覆盖 core 已落地的 `timeRange` 时间区间（A1）；大文件扫描进度/取消不可观察（A9） |
| `rows` | 分页取行、命中计数、行记录崩溃摘要字段；**出参 schema 已显式声明截断字段**（同上 change） | 无已知缺口 |
| `context` | anchor 前后 ±N 行窗口；**已接 core `logcore_context` 一次读取原语**（能力守卫，不支持时分批回退） | 无已知缺口（截断 schema 随 rows 落地） |
| `export` | 按过滤条件或全量导出到绝对路径、overwrite 守卫、截断/字节通知 | 仅纯文本原文；core `logcore_query_export_with_options`（CSV/JSON/gzip/列选择）已导出**未绑**（C3）；采集查询导出被 core 拒绝 |
| `marks` | mark/unmark/clear/next/prev，单行操作 | 无区间/按条件批量标记，无全量标记清单返回（A4） |
| `crashes` / `summarize` | 崩溃清单 + 分组计数；四维分布 Top N（引擎原语，先筛后聚合） | 已落地（`mcp-crash-stats` 归档），无已知缺口 |

**绑定面事实（2026-12-06 晚实测，core 40 个发布导出）**：MCP 绑 36/40；`feed`/`stop`/`promote` 有意不接（§5）；`startup_maintain`/`abi_info`/`context`/`query_aggregate`/`query_crashes` 以可选符号 + 能力守卫接入；唯一待补新符号为 `logcore_query_export_with_options`。

## 2 A 类：MCP 侧可直接做（无 core 阻塞）

| # | 事项 | 对调用方（AI）的价值 | 成本 | 备注 |
| --- | --- | --- | --- | --- |
| A1 | 过滤面补 `timeRange` 维度：`search`/`rows`/`export` 描述与透传补时间区间条件 | 「某时间段内的崩溃」可直接下推查询 | 小 | core `time_range` 已落地（`logcore-time-range-filter` 归档）；`logFilterSchema` 为 `record<string,unknown>` 原样透传，主要补描述与取值域校验 |
| A2 | `list` 输出补 descriptor 元信息：format / columns / loadMode / sourcePath | 模型知道「这是什么格式、有哪些列」 | 小 | 复用 `get_descriptor` 既有绑定；身份判断 headHash/tailHash 已落地，本项只剩元信息输出 |
| ~~A3~~ | ~~`rows`/`context` 输出 schema 显式声明 `truncated` / `originalLength`~~ | **已落地**（`mcp-hygiene-close-schema-info` 2026-12-13） | — | 无后续项 |
| A4 | `marks` 批量能力：区间批量 mark/unmark、按条件批量标记、全量标记清单 | 「标记所有崩溃行」一次调用；当前只能逐行 | 小-中 | core `mark`/`unmark`/`mark_bits` 原语已具备 |
| ~~A5~~ | ~~新增 `close` 工具：主动释放驻留文档与句柄~~ | **已落地**（同上；幂等空态、打开互斥排队、导出作业不受扰、标记落盘 best-effort 披露） | — | 无后续项 |
| A6 | 错误映射残余收尾：`osError` 按数字处理、补 `DLT_DECODE_FAILED=21`、合并 manager 与 `codes.ts` 两套映射 | IO/DLT 失败能看到具体 OS 错误与字段，AI 可自行纠正参数 | 小 | `field` 归属已由 `mcp-error-field-mapping` 覆盖；本项只做残余 |
| A7 | `export` 描述修正：厘清「rows 截断超长消息、export 写原文」的口径，补 >2000 字符长行对照用例 | 避免模型误以为导出与 rows 逐字节一致 | 小 | 纯描述与测试 |
| ~~A8~~ | ~~新增/增强 health 自述~~ | **已落地**（并入 `info`：available/abiVersion/engineVersion/dllPath/loaded + cache path/bytes/available；abiVersion 即布局版本标识，不单立 health） | — | 无后续项 |
| A9 | 大文件扫描的进度通知与取消可观察（宿主侧） | 不再「静默卡住」；AI 可主动放弃 | 中 | 宿主进度通道；真中断扫描需 core 配合（见 C 类关联） |
| A10 | 会话可靠性：worker 崩溃恢复 + 请求超时；并发请求代次守卫 | worker 退出后数据面不永久不可用；并发 `list`/`rows`/`export` 不关闭旧槽 | 中 | 现无并发测试与超时 |
| A11 | 结构化 stderr 诊断日志（级别/开关：dll 路径、缓存、打开耗时、错误码、worker 生命周期） | 排障从「一行 starting」变成可定位 | 小 | — |
| A12 | 部署可观测与冒烟：构建产物写入 commit/时间、冒烟脚本（工具数 + 描述关键句 + 版本）、vendor dll 纳入发布清单 | 消除双副本漂移与「哪个副本在服务」的不确定性 | 小-中 | — |
| A13 | 文档/口径校正：TESTING 用例数、Node ≥22.6.0 下限、README 补契约版本/缓存/单文档语义 | 后续会话不引用过期数字；降低部署漂移 | 小 | — |

## 3 B 类：已全部归档（勿重复立项）

| # | 事项 | 归属 change | 现状 |
| --- | --- | --- | --- |
| B1 | `crashes`（崩溃清单 + 类别×异常×包名分组计数）与 `summarize`（级别/tag/pid/分钟分布，Top N 截断，先筛后聚合） | `mcp-crash-stats` | **已归档（2026-12-06）**：直接绑定引擎分析原语（`logcore_query_aggregate` / `logcore_query_crashes`，Rust 零改动）；工具数 7 → 9 |
| B2 | `tools/list` 通告出参模式；入参属性级 `description`；未知入参键全局严格拒绝；描述面同步核查 | `mcp-tool-schema-surface` | **已归档（2026-12-06）** |

## 4 C 类：依赖 core 的新增 / 扩展

| # | 事项 | 阻塞/依赖 | 成本 | 备注 |
| --- | --- | --- | --- | --- |
| C1 | 绑定 core 聚合原语替换宿主扫描：`logcore_query_aggregate` / `logcore_query_crashes` 落地后，将 B1 的 crashes/summarize 从宿主全量扫描改为引擎原语，行为契约不变 | **已关闭**：B1 实现时直接采用引擎原语（change `mcp-crash-stats` 已归档），无宿主扫描实现遗留 | 中 | 已随 B1 落地，无后续项 |
| C2 | 多文档会话：`list` 可持多文档、`doc` 参数切换，配 A5 `close` | 无 core 阻塞（MCP 会话模型改造） | 中 | **已立项实施**（change `mcp-multi-doc-session`）：多档驻留 + 活跃文档 + LRU 淘汰（`maxResidentDocs` 缺省 4）+ `close` 按标识关闭；AI 对比两份日志（回归前后、两次崩溃） |
| C3 | 导出形态接入：CSV/JSON、列选择、可选 gzip | **core 已就绪**（`logcore-export-formats` 2026-12-06 归档，`logcore_query_export_with_options` 已导出）；MCP 未绑 | 中 | 当前最高杠杆项：绑新符号（可选 + 能力守卫）+ export 入参/描述扩展；采集查询导出仍被 core 拒绝 |
| C4 | 文件变更检测 / 重载：外部追加后刷新驻留文档 | core R10（文件源增量追加 ABI） | 大 | 现文件源恒 `ReloadOnly`，外部追加只能整份重开 |
| C5 | UTF-16 编码日志读取 | **core 已就绪**（`logcore-utf16-encoding` + `logcore-encoding-detection` 归档） | 小 | 自动判定路径应已透传可用【待探针实测】；残余 = `list` 显式编码枚举与描述补 UTF-16 轴 |
| ~~C6~~ | ~~崩溃上下文原语直出~~ | **已落地**（`logcore-crash-context` 归档，`context` 工具已接原语 + 能力守卫回退） | — | 无后续项 |
| C7 | 目录 / 多文件扫描 API | core R21 | 大 | 注意：跨文件聚合与多源时间对齐**已被否决**（§5）；本项仅指目录列举/单文件选择，是否放开需产品再议 |
| C8 | 错误聚类 / 指纹归并工具（同源崩溃归并） | core 聚类原语（BACKLOG-ERROR-CLUSTERING） | 中-大 | 长期方向，首发不做 |
| C9 | MCP 接入文件代理：`list` 打开请求透传用户代理配置（mode + proxy 节真实值），不可直读/非文本文件按引擎判定走 ProxySpool | **已拍板（2026-12-07）**：复用 UI（next）的设置存储，MCP 不自建设置面；与 UI 线 A13 **同一 change 批次交付**（core 若需修改也并入该 change）；core JSON 面已通（`manager.ts` 已传 mode+proxy 占位） | 小-中 | 待 design：设置文件发现机制（`next-settings.json` 在 next 持久化根，MCP 进程需路径发现约定——env/config 指定 vs 共享固定位置）；顺带修 `manager.ts` 硬编码 Auto + 假代理（与 C# `LogFileLoader` 同源问题）；部署沿 AGENTS §2.7 |

## 5 明确不在 MCP 范围（既有决策，记录以免重复提案）

- **设备实时采集接入**：`feed`/`stop`/`promote` 不绑；`logcore/source-acquire` 明文「采集只属图形界面」，第二宿主不得接入采集链路。
- **跨文件聚合与多源时间对齐**：沿既有决策否决，不在 MCP 范围。
- **DLT 列形态接入**：`dlt-log-format` 明确 UI 与 MCP 接入不在其范围；DLT 列声明差异待 core 字段面扩展后另议。
- **服务端自然语言摘要**：服务端不调 LLM 生成摘要，只出结构化计数。

## 6 待拍板问题

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。

**Q1 多文档是否进 MCP 路线 —— 已关闭（2026-12-19）**
- 结论：采用方案乙（立项多文档会话），change `mcp-multi-doc-session` 已立项实施，C2 随之从「待产品立项」移出。原分析保留备查：
- 原因：当前单槽模型，AI 想对比两份日志只能先后打开、后者挤掉前者；多文档需改写会话管理与工具 `doc` 语义。
- 方案：甲 维持单文档，对比场景由调用方分两次调用；乙 立项多文档会话（C2 + A5）；丙 暂挂 BACKLOG，按真实反馈再定。
- 偏向：丙，先观察 AI 客户端是否真有并排对比需求。

**Q2 聚合落点：先宿主扫描还是直接绑 core 原语 —— 已关闭（2026-12-06）**
- `mcp-crash-stats` 直接按引擎原语实现并归档，未产生宿主扫描遗留。原分析保留备查：
- 原因：B1 选择宿主扫描（快落地、core 零改动），但 1 GB 级重复调用成本高；core `aggregate`/`crashes` 导出已具备，可直接绑定。
- 方案：甲 按 B1 先宿主扫描，core 原语就绪后替换（契约不变）；乙 跳过宿主扫描，直接绑 C1 原语；丙 两条都做。
- ~~偏向：甲（与在途 change 一致），C1 作为明确 follow-up，避免两套扫描长期并存。~~（实际按乙落地）

**Q3 导出是否需要结构化格式 —— core 已就绪，接入待拍板**
- 原因：现 export 只出纯文本原文；core `export_with_options`（CSV/JSON/gzip/列选择）已导出，MCP 绑不绑、何时绑成为当前决策点。
- 方案：甲 维持纯文本原文，新符号后置；乙 立项接入（C3，可选符号 + 能力守卫，旧 dll 降级纯文本）；丙 先在 MCP 侧做列拼装导出。
- 偏向：乙（core 零改动、可选符号机制已成熟，接入成本低）。

## 7 顺序建议（2026-12-06 晚更新）

1. **C3 导出形态接入 + A1 timeRange 描述**：core 已就绪、最高杠杆，可打包一个 change。
2. **A 批卫生项**：A13 → A6/A7（错误与描述残余）→ A2/A3（元信息与截断声明）→ A5/A8（close 与 health）→ A4/A9/A10 → A11/A12；C5 UTF-16 枚举/描述补轴可并入 A 批。
3. **C 批 core 联动**：C4 依赖 R10；C2 已立项实施（change `mcp-multi-doc-session`）；C7/C8 待产品立项。

**关键依赖**：A 类均无 core 阻塞；C3/C5 的 core 前置已解除；C4 依赖 R10；C8 依赖聚类原语。

## 8 交叉引用

- 原始方向与 M1–M19：`archive/2026-12-05-MCP-DIRECTIONS.md`
- core 缺口与 R 编号：`archive/2026-12-05-RUST-CORE-DIRECTIONS.md`
- UI 线对齐差距：`2026-12-06-NEXT-ALIGNMENT-GAP.md`
- 崩溃类别三层分工与 O1–O9：`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`、`archive/2026-12-05-OPEN-ISSUES-OWNERSHIP.md`
- 聚合成本探针：`2026-12-03-MCP-CRASH-STATS-PROBE.md`
- 规范：`openspec/specs/mcp/*`
- 在途 change：无（`mcp-crash-stats`、`mcp-tool-schema-surface` 均已归档）
