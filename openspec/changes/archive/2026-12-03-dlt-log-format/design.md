# Design

## Context

- 上位探索文档：`openspec/notes/DLT-FORMAT-AND-RUST.md`（格式事实、字段映射、历史决策合并版）。本文承接其待决项（K1–K9）的定稿，不重复格式事实。
- 契约接缝现状（2026-12-02 核对）：`format` 轴与 `columns[]` 下发机制已在 `descriptor.rs`（列集为单一静态常量）；`route` 仅三值（`LocalDirect` / `ProxySpool` / `DeviceStream`）；`warnings[]` 不存在；`format.rs::detect_unsupported_format` 已识别 DLT 魔数但仅用于拒收标签（`reject-unsupported-format` 已归档入规范）。
- 规范现状：主规范 `logcore/source-acquire` 的「不支持的格式拒绝」当前把 DLT 魔数判出直接拒收（`UNSUPPORTED_FORMAT` + `format=Dlt`）；本 change 把这条路径改为进入解码。
- FFI 与 panic 边界沿用已归档口径（逐导出 `catch_unwind`）；采集三连（capture-read / capture-promote / live-filter）不与本 change 交集：DLT 是文件源。

## Goals / Non-Goals

**Goals**

- DLT 两条通道（`.dlt` 解码、外部导出文本直读）进 core，走同一条索引路径。
- 契约面最小扩张：`route` 加一值、`warnings[]` 加一字段、错误码加一枚，其余复用。
- 解码器可独立测试（Rust 单测覆盖全部解析分支，不依赖宿主）。

**Non-Goals**

- 不做 FIBEX、不入 sidecar 缓存、不做时区换算、不做列配置、不扩 FFI 导出、不动 UI 与 MCP。
- 不支持非落盘形态的 DLT 裸流（无存储头的记录序列）；只支持「每条记录带存储头」的文件形态——若真实样本出现裸流形态，另行立项。

## Decisions

### D1 解码器落 `crates/core/src/format/dlt/`（K1 定稿：甲）

解码器为 core 内部模块：`format/dlt/mod.rs`（魔数判定与格式判出入口）+ 记录解析、resync、payload 分派子模块。理由：不新增 crate（版本协同与构建图为零收益成本）、不扩 FFI（宿主感知 DLT 的唯一途径是源描述）、解码与索引同侧无跨界。独立 crate（乙）留作未来协议膨胀时的重构出口，不在本期。C# 侧方案（丙）已随 Rust 方向作废。

### D2 `route = LocalDecode` 表「本地解码」，不区分解码对象来源（K2 定稿：甲）

route 轴语义为「core 本地执行解码」，解码对象（直读文件或暂存副本）由 core 内部记录，不出现在描述符。理由：channel（来源）与 route（执行方式）已由三轴正交契约分离，再增 route 值只会让两宿主的字段校验分叉。

### D3 DLT 不入 sidecar 缓存（K3 定稿：甲）

装载模式恒 `Progressive`。理由：入缓存需给 sidecar 字节格式加字段，触碰「sidecar 格式冻结」禁区须另立 change；且命中只省索引一段，解码一段仍在。首版收益为零成本为负，不做。

### D4 租约复用现取值集（K4 定稿：甲）

`LeaseKind` 现有 `None` / `Ephemeral`（实测代码），DLT 取 `Ephemeral`，与暂存产物同侧。不新增取值。

### D5 活性锁用 `windows-sys` `CreateFileW(share_mode = 0)`（K5 定稿：甲）

Rust `std::fs::OpenOptions` 在 Windows 恒全共享打开，无法表达「独占 = 有主」的既有语义；用 `CreateFileW` 显式 `share_mode(0)` 复刻 C# 现状口径（打得开 = 无主）。DLT 产物与暂存同根同机制。替代方案（Job Object / 命名互斥）语义更强但引入新的生命周期管理面，不取。**该项属静默错误风险，验证任务在 tasks 单列**（持锁进程存活时，另一进程维护必须跳过其产物）。

### D6 列集按格式组装；DLT 固定 4 数据列，不加 row（K6 定稿）

现状 `COLUMNS` 是静态 6 列常量（`time`/`level`/`pid`/`tid`/`tag`/`message`），与探索笔记建议的「logcat 7 列含 row」不一致——以代码现状为准，**不引入 `row` 数据列**（行序由宿主按结果集序号呈现，不是列数据）。改为 `fn columns_for(format) -> &'static [ColumnDef]`：

- logcat：现有 6 列原样，id 与顺序不变（跨版本稳定承诺不破坏）。
- DLT：`time` / `level` / `tag` / `message` 4 列，复用现有 id 与 `label_key`（宿主文案零新增），宽度由宿主按列 id 决定。

理由：pid/tid 在 DLT 语义中不存在而非「空值」，不发列让宿主表头天然正确；row 作为数据列会把行号写进导出与标记契约，收益为零。

### D7 `warnings[]` 元素形状 `{ code, count }`（K7 定稿：甲）

对象形状优于纯计数数组：新增警告码不需要改元素形状，且 code 可被宿主映射为文案。首版两码 `DLT_RECORD_SKIPPED` / `DLT_TRUNCATED`；非 DLT 源恒空数组。

### D8 错误码 `DLT_DECODE_FAILED`（K8 定稿：甲）

