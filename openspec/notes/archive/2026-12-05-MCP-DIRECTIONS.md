# master 完成度盘点 · MCP 可开发方向

- 状态：待评审（探索结论，不含实施）
- 日期：2026-12-05
- 关联：已完成未归档 `mcp-crash-kinds`；在途 change `mcp-crash-stats`、`logcore-crash-filter`；笔记 `2026-12-05-RUST-CORE-DIRECTIONS.md`（core 依赖与共享事实）、`2026-12-05-UI-DIRECTIONS.md`（UI 线）、`2026-12-04-MCP-BLACKBOX-COVERAGE.md`（MCP 黑盒复验）、`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`（崩溃类别分层）、`2026-12-03-MCP-CRASH-STATS-PROBE.md`（聚合成本探针）、`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`（O1–O9 归属）
- 验收结论：不适用（只做盘点与方向判断，不实施）

> 口径：以当前工作树（`master` @ `e3d8d60` + 未提交改动）的代码与规范为事实来源；测试数字取 `docs/TESTING.md` 最新记录（2026-12-04）并标出与当前代码的偏差；无法由代码证实的内容显式标【推测】。
> 成本粗估：小 ≤1 人日、中 1–4 人日、大 ≥5 人日（主观，仅用于排序，不含评审与测试排期）。
> 本文不替代任何 change：契约变更须同步 `mcp/server-shell` 的契约版本规则，实施前按流程建 OpenSpec change。
> 本组笔记由同一份盘点拆分而来，分别承载 core / UI / MCP 三线：本文 = MCP，`2026-12-05-RUST-CORE-DIRECTIONS.md` = Rust core，`2026-12-05-UI-DIRECTIONS.md` = UI。

## 0 结论速览

**成熟度：检索面稳定（~85%），分析面 0%，运维面不足。** 工具面 7 个（`info` / `list` / `search` / `rows` / `context` / `export` / `marks`），契约版本 0.2.0；177 条测试，含 50 条真实 dll 门控 e2e。已有边界设计较扎实：显式绝对路径、只读源文件、导出是唯一写盘原语且默认不覆盖、分页/上下文上限、正则线性时间、进度与取消通道、错误信封统一。

**主要能力缺口**：`crashes` / `summarize` 未实现（在途 `mcp-crash-stats` 0/17）；错误映射丢 `field`、`osError` 类型判错、缺引擎码 21；`list` 的 `path` 不在 schema；`tools/list` 不通告 `outputSchema`/`annotations`；多文档、关闭文档、扫描进度/取消、worker 崩溃恢复均缺。

> **2026-12-05 更新**：`mcp-cache-maintain` 已归档（规范 `mcp/cache-maintenance`）——M12 落地：MCP 接入 `logcore_startup_maintain`（可选符号方式，绑定表已引入「必需/可选」区分，M17 的机制部分随之完成），缓存与配置改落 MCP 自身部署目录（`logcat-mcp/cache` 与 `logcat-mcp/config.json`），临时产物仍在系统临时目录；启动维护在首次打开文档前执行一次，失败不阻断数据访问。旧的 `%LOCALAPPDATA%\logcat-mcp\cache`（实测曾达 4243.6 MB）不再使用，用户已手工删除，无迁移。§5 Q2 已由本次实现拍板为「乙（可选符号）」。

与 MCP 相关的优先事项（跨线排序见 §4）：
1. ~~`logcore_startup_maintain` + 测试缓存目录隔离（M12，O5）~~——**已落地**（见上，change `mcp-cache-maintenance`）；
2. 错误映射补齐 `field`/`osError`/码 21（M3 + 两处新发现）——纯展示层，成本极小（`field` 一项已由 `mcp-error-field-mapping` 覆盖，`osError` 类型判错与码 21 仍待做）；
3. `list` 补 `path` 与 descriptor 元信息（M1）；
4. `tools/list` 通告 `outputSchema`/`annotations`（M18）；
5. 落 `mcp-crash-stats`（M7）——但须先有 core 的 R1，否则「只看崩溃」退化为全量扫描。

**成本 / 收益打包建议**：M12 / M3 / M1 / M18 是低成本高收益，建议打包成一个「MCP 卫生」change。

## 1 共享事实（MCP 视角）

### 1.1 版本、分支与发布链

| 项 | 事实 |
| --- | --- |
| 当前分支 | `master` @ `e3d8d60`，与 `origin/master` 同点；无未推送提交 |
| 契约版本 | 0.2.0（`contract.ts:14`） |
| 发布链范围 | 只发布 viewer + andtools 两个 exe；**MCP 无任何发布步骤**，`docs/BUILDING.md` 无 MCP 分发清单，`README.md` 完全不提 `mcp/` |

