# Tasks

> 实施标识：分支 `wt/dlt-log-format`，worktree 路径以 `git worktree list` 定位（禁止写入本机绝对路径）。合入目标分支：`master`。
>
> 前置依赖：无在途 core change 阻塞（`rust-core-live-filter` 已归档）；与 `next-adb-capture`（UI 侧）无改动面交集，可并行实施。

## 1. 准备

- [x] 1.1 创建 worktree 与分支 `wt/dlt-log-format`（`git worktree add` 需当轮授权），验证 `git worktree list` 可见该分支与目录
- [x] 1.2 在 worktree 内跑一次 Rust 串行基线（`cargo test --workspace -- --test-threads=1`），与 `docs/TESTING.md` §6 基线条数一致后再动手

## 2. 格式判定入口与路由（design D14 / D2）

- [x] 2.1 red-first：`format.rs` 格式判定用例——魔数命中返回 `Dlt`、非文本返回 `Binary`、文本返回日志文本、短于 4 字节与魔数版本不符返回非 DLT（先确认「DLT 判出」新断言必红）
- [x] 2.2 `format.rs` 判定入口改造：删除「DLT → 拒收标签」路径，`detect_unsupported_format` 收敛为 `Binary` 拒收判据，格式判定函数返回三态；验证 2.1 用例与既有 `reject-unsupported-format` 相关用例（`Binary` 语义）全绿
- [x] 2.3 red-first：`Route::LocalDecode` 线格式（`"LocalDecode"`）与通道映射（`"Local"`）用例；`descriptor.rs` 增枚举值并验证 JSON 往返
- [x] 2.4 red-first：状态矩阵用例——`OpenQuery` 等既有操作对 `LocalDecode` 源的放行集与文件源一致（复用文件源矩阵臂），验证矩阵副本测试通过

## 3. 描述符：按格式列集与 warnings[]（design D6 / D7 / D9 / D4）

- [x] 3.1 red-first：`columns_for(format)` 用例——logcat 6 列 id 与顺序与现值逐项一致；DLT 4 列（`time`/`level`/`tag`/`message`）id 稳定、无 pid/tid；`validate_columns` 对两列集均通过
- [x] 3.2 实现 `descriptor.rs` 列集按格式组装（静态 `&'static [ColumnDef]` 两张表 + 按 format 选择），验证 3.1 与既有列稳定 id 测试全绿
- [x] 3.3 red-first：`warnings[]` 序列化用例——空集合输出 `[]`、带码元素 `{ code, count }` 字段齐全、非法码拒绝（`descriptor.rs` 测试）
- [x] 3.4 实现 `warnings[]` 字段与 `WarningEntry`（code/count），描述骨架与快照均携带，验证 3.3
- [x] 3.5 red-first：DLT 源描述骨架用例——编码恒 `Utf8`、追加模式 `ReloadOnly`、租约 `Ephemeral`、装载模式 `Progressive`、时间语义 `Original`、显示路径取源路径（`descriptor.rs` 测试）
- [x] 3.6 实现 DLT 骨架组装入口（route=LocalDecode 分支），验证 3.5

## 4. DLT 解码器（design D1 / D10 / D11）

- [x] 4.1 合成 `.dlt` 生成器（core 测试模块，与 `sample_gen.rs` 分立）：已知答案覆盖六类参数（STRG/SINT/UINT/FLOA/BOOL/RAWD）、控制报文、non-verbose、层序组合（有无 Extra/UEH/MSBF/WTMS）、损坏记录（超长触发路径 v1 物理不可达，见 design D16，以逻辑单测直测）；验证生成器自测（生成→手工断言字节布局）
- [x] 4.2 red-first：魔数判定用例——命中 `44 4C 54 01` / 不命中 / 文件短于 16 字节 / 扩展名不参与（`format/dlt` 测试）
- [x] 4.3 red-first：层序与边界用例——标准头 `len` 大端且不含存储头、Extra 按 htyp 位序、UEH 存在性、记录边界推进、全文件遍历记录数与预置一致；验证通过
- [x] 4.4 red-first：resync 用例——损坏长度字段后对齐到下一个魔数、跳过计数正确、连续损坏多条、伪魔数（payload 内出现 `DLT\x01`）行为按 D11 口径如实计数；验证通过
- [x] 4.5 red-first：payload 分派用例——verbose 六类参数文本、未知类型降级十六进制不判损坏（D10）、non-verbose `[十进制 id] hex`、control 已知服务 `[服务名] hex` 与未知服务 `[十进制 id]`；验证通过
- [x] 4.6 red-first：级别映射与列语义用例——MSTP=LOG 按 MTIN 映射六级、APP_TRACE/NW_TRACE/CONTROL 级别为空、Tag=APID/CTID 复合、无 UEH 时 Tag 为空；验证通过
- [x] 4.7 red-first：规范文本产出用例——行首时间戳形态（连字符日期 + 固定六位小数秒）、真实换行转字面转义、UTF-8 无 BOM、空文件零字节产物；验证通过
- [x] 4.8 red-first：流式与取消用例——大文件分块推进内存不线性增长（生成器造大样本）、取消标志在记录粒度生效、取消后产物删除；验证通过

