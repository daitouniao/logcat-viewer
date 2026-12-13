# Proposal: dlt-msin-bitwidth-ecu-weid

## Why

真实样本（mobi-sens-queue.dlt）与官方 dlt-viewer 2.31.0 并排比对发现两处解析与官方规范不符（用户实测截图确认，已拍板修复；时区显示维持现状不处理）：

1. **MSIN 位宽取反**：解码按 `mstp=(msin>>1)&0xF`（4 位）、`mtin=msin>>5`（3 位）提取消息类型与子类型，而 DLT 官方规范为 MSTP=bits1–3（3 位）、MTIN=bits4–7（4 位）。后果（样本实测）：msin=0x41 官方 log/info，我们 log/error；msin=0x51 官方按官方枚举（3=warn、4=info、5=debug，与归档探针笔记一致）为 log/debug，我们「类型 8 / 子类型 2」。级别列、类型/子类型列、级别过滤与图标系统性失真。现有测试未拦截的原因：`gen` 打包同用错误位宽（`mtin<<5`），快照期望随错误口径生成。
2. **ECU 列取值**：官方在标准头 htyp 置 WEID 位时显示扩展头携带的 ECU id，我们恒显存储头 ECU。样本实测：官方 `NAV`（WEID），我们 `MOBI`（存储头）。

## What Changes

- logcore/dlt-decode delta（MODIFY ×3）：
  - 「payload 分派与级别映射」新增 MSIN 位宽口径：MSTP 取 bits1–3、MTIN 取 bits4–7；并明确日志类子类型取未命名保留值时级别列为空。
  - 「规范文本形态与列语义」ECU 列改为：扩展头置 WEID 位且取值非空时取 WEID 值，WEID 值为空时回退存储头 ECU，未置 WEID 位时取存储头 ECU；下游消费（ECU 条件过滤、聚合维度取值、上下文注册映射键）一律用该 ECU 现值。
  - 「上下文注册缓存与长短名替换」映射键 `(ECU, APID, 短名)` 的 ECU 改为 ECU 现值（WEID 优先），与用户所见列一致。
- mcp/analysis delta（MODIFY ×1）：「统计分布聚合」的 ECU 维度取值说明改为 ECU 现值口径（现行「如存储头 ECU」示例失真）。
- 联动（同 change 内收口）：受影响的既有用例期望同步修正——快照字面量行文本、CTXT 持久缓存种子键、Rust 与两套非 Rust 合成夹具的 msin 打包（Next.Tests 与 mcp 测试均以 `mtin<<5` 组装，须改 `mtin<<4`）。
- mcp 描述面：`search` / `rows` / `summarize` 描述中的「存储头 ECU」表述改为 ECU 现值口径，描述断言测试与 dev 冒烟脚本同步；mcp/ 代码与文案有改动，按部署冒烟流程收口。

## Non-goals

- 时间列时区换算：维持 UTC 原值显示（用户拍板不处理）。
- 跳过记录诊断事件中的 ecu 字段：维持存储头 ECU（诊断是头部快照，记录损坏时 WEID 未必可读），随本 change 显式记录为口径现状，不改 diagnostics 规范与实现。
- CTXT 持久缓存内按存储头 ECU 写入的旧键：不迁移、不清理，首轮未命中后重新注册自愈。
- 不做反向映射（长名→短名）、不改其他既有行为。

## Impact

- 受影响 spec：`logcore/dlt-decode`（MODIFY ×3）、`mcp/analysis`（MODIFY ×1）。
- 受影响代码：`crates/core/src/format/dlt/decode.rs`（mstp/mtin 提取、ECU 现值、映射键取值）、`gen.rs`（msin 打包点）、`tests.rs`（期望与夹具同步）、`parse.rs` / `ctxt.rs` 注释口径；mcp `search` / `rows` / `summarize` 描述与 `layout.ts` 注释；`logcat-next/Next.Interop/LogcoreModels.cs` 注释。
- 受影响测试：`crates/core/src/format/dlt/tests.rs`、`logcat-next/Next.Tests/DltFileLoadIT.cs`、`mcp/test/analysis.test.ts`、`mcp/test/filter-contract-align.test.ts`、`mcp/dev/smoke-blackbox-alignment.mjs`。
- 测试用例数预计净增若干（位宽口径、ECU 取值含 WEID 空值回退、映射键联动），TESTING.md 联动更新。
- 依赖变化：`dlt-ctxt-longname-cache` 已归档，其 ADDED 的「上下文注册缓存与长短名替换」需求已在主 specs 中，本 change 直接对其 MODIFY；原「必须先归档该 change」的归档顺序依赖随之解除。