新增专属码，params 携带失败记录偏移；不复用 `UNSUPPORTED_FORMAT`（语义是「格式不支持」，DLT 首条失败是「格式受支持但内容损坏」）。首条失败同步/事件通道归属按获取契约既有分阶段口径执行。

### D9 时间语义复用 `Original`（K9 定稿：甲）

不新增「不换算时区」标志位。logcat 与 DLT 同为原值显示，语义共用一个取值成立；两通道时间字符串形态（`-` / `/`）的差异不统一（K12 默认项），不加规范化遍。

### D10 verbose 未覆盖参数类型降级为十六进制

参数类型覆盖 `STRG` / `SINT` / `UINT` / `FLOA` / `BOOL` / `RAWD`；未覆盖类型（如 `CDATA`、`ALIAS` 等极少见类型）按 raw 口径呈现十六进制并在该参数处如实降级，MUST NOT 因此判记录损坏。理由：与 non-verbose 的呈现口径一致，避免「认识一半就丢整条」。

### D11 resync 对齐目标与伪魔数

重同步从「当前记录起点之后」扫描下一个 `44 4C 54 01`，命中即对齐。payload 内恰好出现伪魔数会把坏记录后的部分数据误判为新记录起点——接受该残余风险：损坏文件的呈现已属尽力而为，跳过计数如实，不引入校验和（DLT 存储头无校验字段可依赖）。

### D12 解码与索引两遍 I/O，解码线程独立

解码产出规范文本（临时产物）后由既有装载路径二次读取建索引；解码在独立线程执行，页查询与描述读取走已发布快照（与采集装载同形的并发口径）。取消为原子标志，粒度不小于一条记录。

### D13 测试落点与合成样本

- Rust 单测为主体：合成 `.dlt` 生成器放 core 测试模块（已知答案覆盖六类参数、控制报文、non-verbose、层序组合、损坏与 resync、超长、空文件）；与既有 `sample_gen.rs`（采集样本）分立，不混用。
- 第三方真实样本不入库，经外部路径读取（ignored 用例）。
- 对拍在文本层：`crates/cli` 提供 `dump --format dlt`（与既有 CLI dump 同形），验收为字段级等价（消息数 + Time/Lv/Tag/Message 逐条），不要求与 dlt-viewer 逐字节一致。
- 外部导出文本夹具：按 dlt-viewer 2.31.0 实测形态固化样本字符串。

### D14 `format.rs` 入口改造

`detect_unsupported_format` 的「DLT → 拒收标签」路径删除，改为格式判定函数返回 `Option<Format>`（`Dlt` / `Binary` / 文本），拒收分支只保留 `Binary`；魔数判定位置保持在身份摘要与缓存查找之前（既有规范要求）。

### D15 外部导出文本在 plan 阶段以行首形态判定（D-a 定稿：甲）

外部导出文本是纯文本，魔数不命中；若 format 留 `Logcat`，骨架期列集错成 6 列且行解析必然错位。判定链在文本嗅探判为文本后追加一步轻量行首形态匹配（可选数字索引 + 斜杠日期），命中 → `format = Dlt`、`route = LocalDirect`。替代方案：装载期更新 format（破坏「静态字段受理即终值」契约）、format 留 Logcat（列解析不可行），均不取。匹配实现为对样本首行的模式判定，成本可忽略。

### D16 单条长度上限为编译期常量（D-b 定稿：甲）

上限常量取 1 MiB，不进配置快照（与采集推入上限同形：保护值不是用户偏好）。**诚实披露**：v1 记录的标准头 `len` 为 u16，单条物理上限约 64 KiB + 头部，故 `DLT_TRUNCATED` 在 v1 实际不可达——该警告码保留为格式演进的防御位（后续版本位宽变化或解析器扩展时生效），e2e 不可达如实记录，上限判定逻辑以单测直测。

## Risks / Trade-offs

- [活性锁独占语义在 Rust 失效 → 维护误删活产物（静默）] → D5 用 `share_mode(0)` 复刻；tasks 单列双进程验证用例。
- [规范文本体积大于二进制源（约 1.5–3×）] → commit 前按源大小 ×1.5 预检磁盘（K11 默认项），不足报错不自动清理；实施期给实测估算值。
- [伪魔数导致损坏文件部分误读] → D11 接受，计数如实。
- [无样本的 `app_trace` / `nw_trace` 行为未验证] → K10 默认项：spec 已标待样本验证，解析按字段定义实现，样本到位后补用例。
- [dlt-viewer 其他版本导出形态漂移] → 锁定 2.31.0 实测形态为契约基准；其他版本不承诺。
- [`warnings[]` 与身份复核等骨架更新并发] → 沿用描述快照口径（快照原子替换），无新机制。

## Migration Plan

单 exe 内增量能力：无存量数据迁移。`.dlt` 与外部导出文本此前被拒收（`UNSUPPORTED_FORMAT`），本 change 后可用——行为变化对用户是纯增量。回滚 = 还原二进制即可（无格式、无缓存、无 sidecar 兼容负担；DLT 不入缓存是刻意为之）。

## Open Questions

- 存储头时间与 TMSP 同时存在时列 Time 取存储头（已按笔记定）；仅 TMSP 可用（无存储头的变体）不在本期范围，出现样本再议。
- DLT 文档的崩溃角标：DLT 文本命中 `SIG` 关键词即按既有崩溃扫描口径打标，与 logcat 行为一致；是否需要 DLT 专属崩溃判定模式，等真实样本使用反馈。
