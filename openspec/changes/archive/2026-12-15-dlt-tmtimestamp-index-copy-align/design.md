# Design — dlt-tmtimestamp-index-copy-align

## Context

规范口径见 proposal。实现现状的关键事实（explore 已取证）：

- tm 字段在生成侧（`gen.rs::record`）按 **大端** 写入 extra 段（WEID/WSID/WTMS 三个可选字段，htyp bit2/3/4 控制存在），解码侧 `extra_bytes()` 只用位算偏移、值丢弃。tm 读取须用 `u32::from_be_bytes`，与生成/官方规范对称。
- 行数值时间戳现有链路：`decode.rs` 行首时间（存储头 UTC 展开）→ 文本解析 `head_timestamp_numeric` 反算 epoch 秒 → sidecar `ts_secs`/`ts_micros` → 页布局 v3 行尾两字段 → 宿主/MCP。本 change 把这条链路的 DLT 二进制源改为 tm 直读；文本解析侧的反算函数仍被时间区间过滤（按行首文本）使用，不删除。
- 侧车与页为临时产物 / 内存数据，无跨版本持久化兼容负担；页版本不符按读取失败的契约已有。
- 复制两条链路现分别为 `CopyTextBuilder`（整行 Raw）与 `TableCopyBuilder`（制表符 + 可见列 + 行号）；`RowText` 另被完整记录窗口上下文与崩溃行还原复用。

## Goals / Non-Goals

**Goals:**

- DLT 二进制源的相对时间戳（tm）全链路打通：解码 → 侧车 → 页 v4 → 宿主呈现与 MCP 行字段。
- 呈现层序号统一 0 基，与分页/MCP/标记存储的既有 0 基序号对齐。
- 复制单链路化：一处拼装函数，Ctrl+C 与右键菜单同口径。
- 条件框焦点判定与隧道绑定共用同一集合，消除漏框类缺陷的复发面。

**Non-Goals:**

- 不改「时间」列、行首时间、时间区间过滤、聚合、标记存储的任何语义。
- 不动外部导出文本通道的时间戳折算口径。
- 不为 tm 做 UTC/本地或格式切换设置。

## Decisions

**D1 tm 原值下发、换算归宿主/MCP。**
核心只随行下发 tm 计数（u32）+ 存在标志，`分:秒.百分秒` 换算在 C# 宿主与 MCP 各自实现（同一公式：分 = tm/600000，秒 = ⌊tm/10000⌋ % 60，百分秒 = ⌊(tm%10000)/100⌋；1 百分秒 = 100 计数）。
理由：core 保持「下发原值、不做展示加工」的既有分层（列值均为原值，形态归宿主）；两端口径一致靠同公式 + 双端断言测试锁定。备选「core 直接换算成字符串」被否：MCP 消费者需要可计算的形态，且 core 不该承担展示格式。

**D2 tm 字节序按大端，探针背书。**
读取 `u32::from_be_bytes`，与生成侧 `to_be_bytes`、官方 DLT 规范的 extra 网络字节序一致。落实现前先跑真实 msin 文件探针（explore 已核对生成侧；真实文件由用户提供），双向测试锁定。

**D3 侧车字段追加、二进制源清零数值时间戳、页布局零步长变更。**
`DltMeta` 的 `ts_secs`/`ts_micros` 保留（外部导出文本源的时间戳列仍取 UTC 折算值，其契约未变），新增 `tms: Vec<u32>` + `has_tm: Vec<bool>`。二进制 DLT 解码源在装载收尾把 ts 两字段清零、填 tm 字段对——core 层面落实「MUST NOT 折算补值」；宿主/MCP 判序：有 tm → `分:秒.百分秒`，否则 ts 非零 → `秒.微秒`（外部文本），否则空。tm 随解码旁路传递：解码器逐行附带 tm，解码装载在内存收集（解码与索引同函数完成，无新临时产物），索引后按行序注入 DltMeta；行数不齐时防御性跳过注入。页 v4：**行记录步长保持 96 字节**——tm u32 落在 v3 的 4 字节填充槽（rec[92..96]），存在标志用行标志字节 bit3（bit0-2 已占用）；版本号升至 4 保证新旧宿主不互读。旧 WinForms 壳解析页不校验版本、不读该槽位与 bit3，结构上天然兼容，无需改动。

**D4 复制单链路。**
`CopySelectionCoreAsync` 不再区分 asTable：Ctrl+C、右键「复制」统一走可见列拼装（分隔符 `;`、行首 0 基序号）。`CopyTextBuilder::RowText` 保留——崩溃行还原完整原文与完整记录窗口仍用。`CopyTextBuilder::Build`（整行拼装）删除。理由：两条链路产物相同后保留两条代码路径只增加漂移面。

**D5 焦点判定与绑定共用框集合。**
把构造时遍历的 13 个条件输入框数组提升为字段（如 `IReadOnlyList<TextBox> _conditionBoxes`），`IsFilterControlFocused` 改为对该集合求 `IsKeyboardFocusWithin` 任一真。理由：根因是两处框清单各自维护导致 dlt-columns-redefine 新增框时焦点判定漏更；单一数据源消除该类缺陷。备选「逐框补进判定函数」被否：下次加框还会漏。

**D6 序号 0 基只动呈现函数。**
`CrashPaint.NumberLabel`（`● ` + ord）与复制拼装、详情窗口标题统一显示 ord 原值。标记、过滤、MCP 的源文件行号语义（0 基 ord）不变，因此标记持久化、导航、跨视图定位零改动。

## Risks / Trade-offs

- [tm 字节序或语义与真实文件不符] → 实施首个任务即跑真实 msin 探针（含 WTMS 置位与未置位两类记录），与官方 dlt-viewer 截图对照；不符时停在 tasks 并回报，不擅自改口径。
- [显示精度 0.1ms → 百分秒，损失两位] → 用户指定口径（`mm:ss.ff`），接受；v4 行字段保留 tm 原值，未来需要更高精度无需再动引擎。
- [分超 59 的 `分:秒.百分秒` 形态与直觉的 `HH:MM:SS` 不同] → 与官方查看器 Timestamp 列同源同形（相对秒数风格），任务中以其为对照基准。
- [MCP 描述漂移]（`rows`/`context`/`list` 描述里的 timestamp 文案）→ 按 AGENTS.md §2.7 以显式断言固化进部署冒烟与测试。
- [合并菜单后「复制原始文本」入口消失，依赖整行原文复制的用户失去入口] → 完整记录窗口仍提供整行规范文本查看与复制路径（其窗口行为契约不变）；proposal 已列非目标。

## Migration Plan

无持久化迁移：侧车与页均为临时产物/内存数据，旧版本页按既有「版本不符按读取失败」处理。mcp 变更按 AGENTS.md §2.7 在 apply 收口后部署（备份 `dist.bak-YYYYMMDD` → 同步 dist → 冒烟含描述断言）；引擎改动同步 `vendor/logcore.dll` 并注明 profile。

## Open Questions

（无——tm 字节序由 D2 探针任务在实现初期取证，属任务而非悬决口径。）
