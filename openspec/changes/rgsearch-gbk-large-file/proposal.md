# Proposal: rgsearch-gbk-large-file

## Why

实测（2026-12-26，debug 引擎 dll，本机探针）发现：真实 **GBK 编码的 6.9 MB 日志**未被 `rgsearch` 的编码探测转码——

- 命中项不携带 `encoding` 字段（按 `logcore/raw-search` 口径，探测转码命中的文件应标注 `GBK`）；
- 命中文本与上下文行均为 lossy 乱码（U+FFFD 形态）；
- 以中文模式（`中文日志内容`）搜索命中 0 条，说明扫描的是原始字节而非解码后的文本。

同一引擎对小的非 UTF-8 文件既有转码能力（既有用例覆盖），因此这是**大文件路径上的缺陷或探测判据遗漏**，会让中文 GBK 日志的检索结果不可用。本机未定位到具体分支（见 design 的两个候选根因），需先取证再修。

## What Changes

- 定位 `rgsearch` 在「探测命中但整读转码失败」与「探测未命中」两条分支上的实际走向（Rust 侧插桩取证）。
- 按取证结论修复，使 GBK（及同类 GBK 兼容编码）大文件在探测口径内与 UTF-8 文件同口径可检索：中文模式能命中、命中携带编码标注、正文不是乱码。
- 补齐大文件路径的自动化用例（既有的编码用例未覆盖大文件分支）。

（具体行为契约待定位后确定：若根因为实现与既有 `logcore/raw-search`《二进制与编码口径》不符，则本 change 只补测试与修复；若判据本身需要修订，再补 spec delta。）

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `logcore/raw-search`：编码探测/转码口径在大文件上的适用性（在定位后按需补 delta；当前不改契约文本）。

## Impact

- 代码：预计 `crates/core/src/raw_search.rs`（`probe_is_gbk` / `gbk_transcoded` / 探测上限分支）；若判据调整，可能牵动 `mcp` 侧描述中「非 UTF-8 文件探测转码后命中标注来源编码」的披露。
- 测试：Rust 侧大文件（> 探测头 64 KB、跨越整读转码路径）用例；`mcp` e2e 用例。
- 风险：`gbk_transcoded` 是**整读**路径，大文件下内存开销显著（6.9 MB 文件即整读）；修复时须评估是否按下限退化或改成流式转码，避免大文件内存放大。
- 不做：不改「非 BOM 非 UTF-8」探测为全量编码嗅探；不引入新依赖。
