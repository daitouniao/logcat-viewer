# Proposal: dlt-msin-bitwidth-ecu-weid

## Why

真实样本（mobi-sens-queue.dlt）与官方 dlt-viewer 2.31.0 并排比对发现两处解析与官方规范不符（用户实测截图确认，已拍板修复；时区显示维持现状不处理）：

1. **MSIN 位宽取反**：解码按 `mstp=(msin>>1)&0xF`（4 位）、`mtin=msin>>5`（3 位）提取消息类型与子类型，而 DLT 官方规范为 MSTP=bits1–3（3 位）、MTIN=bits4–7（4 位）。后果（样本实测）：msin=0x41 官方 log/info，我们 log/error；msin=0x51 官方 log/warn，我们「类型 8 / 子类型 2」。级别列、类型/子类型列、级别过滤与图标系统性失真。现有测试未拦截的原因：`gen` 打包同用错误位宽（`mtin<<5`），快照期望随错误口径生成。
2. **ECU 列取值**：官方在标准头 htyp 置 WEID 位时显示扩展头携带的 ECU id，我们恒显存储头 ECU。样本实测：官方 `NAV`（WEID），我们 `MOBI`（存储头）。

## What Changes

- logcore/dlt-decode delta（MODIFY ×2）：
  - 「payload 分派与级别映射」新增 MSIN 位宽口径：MSTP 取 bits1–3、MTIN 取 bits4–7，测试生成器（gen）打包同步改 `mtin<<4`。
  - 「规范文本形态与列语义」ECU 列改为：扩展头含 WEID 时取 WEID 值，否则存储头 ECU。
- 联动（同 change 内收口）：在途 change `dlt-ctxt-longname-cache` 引入的 CTXT 长短名映射键 `(ECU, APID, 短名)` 跟随 ECU 现值（WEID 优先），与用户所见列一致；受影响的既有用例期望（含快照字面量行文本）同步修正。
- mcp 描述面核查：`search` 工具描述现行文案「ecus = storage-header ECU id」与新 ECU 列语义核对，不一致处随本 change 修正（mcp/ 代码如有改动按部署冒烟流程处理）。

## Non-goals

- 时间列时区换算：维持 UTC 原值显示（用户拍板不处理）。
- 不做反向映射（长名→短名）、不改 dlt-ctxt-longname-cache 的其余行为。

## Impact

- 受影响 spec：`logcore/dlt-decode`（MODIFY ×2）；mcp 文案与描述断言测试（如需）。
- 受影响代码：`crates/core/src/format/dlt/decode.rs`（mstp/mtin 提取、ECU 现值）、`gen.rs`（mtin 打包）、`tests.rs`（期望同步）、映射键取值；mcp `search`/`rows` 文案与 `filter-contract-align.test.ts`（如需）。
- 测试用例数预计净增若干（位宽口径、ECU 取值、映射键联动），TESTING.md 联动更新。
- 与在途 change `dlt-ctxt-longname-cache` 的关系：其 delta 尚未归档合并；本 change 的 ECU 语义按「合并后」状态书写。**归档顺序依赖：必须先归档 `dlt-ctxt-longname-cache`**（其 ADDED 的「上下文注册缓存与长短名替换」需求是本 change 第三处 MODIFIED 的目标），validate 已确认其余两处 MODIFIED 目标在主 specs 中存在。