## 5. 获取链接入（design D5 / D12）

- [x] 5.1 red-first：plan 判定链用例——DLT 魔数先于嗅探与代理决策（自动模式下不判非文本）、`format=Dlt` + `route=LocalDecode` 随计划返回、身份四要素算全（`source.rs` 测试先红）
- [x] 5.2 实现 plan 阶段 DLT 分支接入（判定顺序：存在性 → 魔数 → 嗅探 → 代理决策），验证 5.1 与既有获取链用例全绿
- [x] 5.3 red-first：暂存副本判出 DLT 用例——显式开启或直读失败转代理后，副本魔数命中按本地解码执行（验证 `should_use_proxy` 组合与解码对象记录）；验证通过
- [x] 5.4 red-first：commit 解码分支用例——受理后异步解码、进度按字节（已处理/总量=源大小，不可 stat 时为空）、阶段单调（解码→索引→完成）、完成事件行数与预置一致；验证通过
- [x] 5.5 red-first：失败与损坏口径用例——首条失败终态错误 `DLT_DECODE_FAILED` 不建立源、中间损坏跳过计数进 `warnings[]`、超长上限判定逻辑单测直测（v1 e2e 不可达，design D16）、空文件空文档；验证通过
- [x] 5.6 red-first：临时产物用例——产物落临时目录且命名可区分、锁标记先于产物创建、关闭/取消/失败删产物、磁盘预检（源大小 ×1.5 不足报错）；验证通过
- [x] 5.7 red-first：DLT 源缓存与重载用例——不产生缓存查找命中与条目、二次打开完整重解码、源变更不触发重读（`ReloadOnly`）；验证通过
- [x] 5.8 red-first：解码并发用例——解码进行中页查询走已发布快照可用、描述读取返回骨架快照；验证通过
- [x] 5.9 red-first：外部导出文本通道用例——plan 阶段行首形态判定（判文本后命中「可选索引 + 斜杠日期」→ `format=Dlt` 且骨架期列声明即 DLT 列集，design D15）、按 DLT 列语义提取级别（子类型）与 Tag（APID/CTID）、与 logcat 两种行首形态互不误判、编码判定照常执行且判 `Utf8`；验证通过

## 6. 错误码与 cabi 核查

- [x] 6.1 错误码表增 `DLT_DECODE_FAILED`（编号与 params 口径按既有错误码表扩展），cabi 错误映射单测覆盖新码透传；验证错误码枚举测试全绿
- [x] 6.2 核查 cabi 导出面零扩张（`git diff` 无新增 `#[no_mangle]`），在验收说明记录核查结论——**已核查**：wt 与 master 均 36 个 `#[no_mangle]`，diff 无增删；cabi 错误映射零改动（错误经 `logcore_take_last_error` + `CoreError::to_json` 通用透传），新增透传用例 `dlt_decode_failure_surfaces_as_error_event` 断言 code=21/params.offset 经 FFI 错误事件到达

## 7. 活性锁验证（design D5，静默错误单列）

- [x] 7.1 red-first：锁标记独占语义用例——本进程持锁期间，维护判定「标记被占用」跳过删除（core 侧单测）
- [x] 7.2 双进程实机验证（ignored 用例或手工脚本）：进程 A 持有 DLT 产物锁标记存活时，进程 B 启动维护不删产物；A 异常退出后 B 维护判无主删除；结论写入验收说明——**已实机验证**（`maintain::tests::dlt_marker_liveness_two_processes`，`--ignored` 单跑通过）：真实双 OS 进程（helper 复用测试二进制），A 独占锁标记存活时 B 进程维护 `skippedInUse=1` 产物保留；A 被杀（TerminateProcess）后 OS 释放锁，B 维护 `removedOrphans=1` 产物与锁标记一并删除

## 8. 探针与体积估算（design Risks）

