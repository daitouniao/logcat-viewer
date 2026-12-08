# Design — DLT 解码诊断日志

## Context

DLT 解码器（`crates/core/src/format/dlt/decode.rs`）在十余个失败点全部坍缩为 `DecodeStats` 两个计数，经 `source.rs::build_warnings` 变成最多两条聚合警告。core 无任何日志设施（无 `tracing`/`log` 依赖）。临时目录产物命名与回收已有成熟模式：专属前缀 + 锁标记 + maintain 按前缀识别无主产物回收（`maintain.rs`，`logcat_spool_` / `logcat_live_` / `logcat_dlt_` / `logcat_zsrc_` 四前缀，无锁标记即回收，`startup_maintain` 在宿主启动时执行）。探索结论与用户拍板：诊断通道走临时目录文件（方案 C），警告细分码顺带升级（方案 A），默认只记结构层 + 头部 hex，payload 快照可配默认关，限流前 ~100 条记全量。

## Goals / Non-Goals

**Goals**
- 失败事件可带回家：诊断文件活过源关闭与会话结束，下次启动被 maintain 清（与采集文件同生命周期模型）。
- 细分原因码 + 字节偏移 + 头部快照，足以远程定位失败原因与位置。
- 零 ABI 变更：警告沿用既有 `warnings[]` 通道，诊断走文件。

**Non-Goals**
- 不做宿主可调的诊断等级/开关面板（payload 快照长度之外不引入新配置面）。
- 不做 UI 实时诊断面板（next 接入诊断文件查看归后续宿主 change）。
- 不做 MCP 侧诊断文件读取工具（文件在采集现场，不走 MCP 带出）。
- 不改聚合口径两码的计数语义与错误码。

## Decisions

### D1 诊断通道 = 临时目录文件，不走 warnings-only 或 FFI 事件流

三选一：仅扩 warnings（无定位能力，否）；FFI sink/事件流（动 ABI 面，next/MCP 双宿主接入成本高，本期否）；临时目录文件（零 FFI、沿 spool 模式、文件天然可带走）。选第三。诊断文件落在配置快照的临时目录（与解码产物同目录），命名 `logcat_dtdiag_<纯数字>`（无扩展名，与 `logcat_dlt_` / `logcat_zsrc_` 风格一致；不取 `logcat_dlt_diag_` 是为避免与 `is_dlt_name` 的「前缀+纯数字」判定规则混淆，maintain 需新增独立前缀识别）。

### D2 诊断文件生命周期 = 无锁标记的孤儿模型，不领租约

诊断文件**不创建锁标记**：源关闭、取消、失败收尾的产物清理只回收持锁产物，诊断文件天然存活；maintain 沿既有「前缀识别 + 无锁标记即回收」口径将其纳入回收（`maintain_temp` 增加前缀分支，进 `removed_orphans` 口径）。与采集文件（`logcat_live_*.log`）生命周期模型完全一致——活过会话、下次启动 `startup_maintain` 清除，用户须在下次启动前拷走。**替代方案否决**：领租约（关闭即删，违背带回家目标）；maintain 加年龄宽限（发明新模式，且采集文件同样是无条件回收，不为诊断文件单独开例外）。

### D3 细分原因码：`DLT_SKIP_*` 线格式家族，只追加

沿用 `descriptor::WARNING_CODES`「新增只追加」模式，新增码值统一 `DLT_SKIP_` 前缀（与聚合码 `DLT_RECORD_SKIPPED` / `DLT_TRUNCATED` 区分语义层级）。首版清单（对应 `decode.rs` 失败点编号 [1]~[10]）：

| 线格式码 | 失败点 | 聚合归属 |
|---|---|---|
| `DLT_SKIP_MAGIC` | [1] 魔数不匹配 | corrupt |
| `DLT_SKIP_LEN_MIN` | [2] len < 最小合法值 | corrupt |
| `DLT_SKIP_LEN_MAX` | [3] len > 单条上限 | truncated |
| `DLT_SKIP_EOF_RESIDUE` | [4] EOF 残余不足一条 | corrupt |
| `DLT_SKIP_LAYER` | [5][6][7] 层序校验失败（版本/UEH 越界/长度不符） | corrupt |
| `DLT_SKIP_CONTROL_LEN` | [8] 控制消息 payload 不足 | corrupt |
| `DLT_SKIP_NONVERBOSE_LEN` | [9] non-verbose payload 不足 | corrupt |
| `DLT_SKIP_PARAM_TYPE` | verbose 无基本类型位命中 | corrupt |
| `DLT_SKIP_PARAM_TYLE` | TYLE 宽度声明非法 | corrupt |
| `DLT_SKIP_PARAM_SHORT` | 参数数据/附加字段字节不足 | corrupt |
| `DLT_SKIP_PARAM_NOAR` | Noar 声明个数超出实际 | corrupt |