### 1.2 测试基线（MCP）

| 套件 | 记录口径 | 备注 |
| --- | --- | --- |
| MCP `npm test` | **177**（当前代码实测） | `docs/TESTING.md` 仍写 168（`mcp-crash-kinds` 新增 9 条未同步）——文档已滞后 |

CI（`.github/workflows/ci.yml`）MCP 作业按 Node 22/26 双版本跑；Node 下限文档写「≥20」（`docs/TESTING.md:889`、`docs/BUILDING.md:67`），而 `mcp/package.json` 要求 `>=22.6.0`（测试运行器 glob 需要）。

### 1.3 在途 change

| change | tasks | 状态 | 覆盖 |
| --- | --- | --- | --- |
| `mcp-crash-kinds` | 全部完成 | 代码已合入 master（`48ecc70`），**未归档** | MCP 行记录崩溃类别：`crash` 命名枚举 + `crashKind` 数字兼容，契约 0.2.0 |
| `mcp-crash-stats` | 0/17 | 未开工 | MCP `crashes` + `summarize` 两工具，宿主侧全量扫描聚合 |
| `logcore-crash-filter` | 0/14 | 未开工（core 侧） | M11 与 M7 类别口径的前置：core 过滤第八类 `crashKinds`（0–3 集合） |

### 1.4 部署与运维事实

- MCP 部署副本存在**双副本漂移**：实测两个部署位置的 `dist` 构建时间相差一个构建周期（2026-12-03 与 2026-12-04），`vendor/logcore.dll` 相差约 4 天（2026-11-30 vs 引擎 12-03/12-04 的提交）【推测：两副本由不同轮次手工同步，未留构建信息，无法从工具输出判断哪个在服务】。
- 缓存无上限：实测 267 文件 / 3360.5 MB，且 `mcp/src` 未接 `logcore_startup_maintain`。

### 1.5 规范与文档漂移（MCP 相关）

1. `docs/TESTING.md` 的 MCP 用例数（168）落后于代码（177）。
2. Node 下限写「≥20」（`docs/TESTING.md:889`、`docs/BUILDING.md:67`），而 `mcp/package.json` 要求 `>=22.6.0`。
3. README 双版本完全不提 `mcp/`；`docs/BUILDING.md` 没有 MCP 的分发清单。
4. 全仓 39 个 spec capability 中 mcp 占 4 个。

## 2 完成度评估

### 2.1 MCP 本体

**完成度：检索面稳定（~85%），分析面 0%，运维面不足。**

- 工具面 7 个：`info` / `list` / `search` / `rows` / `context` / `export` / `marks`（`mcp/src/server.ts:233-257`）；契约版本 0.2.0（`contract.ts:14`）；177 条测试，含 50 条真实 dll 门控 e2e。
- 已有边界设计较扎实：显式绝对路径、只读源文件、导出是唯一写盘原语且默认不覆盖、分页/上下文上限、正则线性时间、进度与取消通道、错误信封统一。
- 缺口：`crashes` / `summarize` 未实现（在途 `mcp-crash-stats` 0/17）；未接 `logcore_startup_maintain`，缓存无上限（实测 267 文件 / 3360.5 MB）；错误映射丢 `field`、`osError` 类型判错、缺引擎码 21；`list` 的 `path` 不在 schema；`tools/list` 不通告 `outputSchema`/`annotations`；多文档、关闭文档、扫描进度/取消、worker 崩溃恢复均缺。

## 3 可开发方向

> 成本为推测。契约变更须同步 `mcp/server-shell` 的契约版本规则。

### 3.1 现有工具增强

| # | 方向 | 对 AI 调用方的价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| M1 | `list` 显式声明 `path` 入参；输出补 descriptor 的 format/timeSemantics/columns/loadMode/sourcePath；身份判断改用 `headHash`/`tailHash` | 模型知道「这是什么格式、有哪些列」，并相信元信息不会因同尺寸改写失效 | `mcp/src/tools/list.ts:27,81`；`manager.ts:214-217,262-279` | 小 | 否 |
| M2 | 修正 `export` 描述中「与 rows 逐字节一致」的表述，并补 >2000 字符长行对照用例 | `rows` 会截断超长消息，export 写原文；描述当前暗示字节一致 | `tools/export.ts:44-46`；`tools/rows.ts:11,108-117` | 小 | 否 |
| M3 | 错误映射补齐：default 带 `params.field`；`osError` 按数字处理；补 `DLT_DECODE_FAILED=21`；合并 `manager.engineCodeToToolError` 与 `codes.ts` 两套映射 | 越界/IO/DLT 失败能看到具体字段与 OS 错误；AI 可自行纠正参数 | `codes.ts:8-28,73-80,97-100`；`crates/core/src/error.rs:28,87-92,116-121`；`manager.ts:339-363` | 小 | 否（core 信息已足） |
| M4 | `search`/`rows`/`context` 扫描期进度与取消 | 大文件上不再「静默卡住」；AI 可主动放弃 | `manager.ts:438-483,498-570`；`tools/search.ts:115` | 中（宿主）/大（真中断） | **是**（真中断扫描） |
| M5 | 新增 `close` 工具（释放驻留文档） | 长会话可主动释放内存/句柄，不必「打开新文件腾退旧槽」 | `manager.ts:151-160`；无 close 工具 | 小 | 否 |
| M6 | `rows`/`context` 输出 schema 显式声明 `truncated`/`originalLength` | 从 schema 直接知道可能截断，不用从描述猜 | `tools/rows.ts:17-40,108-117` | 小 | 否 |