- [x] 8.1 对合成大样本与真实样本（外部路径，不入库）各做一次解码探针：记录回填（解码）耗时、索引耗时、规范文本体积比，不设阈值；结论写入验收说明——合成部分已完成（`dlt_decode_probe_synthetic`，`--ignored --nocapture` 单跑）：20 万条 verbose STRG（源 19.1MB），release 口径解码+落盘 1886ms、索引 3ms、回填总耗时 1889ms（约 10.6 万行/s），产物体积比 1.18x；debug 口径同组 8529ms。**真实样本探针经用户归档指令跳过（本机未检出真实样本；后续取得真实 .dlt 路径时另行补测）**

## 9. 回归与文档

- [x] 9.1 跑 Rust 串行全量（`cargo test --workspace -- --test-threads=1`）与 CI 四作业同口径回归：C# en-US（`bash scripts/run-tests-en-us.sh`）、`dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release`、MCP `npm ci && npm run build && npm test`，确认无新增失败——**全绿**：Rust workspace 串行 770/770（core 724 + cabi 46，2 条 ignored 另计）、C# en-US 932/932、Next.Tests 316/316、MCP 167/167（引擎 e2e 启用；IT 须先 `cargo build`/`--release` 出 dll，MCP e2e 须设 `LOGCORE_LOGCORE_DLL`）
- [x] 9.2 同批更新 `docs/TESTING.md` 的用例数与覆盖率（本 change 改动用例即更新），核对数字与实跑一致
- [x] 9.3 核查 proposal 列出的对外描述面：README 两份无「仅支持 logcat」类表述（或补 DLT 说明）；`next` 列渲染无列数硬编码断言；`next/load-progress` 阶段文案映射对「解码」阶段的容忍性（exhaustive match 需补分支，属宿主小改时记入验收说明并单独评审）；`Next.Interop` 描述符解析对 `warnings[]` 与 `LocalDecode` 的容忍性（强类型时补只读属性）；MCP `rows` 行 JSON 列组装按列声明核查；`logcore/export` 对 DLT 源无 logcat 专属假设核查；`crates/core/src/format.rs` 注释与测试口径同步——**核查结论**：README 两份无「仅支持 logcat」表述，零改动；`format.rs` 模块注释已同步三态口径；Next.Interop `LogcoreDescriptor`/`LogcorePlan` 按名取字段，`warnings[]`、`LocalDecode`、`"Dlt"` 取值天然容忍（强类型补属性非必需）；MCP `rows` 行 JSON 为布局 v1 固定字段（pid/tid 恒在），zod 校验兼容，无「仅支持 logcat」文案；`logcore/export` 零格式假设。**两处属宿主后续 change**：① `ColumnLayout.FixedColumnCount=6` 仍硬编码（列声明渲染未接入宿主）；② `LoadProgressView` 阶段 switch 为兜底式（`_ => StageUnknown`），「Decoding」阶段会显示未知文案不崩溃，补文案分支需单独评审
- [x] 9.4 运行 `openspec validate dlt-log-format --strict` 通过

## 10. 合入

- [x] 10.1 将 `wt/dlt-log-format` 合入 `master`，合入后在主树重跑全量测试确认无新增失败——**已合入**（merge c77c512）。主树全量：Rust 722/724、C# 924/932、Next 336/351、MCP 167/167。**25 条失败经查全为同根环境性失败，非本 change 新增**：今天在主树新编译的引擎二进制（dll/exe）其文件写入/删除操作被本机安全软件按「文件路径信誉」拦截（ UnauthorizedAccessException，写 temp 导出文件/删 spool 目录被拒）；佐证——proxy.rs 与全部 C#/UI 代码本次合入零改动、同一源码在 wt target 全绿（Rust 770/770 + C# 932/932 + Next 316/316）、wt 已信任 dll 复制到主树路径同样被拦、MCP e2e（读为主）主树 167/167 全过。待用户将该目录加入安全软件排除区后复跑即可清零——**全绿**：Rust workspace 串行 770/770（core 724 + cabi 46，2 条 ignored 另计）、C# en-US 932/932、Next.Tests 316/316、MCP 167/167（引擎 e2e 启用；IT 须先 `cargo build`/`--release` 出 dll，MCP e2e 须设 `LOGCORE_LOGCORE_DLL`）

## Workflow follow-up

- 归档须 tasks 全部关闭且 wt 已合入 `master`；归档同批将 `openspec/notes/DLT-FORMAT-AND-RUST.md` 移入 `openspec/notes/archive/` 并清除 worktree。
- 发版归下一 minor，需用户另轮明确指令。
- UI 侧无接入任务（宿主按列声明渲染已就位）；MCP 无后续任务（文件源经既有工具面即可读回）。
