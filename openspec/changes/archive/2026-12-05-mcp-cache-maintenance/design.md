# Design

## D1. 存储根解析：部署目录优先，用户应用数据目录兜底

**决策**：缓存目录 = 部署目录下的 `cache/`（不可写则回退 `%LOCALAPPDATA%\logcat-mcp\cache`）；配置目录 = 部署目录；临时产物目录 = `%TEMP%\logcat-mcp`（不变）。

**理由**：用户明确要求 MCP 与其它同级宿主一致——文件写在自身部署目录。参照仓内既有模式：
- `logcat-viewer/Services/SidecarCacheStore.cs:38`：生产用 `<exe 同级>/cache`；
- `logcat-next/Next.App/Storage/StorageRootResolver.cs:32-46`：候选顺序为「应用目录 → 用户应用数据目录」，目录不可写则回退。

MCP 的「部署目录」= 承载 `package.json` 的目录（`mcp/dist/src/…` 向上找 `package.json`），与 `discovery.ts` 里 `findPackageRoot` 的定位口径一致，可复用同一判据：部署形态为 `D:\06.install\LogcatUse\logcat-mcp\`，其下已有 `dist/`、`vendor/`、`node_modules/`，缓存落 `logcat-mcp/cache` 与之并列，正是用户所选的「与 mcp 同级目录」。

**为什么不放 `%LOCALAPPDATA%`**：该处已累积 4243.6 MB 且用户已手工删除；它是全局用户目录，与 MCP 实例无绑定，多实例/多版本会互相污染。

**临时产物目录为何不动**：core 的维护会顺带清 `%TEMP%` 下的 spool/capture 残留，这些是进程级临时物，与部署目录无关；`next` 侧同样把临时目录固定在 `Path.GetTempPath()` 下（`StorageRootResolver.DefaultTempDirectory`）。

**可写性探测**：沿用 `next` 的做法——判定「目录不可写」用「能否创建目录」（`mkdir` 成功即视为可写），不引入新的可写性抽象。解析在进程启动时做一次并缓存结果（对应 spec「解析结果在同一次进程运行内保持稳定」）。

## D2. 配置文件：`config.json`，可选、容错、缺省不改行为

**决策**：配置目录下的 `config.json`，可含 `cacheDir`、`entryLimitBytes`、`dirLimitBytes`；缺失或不可解析时全部沿用默认值，仅记诊断。

**理由**：用户明确指定配置文件放在部署目录内、名为 `config.json`。取值面刻意收窄到「缓存目录与容量上限」三项——这正是本 change 需要外部可调的部分（`cacheDir` 用于测试隔离与多实例分目录；两个上限用于收紧默认容量）。

**为什么不引入通用设置框架**：MCP 目前没有设置面，为三项取值搭一套配置框架属过度设计；JSON 文件 + 宽松解析已足够，且与 `next-settings.json`（部署目录内的 JSON 设置）的仓内既有形态一致。

**默认值**：单条目上限取 core 默认（1 GiB，`maintain.rs:29`），目录总量上限取 1 GiB——比 core 默认的 4 GiB 明显更紧，因为 MCP 侧缓存是纯派生数据（侧车索引），重建代价只是重新扫一次日志，而 MCP 的典型用法是短命进程、偶发访问大日志。

**解析策略**：先 `JSON.parse`，再逐字段校验类型与取值（字节数须为正整数）；任一字段非法则该字段回落默认值而非整份丢弃——避免一个手误让用户丢掉其它有效设置。文件本身无法解析时才整体回落。

## D3. 引擎维护入口以「可选符号」接入

**决策**：`binding.ts` 引入可选符号表——`logcore_startup_maintain` 绑定失败时不抛错、记为「不可用」，其余必需符号仍维持现有的构造期硬绑（缺一即整个 MCP 不可用）。

**理由**：MCP 与 `crates/` 独立分发（`openspec/notes/2026-12-05-OPEN-ISSUES-OWNERSHIP.md` O5、R2），`binding.ts` 当前在构造期硬绑 30+ 符号。若把维护入口也硬绑，任何未含该导出的旧 dll 会让 MCP **整体**不可用——为一个「可有可无」的清理能力付出整体不可用的代价不划算。笔记 §5 Q2 的偏向正是「乙：可选符号」。

**实现细节（已实测）**：koffi 的 `lib.func(definition)` 在**绑定期**即解析符号，缺失时抛 `Cannot find function '...' in shared library`（本机用 `logcore_no_such_symbol_xyz` 实测确认）。因此可选符号只需在绑定处 `try/catch`，捕获后置为 `null`；运行期调用前判空即可，无需额外的符号存在性探测 API。

**维护入口的调用面**：`logcore_startup_maintain(const char *request, _Out_ LogcoreStr *out_json)`，请求体 `{cacheDir, tempDir, entryLimitBytes?, dirLimitBytes?}`，返回 `{status, removedCorrupt, removedTempWrites, removedOrphans, skippedInUse, evicted, kept, freedBytes}`。与 C# 侧 `LogcoreMaintenance.BuildRequest` / `MaintainResult` 同构（`logcat-next/Next.Interop/LogcoreMaintenance.cs`），请求与响应形状直接照抄，不另立一套。

## D4. 维护的触发时机：首次数据访问前，一次性

**决策**：维护在**首次**数据访问（`list` 打开文档）时触发，且在打开动作之前完成；同进程至多一次。

**理由**：
- MCP 是 **stdio 短命进程**——每次会话是一个新进程。若照 `next` 的「进程启动即维护」，则每次拉起都做一次全目录扫描（实测 280 文件尚可，但日志规模上去后是纯开销），而 MCP 的典型会话往往根本不打开文件。
- 但**不能**放到「第一次写入缓存之后」：维护会删条目，若与打开并发，可能删掉正在用的侧车。放在打开之前既避免竞争，又保证「每次会话最多一次维护」。
- 与 `next/app-lifecycle` 的「首次源获取 SHALL 在启动维护结束之后才开始」是同一思路的 stdio 变体：MCP 没有界面可先呈现，便直接在获取路径内等待（等待发生在 `open` 内部，不冻结任何 UI）。

**为什么不在壳层启动时做**：`mcp/server-shell` 与 `mcp/log-access` 的既有契约要求「会话建立与自述工具 SHALL NOT 加载日志引擎」，而维护必须经引擎。放在首次数据访问内既满足该契约，又让维护与首次打开天然串行。

**失败处理**：维护失败（引擎报错、目录不可写、符号缺失）一律吞掉并记标准错误诊断，打开动作照常进行——MCP 的调用方是模型，一次工具调用失败就可能让模型放弃；维护是纯后台卫生，不值得让数据面失败。

## D5. 维护在引擎 worker 线程内执行

**决策**：维护走既有的 worker 消息通道（`engine.ts` → `engine-worker.ts` → `binding.ts`），不新增主线程 FFI 路径。

**理由**：`binding.ts` 头注明确「全部 FFI 调用收敛到单线程执行」——引擎的最近失败记录是线程本地存储，跨线程取错误必空。维护调用同样会经 `logcore_take_last_error` 取错误，必须与失败调用同线程。复用 worker 通道是唯一正确的做法。

## D6. 目录创建的时序

**决策**：维护在目录尚不存在时也能安全执行——core 侧 `maintain_cache` / `maintain_temp` 对 `NotFound` 直接返回（`maintain.rs:113-115`），无需 MCP 预先建目录；缓存目录由 core 在首次写入侧车时创建。

**理由**：避免 MCP 与 core 两侧都在管目录创建，出现「谁先建」的顺序耦合。

## D7. 诊断输出的形态

**决策**：维护结果与失败原因统一写标准错误，形态为单行结构化文本（含状态、各统计项、耗时），与 `index.ts` 现有的 `[logcat-mcp] starting, …` 诊断行同族。

**理由**：`mcp/server-shell` 契约规定标准输出只走协议消息、诊断一律走标准错误。维护统计需要可被排障读取，而 MCP 没有 GUI 侧的日志文件体系（`next` 有 `next-startup.log`，MCP 没有对应物），故只走标准错误，不在本 change 内新建日志文件。

## D8. 契约版本不变更

**决策**：`CONTRACT_VERSION` 保持 `0.2.0`。

**理由**：工具的名称、入参、产出形状、错误码取值与信封形态均未变更；新增能力对调用方不可见（不暴露为工具，只体现在磁盘落位与诊断输出）。按 `mcp/server-shell` 的契约版本规则（仅对不向后兼容的变更递增），此处不递增。

## D9. 测试口径

- **纯单元**（不需 dll）：存储根解析的三个分支（部署目录可写 / 不可写回退 / 临时目录恒在系统 temp）、配置文件的三种情形（缺失 / 合法 / 内容非法）、可选符号缺失时绑定不抛错且维护被跳过、容量上限取配置覆盖值。
- **引擎 e2e**（需真实 dll，门控口径同既有 e2e）：在临时缓存目录中预置「超单条目上限的条目」「损坏条目」「`.tmp-` 写入残留」，触发首次打开后断言三者被清理、统计项与释放字节数大于零；再断言重复打开不重复维护。
- **契约回归**：既有 184 条 MCP 用例全绿，无新增失败。

## D10. 不做的事（与 proposal 的非目标对应）

- 不改 `crates/`：core 侧维护原语已就位；「取消打开仍落盘完整侧车」的 core 侧泄漏属独立议题。
- 不做旧缓存迁移：用户已手工删除旧目录。
- 不把维护暴露为工具：属进程级内部行为。
- 不引入通用设置框架：见 D2。
