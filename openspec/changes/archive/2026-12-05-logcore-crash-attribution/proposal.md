# Proposal

## Why

崩溃摘要的判据与归属存在两处已知错误，且都会被下游放大：

- `signal` 关键字区分大小写，`SIGNAL` / `Signal` 等写法整类漏判，native 与 tombstone 崩溃不产生任何摘要。
- 崩溃类别由「头行 + 后 3 行窗口」整体判定：窗口内其它行的标记会外溢到头行（例如 SIGSEGV 头行被判成 ANR），tombstone 头行与其块内 signal 行还各产出一条摘要（同一次崩溃出现两种类别）。

`crashKinds` 过滤、MCP 崩溃统计与宿主崩溃角标都消费这份数据；判据与归属不可信时，统计和过滤结果会带着漏判与错类一起输出。

## What Changes

- **判据大小写**：`signal` 关键字与白名单信号名按 ASCII 大小写不敏感匹配；`SIGNAL` / `Signal` 等写法与全小写写法均识别为 native 崩溃。
- **类别归属**：崩溃类别只由崩溃头行自身的标记决定；前瞻窗口只用于补全异常类型、包名与信号名，MUST NOT 改变类别，也 MUST NOT 把摘要转移到窗口内其它行。
- **Tombstone 块去重**：`*** *** ***` 头行与其前瞻窗口内的 signal 行视为同一次崩溃，只在头行产出一条 tombstone 摘要；该 signal 行不再单独产出 native 摘要。
- **侧车缓存失效**：崩溃表语义变化后，提升侧车格式版本，旧缓存按版本不识别处理并重建，避免旧错误归属在已缓存文件上继续生效。
- **缓存版本口径澄清**：把主规范「旧缓存 MUST 可直接复用」限定在同一格式版本内，并明确派生语义变更可递增版本、旧版本按未命中处理。
- **测试与样本**：更新 `crash_sample` 与生成样本的预期（tombstone 块由 2 条改为 1 条），补充大小写变体、类别不外溢、tombstone 单条与 ANR/Java 头行归属用例。

### 范围

- 仅改 Rust core 的崩溃判定与归属，以及为其服务的测试、样本生成预期与侧车格式版本。
- 现行四类崩溃的判据形态（Java / Native / ANR / Tombstone）与类别编码 `0`–`3` 保持不变。

### 非目标（Out of Scope）

- 崩溃类别枚举化（`u8` → 类型，R7/O8）。
- 采集期崩溃条件下推与延迟定稿回补（R3）。
- 聚合原语、崩溃清单直出（R4）。
- MCP / next / viewer 的行为改动；本 change 不新增或删除 ABI 导出。
- 旧 WinForms 壳自研 `CrashExtractor` 的同源判据缺陷不在本 change 修复，另立 change / backlog；修复后 core 与旧壳的判据将暂时分叉，core 注释不再声称与旧壳对齐。
- Java / ANR 判据重写、时间区间过滤、DLT 字段扩展。
- 真实 Tombstone 块中 signal 行常位于块头 3 行之后；本 change 不放宽该搜索窗口，另立 backlog。
- 其它关键字（`FATAL EXCEPTION`、`ANR in `、`*** *** ***`）的大小写放宽。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `logcore/paging`：新增「崩溃头判定」「崩溃判据大小写」「崩溃块归属」要求——判据关键字与信号名的大小写口径、类别只由头行自身标记决定、tombstone 块只产出一条摘要；修改「崩溃摘要字段」——明确摘要只归属头行，同一崩溃块内其余行不携带摘要，并并入在途 `logcore-crash-kind-inheritance` 的「宿主未同步新增类别」表述。
- `logcore/source-acquire`：澄清缓存格式版本口径——字节布局保持稳定、同一版本内旧缓存可直接复用；派生语义（如崩溃判定）变更时格式版本递增，旧版本条目按「版本不符视为未命中」处理，不属于可直接复用范围。

## Impact

- **代码**：`crates/core/src/crash.rs`（判据）、`crates/core/src/segment.rs`（头行归属与 tombstone 块内 signal 行抑制）、`crates/core/src/sidecar.rs`（侧车格式版本）、`crates/core/src/sample_gen.rs`（生成样本的崩溃事件预期）。
- **测试**：`crash.rs`、`segment.rs`、`parse.rs`、`source_tests.rs`（`crash_sample` 期望、生成样本崩溃数、采集崩溃摘要用例）。
- **API / ABI**：页字段、类别编码与导出符号均不变；无新增或删除 ABI 导出。
- **兼容性**：侧车格式版本提升后旧缓存失效并重建，属一次性装载成本；行号、列值与页契约不变。旧缓存文件由既有版本校验与维护淘汰处理，不新增清理逻辑。
- **对外描述面**：README 与 MCP 工具描述不描述崩溃归属语义，预计无需改；需核查并同步 `crash.rs` 模块注释、`sample_gen.rs` 注释中「Tombstone 块产出 2 个事件」等与行为相关的说明，避免注释漂移。
- **下游依赖**：`mcp-crash-stats` 的统计准确性以本 change 为前提；`crashKinds` 过滤结果随判据修正自动受益，无需改动过滤契约。