### 3.2 新工具能力

| # | 方向 | 价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| M7 | 落 `mcp-crash-stats`：`crashes` + `summarize`（一次宿主扫描同时出崩溃清单与四维分布，带进度/取消/截断） | 从「取原文」升级到「答统计」；当前最大能力缺口 | change 0/17；探针 64.7 万行 3.5 s | 大 | 否（可后替换为 R4） |
| M8 | 新增 `engine`/`health` 自述工具：dll 路径与来源、可加载性、页布局版本、缓存目录与占用 | 区分「工具没注册」「dll 没找到」「版本不匹配」，比一句 `TOOL_ENGINE_UNAVAILABLE` 有用 | `discovery.ts:54-88`；`layout.ts:12-15` | 小 | 否 |
| M9 | 多文档会话：`list` 可持多文档、`doc` 可切换；配 M5 | AI 能对比两份日志（回归前后、两次崩溃） | `manager.ts:108-112`；O7 笔记 | 中 | 否 |
| M10 | `marks` 增强：区间批量 mark/unmark、全量标记清单 | 「标记所有崩溃行」一次调用；当前只能逐行 | `binding.ts:296-331`；`tools/marks.ts:77-96` | 小-中 | 否 |
| M11 | 崩溃条件下推：`search`/`rows`/`export` 的 filter 支持 `crashKinds` | 不必全量扫描后过滤；与 M7 类别口径统一 | 在途 `logcore-crash-filter` | 小（MCP 侧） | **是**（R1） |

### 3.3 可靠性与运维

| # | 方向 | 价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| M12 | 接 `logcore_startup_maintain`（启动清理 + 容量上限）+ 缓存目录环境变量覆盖；测试全部隔离到临时缓存 | 止住 3360.5 MB 级增长；跑测不再污染真实缓存 | **已落地**（change `mcp-cache-maintenance`，规范 `mcp/cache-maintenance`）：缓存与配置落部署目录，维护在首次打开前执行一次 | 已完成 | 否（绑定策略已定为可选符号） |
| M13 | worker 崩溃恢复 + 请求超时 | worker 退出后数据面当前永久不可用；打开循环无超时 | `engine.ts:52-57,67-77`；`manager.ts:291-332` | 中 | 否 |
| M14 | 会话级串行化/代次守卫 | 并发 `list` 与 `rows`/`export` 时旧 slot 可能被关闭 | `manager.ts:111-112,151-160`；无并发测试 | 中 | 否 |
| M15 | 结构化 stderr 诊断日志（级别/开关：dll 路径、缓存、打开耗时、错误码、worker 生命周期） | 排障从「一行 starting」变成可定位 | `index.ts:19-20`；`shutdown.ts:24-29` | 小 | 否 |
| M16 | 部署可观测与冒烟：构建产物写入 commit/时间、冒烟脚本（工具数 + 描述关键句 + 版本）、vendor dll 纳入发布清单 | 消除双副本漂移与「哪个副本在服务」的不确定性 | 双副本实测时间差；`mcp/package.json:10-12`（files 不含 vendor） | 小-中 | 否 |

### 3.4 分发与契约

| # | 方向 | 价值 | 证据 | 成本 | core 依赖 |
| --- | --- | --- | --- | --- | --- |
| M17 | 绑定表引入「可选符号」机制（必需/可选区分） | 能先接维护原语与未来能力，不把最低引擎版本钉死；回应既有 R2 顾虑 | `binding.ts:60-127` 全量硬绑 | 中（含 spec delta） | 否 |
| M18 | `tools/list` 通告 `outputSchema` 与 `annotations`（只读/破坏性提示） | AI 能看到输出形状与副作用（`export` 写盘、`marks` 改侧车） | `server.ts:34-41,136-143`；SDK 支持 | 小 | 否 |
| M19 | 文档/口径校正：TESTING 177 条、Node ≥22.6、README 补契约版本/缓存/引擎硬绑/单文档语义 | 后续会话不再引用过期数字；降低部署漂移 | `docs/TESTING.md:889,908`；`mcp/package.json` | 小 | 否 |

