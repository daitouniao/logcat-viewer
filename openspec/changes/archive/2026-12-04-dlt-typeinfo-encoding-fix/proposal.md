# Proposal

## Why

真实 `.dlt` 样本（247 条 verbose 记录）解码后 payload 全部降级为十六进制，而内容明确是 ASCII 文本。根因是解码器与合成器共用一套**自造的 TypeInfo 编码**（按 `(ti >> 8) & 0x0F` 取 nibble，1=STRG、2=SINT…），而 AUTOSAR 官方 TypeInfo 是**独立位标志**（STRG=0x200、SINT=0x20 等）。两端自洽导致合成样本全绿、真实样本全错；该缺陷自 `dlt-log-format` 归档起就存在，只是当时真实样本验证被跳过。

## What Changes

- **解码器** verbose 参数分派改用官方 TypeInfo 位标志：`STRG=0x200`、`RAWD=0x400`、`BOOL=0x10`、`SINT=0x20`、`UINT=0x40`、`FLOA=0x80`；定长类型的位宽取 `TYPE(0x0F)` 低四位（1/2/3/4/5 → 1/2/4/8/16 字节）。
- **合成器**（仅测试支撑）六类参数的 TypeInfo 改用同一官方编码。
- **STRG 输出**剥除末尾 NUL：真实样本的字符串长度包含终止符，正文末尾会带一个字面 NUL。
- **测试**：内嵌真实样本首条记录（144 字节）做逐字符断言；更新受编码变化影响的三处断言；新增官方编码布局断言。
- **文档**：同步 `docs/TESTING.md` 的 Rust 用例数与变更记录。

**非目标（out of scope）**：

- 不修 SINT / FLOA 在 MSBF 记录下忽略端序的独立缺陷（另记 bug）。
- 不做 FIBEX 驱动的 non-verbose 全解析。
- 不改 `ARAY` / `VARI` / `FIXP` / `STRU` 等未覆盖类型的降级口径（保持 hex 输出并在该参数处停止）。
- 不改控制消息 / non-verbose 的分派与呈现。
- 不把第三方真实样本 `testdata/1.dlt` 入库（沿用归档设计「真实样本不入库」）。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `logcore/dlt-decode`：「payload 分派与级别映射」需求细化——verbose 参数按 AUTOSAR 官方 TypeInfo 类型位识别并产出参数文本；STRG 尾部 NUL 剥除；未识别类型按十六进制降级且不判损坏。

## Impact

- 代码：`crates/core/src/format/dlt/decode.rs`（类型分派与 TYLE 取值）、`gen.rs`（六类参数编码，仅测试支撑）、`tests.rs`（被影响的断言与新增用例）。
- 测试数字：`docs/TESTING.md` §6 的 Rust 用例数需按实际增量更新（规则：用例数一变即更新）。
- 对外描述面核查：README 当前不含 DLT 能力描述与测试数字，无需改动；`decode.rs` / `gen.rs` 中描述「位数在 TypeInfo bits 12-15」的过时注释需随改动修正；`crates/core/examples/dlt_probe.rs` 为未入库的本地探针，不纳入本次交付。
- 无公开 API、数据模型、依赖或配置变更；C# / Next / MCP 用例数不受影响。
