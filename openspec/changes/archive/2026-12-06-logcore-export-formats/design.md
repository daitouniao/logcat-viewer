# Design

## Context

见 `proposal.md` 的 Why。现状事实：

- `crates/core/src/export.rs` 的 `begin` 只接收路径与覆盖标志；`run_export` 按结果集分块读原文、按源编码归一并写入 `text + '\n'`，完成事件字节数为写入字节数。
- 行记录与列值材料已存在：`page.rs` 的 `page_rows_for` 可装配 `PageRow`（级别、pid/tid、tag、消息偏移、DLT 列），`PageEntry::with_text` 用 `parse::time_range` 计算时间戳区间；分页读取与查询导出共用同一装载快照。
- `descriptor.rs` 的列集按格式声明稳定标识：logcat 六列、DLT 十一列。
- `crates/core/Cargo.toml` 已有 `serde_json`，尚无 CSV 与压缩依赖。
- C ABI 的 `logcore_query_export(query, path, overwrite, out_job)` 为四参数硬绑；MCP 与 next 当前均按该签名调用。
- 既有导出契约只在文件源查询结果集上工作；采集查询仍被拒绝。

## Goals / Non-Goals

**Goals:**

- 在 core 内提供 `Text`（默认）/ `Csv` / `Json` 三种导出形态、列选择与可选 gzip，保持原子写盘、快照、进度、取消与错误口径。
- 旧宿主不改代码即保持现有文本输出。

**Non-Goals:**

- 不修改 MCP 与 next 的调用面与 UI。
- 不改变采集查询导出的拒绝口径。
- 不改变分页行记录、布局版本与文本默认输出的字节内容。

## Decisions

### D1 保留旧导出入口，新增带选项入口

现有 `logcore_query_export` 保持四参数与默认文本语义不变；新增 `logcore_query_export_with_options(query, request_json, out_job)`，请求 JSON 含 `path`、`overwrite`、`format`、`columns`、`gzip`，缺省值等价于旧入口。ABI 能力集增加 `exportFormats`，ABI 兼容版本不递增。

理由：改旧签名会让现有硬绑宿主在旧 dll 上整体不可用；新增入口让新宿主按能力探测逐步接入，旧宿主零改动。

替代方案：给旧导出追加参数（破坏 ABI）；让宿主自行格式化（重复实现、丢失原子写盘与进度语义）。均不采用。

### D2 格式取值与 JSON 形态

格式取 `"Text"` / `"Csv"` / `"Json"`，大小写敏感；`Json` 定义为 JSON Lines（每行一个对象），不是外层数组。

理由：导出是流式写盘，JSON Lines 无需回填括号或逗号，取消与失败时更容易保证「不产生部分产物」；同时便于 gzip 与逐行消费。

替代方案：JSON 数组（需要额外状态与结束括号，流式失败处理更复杂）。不采用。

### D3 列选择口径

- 缺省为该源格式的全部声明列，顺序与声明一致。
- 显式选择必须是声明列标识的有序子集；未知、重复、空集合按参数错误拒绝，`field = "columns"`。
- `Text` 格式携带列选择按参数错误拒绝，`field = "columns"`。
- 消息列取 `raw[moff..]` 的完整正文（`moff` 位于归一文本坐标系），不套用 MCP 分页的截断；时间列取 `parse::time_range` 的区间文本。
- 缺失值统一在列值装配处归一：进程号/线程号为 `-1`、级别为 `0`、`time_range` 为空区间时，CSV 写空字段、JSON 写 `null`，哨兵不外泄。

理由：列标识已在 `source-acquire` 冻结为跨版本稳定，复用声明列可避免宿主与 core 各维护一套列名。结构化导出需要完整正文，截断口径只属于分页展示。

### D4 结构化行值的装配复用分页路径

结构化导出按结果集分块（沿用现有 `CHUNK_BYTES` 分段）调用 `page_rows_for` 与导出既有分块读取，得到 `PageEntry` 后按所选列写 CSV/JSON。缺失值口径见 D3。数值列（`level`、`pid`、`tid`、`session`、`mcnt`、`noar`）写数值，其余写字符串。

理由：崩溃摘要、标记状态、GBK 归一、DLT 字段与分页读取共用同一实现，避免结构化导出另起一套解析而漂移。

### D5 CSV 写出规则

手写最小 CSV 编码：逗号分隔、LF 行尾、UTF-8 无 BOM；字段含逗号、双引号、CR 或 LF 时用双引号包裹，内部双引号双写；首行为所选列标识表头；空结果集只写表头。

理由：规则简单且可完全测试，避免为一个输出格式引入新依赖；RFC 4180 子集足以覆盖日志正文。

### D6 gzip 在 core 写盘链路内完成

引入 `flate2`（纯 Rust 后端），在 `BufWriter` 与文件之间插入一层计数写入器，gzip 编码器写向 `BufWriter`；全部写完后先 `finish` 压缩流、再 `sync_all`、最后原子替换。完成事件字节数取目标文件最终大小（压缩后）。警示阈值比较计数写入器累计的压缩后字节。

理由：所有宿主共享同一压缩语义，原子性与取消行为不分叉；纯 Rust 后端避免新增本机库依赖。

### D7 校验在受理线程完成

格式取值、列选择合法性、gzip 类型在 `begin_with_options` 受理阶段同步校验；失败返回参数错误并指明字段，不创建作业、不产生临时文件。目标路径守卫沿用现有逻辑。

### D8 空结果集口径按格式区分

`Text`：零字节；`Csv`：仅表头行；`Json`：零字节；gzip 时分别对上述内容压缩。完成事件行数为 0。

### D9 JSON 对象键顺序

为满足「键顺序与列选择一致」，为 `serde_json` 启用 `preserve_order` 特性（引入 indexmap 作为传递依赖），JSON Lines 仍用紧凑序列化。

理由：默认对象按字典序输出，会与列选择顺序冲突；开启特性后对象保序且序列化路径不变。替代方案：手写 JSON 行（需自管字符串转义与数字格式，易漂移）不采用。

## Risks / Trade-offs

- [哨兵与缺失混淆] → 统一在列值装配处映射（D3），并补「未知元数据按缺失输出」用例。
- [JSON 键顺序回退] → 启用 `preserve_order` 并补键顺序断言。
- [结构化值口径与分页漂移] → 复用 `page_rows_for` + `with_text`，并补「结构化列值与分页同行一致」用例。
- [CSV 转义遗漏] → 针对逗号、双引号、换行、空字段逐一断言；对解析后的字段做回读比对。
- [gzip 字节数与进度口径混淆] → 完成事件与警示统一使用压缩后字节；补解压对拍用例。
- [新增 crate 拉取失败] → `flate2` 与 indexmap 不在现有 `Cargo.lock`，apply 首次构建前先确认注册表可达（`cargo fetch`）。
- [旧宿主误用新参数] → 旧入口不解析新参数；新入口按能力标识可选接入。
- [结构化导出内存放大] → 继续按 `CHUNK_BYTES` 分块装配与写出，不一次性持有整个结果集。

## Migration Plan

1. 先发引擎：新增导出入口与 `exportFormats` 能力标识；旧入口行为不变。
2. 消费方后续按需接入：MCP 与 next 各自立 change，通过能力探测调用新入口。
3. 回滚：回退引擎即恢复旧行为；旧宿主不依赖新入口。

## Open Questions

无。