### 3.5 方向判断

- **M12 / M3 / M1 / M18 是低成本高收益**，建议打包成一个「MCP 卫生」change。
- **M7 + M11 依赖链**：先 R1（core 过滤），再 M11（描述同步），再做 M7（统计）；否则统计的「只看崩溃」会退化为全量扫描。
- **M17 是新增 core 符号的前置**：不做可选符号，R7/R18 之类新增导出会把旧 dll 上的 MCP 整体打死。

## 4 路线与依赖（MCP 部分）

| 阶段 | MCP 相关内容 | 说明 |
| --- | --- | --- |
| **P0 立即** | M3 错误映射；M12 缓存维护；M19 文档数字校正 | 多数 ≤1 文件；M12 直接止住磁盘问题 |
| **P1 下一批** | 落 core `logcore-crash-filter`（R1）→ 归档 `mcp-crash-kinds` | 依赖 core 先行 |
| **P2 能力扩展** | M7 `crashes`/`summarize`；M9 多文档 + M5 close；M17 可选符号（与 R18） | 分析类能力的主干 |
| **并行长期** | M8/M15/M16 运维 | 可与功能线并行 |

> M1/M2/M4/M6/M10/M11/M13/M14/M18 未单列阶段，见 §3，按需插入。

**依赖关系（关键路径，全三线）**：

```
R2（判据/归属） ──→ R1（crashKinds 过滤） ──→ M11（MCP 描述） ──→ M7（crashes/summarize）
                                     └──────→ U3（只看崩溃）
R4（聚合原语） ──→ U4（崩溃面板）/ M7 实现替换
R18/M17（可选符号） ──→ R7 / 任何新增 ABI 导出
```

## 5 待拍板问题（MCP 相关）

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。core 侧决策（Q4/Q6）见 `2026-12-05-RUST-CORE-DIRECTIONS.md`，UI 路线（Q1/Q5）见 `2026-12-05-UI-DIRECTIONS.md`。

**Q2 MCP 绑定策略**
- 原因：`binding.ts` 构造期全量硬绑，任何新增导出都会让旧 dll 上 MCP 整体不可用。
- 方案：甲 保持硬绑、新增符号时强制同步部署 dll；乙 引入可选符号（缺失即跳过能力并记日志）；丙 加 ABI 版本握手 + 明确最低版本。
- 偏向：乙 + 丙。乙让 M12 等增量可安全接入，丙让版本不匹配可诊断。

**Q3 崩溃统计落点**
- 原因：`mcp-crash-stats` 现在按宿主侧全量扫描实现；next 崩溃面板若同做会重复扫描，且 1 GB 外推 90–100 秒。
- 方案：甲 先宿主扫描、core 聚合后替换（当前 change 的选择）；乙 先做 core 聚合原语再统一实现；丙 两条都做。
- 偏向：甲（已立项在途）但把 R4 列为 P2，并明确「替换实现、契约不变」的 follow-up；避免两套扫描长期并存。

**Q4 崩溃类别是否需要 core 枚举化**
- 原因：core 仍裸 `u8`，MCP/C# 各自维护数字对照；新增类别时靠测试手工同步。
- 方案：甲 保持现状 + 对照表测试；乙 core 出 `CrashKind` 枚举与名字函数（需可选符号策略）；丙 只出取值集合常量。
- 偏向：乙，但必须等 Q2 的可选符号机制就绪；否则会抬高所有宿主的最低 dll 版本。

## 6 交叉引用

- 同组笔记：`2026-12-05-RUST-CORE-DIRECTIONS.md`（R1/R2/R4/R7/R18、Q4/Q6）、`2026-12-05-UI-DIRECTIONS.md`（U1–U20、Q1/Q5）
- MCP 黑盒复验与缓存实测：`2026-12-04-MCP-BLACKBOX-COVERAGE.md`
- 崩溃类别契约对齐（R1–R5）：`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`
- 聚合扫描成本探针：`2026-12-03-MCP-CRASH-STATS-PROBE.md`
- 崩溃类别三层分工与 O1–O9 归属：`2026-12-05-OPEN-ISSUES-OWNERSHIP.md`
- 规范：`openspec/specs/mcp/*`
- 在途 change：`openspec/changes/mcp-crash-stats`、`logcore-crash-filter`；已完成待归档：`mcp-crash-kinds`