`parse_verbose_params` 返回 `Option<()>` 无法承载原因——改为携带原因的内部枚举（失败点一处一码），聚合归属在 `decode_record` 出口映射回 Skip::Corrupt / Skip::Truncated。层序三子类合并为一码是取舍：偏移 + 头部快照已足以人工判别是哪个子类，码粒度再细会放大 warnings[] 条目数与宿主文案映射面，收益不成比例。

### D4 偏移与快照：解码器感知绝对偏移，快照取自内存缓冲

`DltDecoder::feed` 增加块基偏移参数（装载循环顺序读文件，天然可得），缓冲内偏移相加得绝对偏移。**偏移锚定解码对象**（评审决策）：直读 `.dlt` 时即源文件偏移；经代理暂存、压缩 entry 暂存或 gzip+DLT 直解时为对应暂存副本/解压流内偏移——压缩场景无法映射回用户源文件，不承诺映射，由诊断文件元数据头标识解码对象供人工换算。头部快照直接取自解码缓冲（失败时该记录的字节已在内存），不需要回读文件。存储头（16B）+ 标准头（4B）= 20 字节快照；不足 20 字节时按实际可得记并显式标注截断。结构字段从快照字节内解析（声明长度、htyp、ECU、消息计数），不可读字段以 `-` 占位。

### D5 payload 快照长度走既有打开选项

沿 `options.encoding` / `options.temp_dir` 模式，打开选项新增可选字段 `dlt_payload_snapshot`（缺省 0 = 关）。0 或缺省时诊断事件不含 payload；正值时按 min(配置值, 该记录 payload 可得字节) 截取记 hex。不进配置快照、不进 ABI 常量。

### D6 限流与收尾：常量限额 + 汇总段

`DETAIL_LIMIT: usize = 100` 编译期常量（沿 `MAX_RECORD_BYTES` 模式，不进配置）。诊断文件为顺序追加的行式 UTF-8 文本：**元数据头**（1~2 行：格式版本、解码对象标识、生成时间——评审决策：带回家分析时多文件必须能对号）+ 事件段（每行一条 JSON 事件，含 offset/reason/结构字段/头快照[/payload 快照]）+ 收尾汇总段（总行数、按细分码分桶计数、聚合两码合计、各桶首次偏移）。收尾路径覆盖三条出口：正常完成、终态失败（首条失败不打开也要留诊断文件——这正是最需要诊断的场景）、取消（取消前已记录的事件与汇总照写，与正常收尾同口径）。

### D7 终态错误详情附诊断文件路径（评审决策）

首条失败不打开时错误 detail 新增诊断文件路径字段（沿 `DLT_DECODE_FAILED` 已带 `offset` 字段的 detail 键值模式）——「带回家」闭环的最后一环是知道文件在哪。该字段只进错误详情，不进源描述符，与「解码产物路径 MUST NOT 出现在显示路径」约束不冲突；宿主展示与否由宿主自决（next 本期不接 UI，仅保证字段可达）。

## Risks / Trade-offs

- [下次启动 maintain 清掉诊断文件，用户没拷走就丢了] → 与采集文件同一模型，行为可预期；汇总段行数极少，实际占用小；如现场需要留存，宿主侧后续可在 UI 提示诊断文件路径（非本期）。
- [诊断事件把 ECU/APID 等结构字段写盘，结构信息也属敏感] → 结构字段是协议头元数据，不含用户日志内容；payload 默认关闭，头部 hex 固定 20 字节协议头。风险已由隐私分档控制在可接受面。
- [每失败事件一次格式化+写盘，百万级损坏文件可能拖慢解码] → 限额 100 条全量细节后只累加计数器，写盘量有上界；分桶累加为内存操作。
- [warnings[] 条目数随细分码增多，宿主未知码无文案] → 只追加 + next 映射处核查未知码回退（tasks 显式核查项）；未知码回退到通用文案即不阻塞。

## Migration Plan

纯 additive：聚合码语义、错误码、ABI 面不变；宿主不改也兼容（新警告码按未知码回退）。回滚 = 关闭诊断写入点即可，诊断文件残留由 maintain 顺手回收。

## Open Questions

无。payload 快照选项字段名与 warnings 细分码线格式值在 tasks 首批落定（属实现命名，不影响契约）。
