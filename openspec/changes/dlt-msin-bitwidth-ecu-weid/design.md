# Design: dlt-msin-bitwidth-ecu-weid

## 关键决策

- **D1 位宽修正**：`decode_record` 内 `mstp=(msin>>1)&0x7`、`mtin=(msin>>4)&0xF`；`mstp_name` / `mtin_name` / `subtype_level` 的分支匹配不变（入参语义从「4 位/3 位」变为官方 3 位/4 位，取值域变窄不扩）。`gen.rs` 打包同步改 `mtin<<4`（`log_record` / `record` 的 msin 组装）。
- **D2 ECU 现值**：`decode_record` 计算 `ecu_out = has_weid ? trim_name(weid 字段) : trim_name(存储头字段)`；行内 ECU 字段段、CTXT 映射键、下游解析（parse 层从行文本取 ECU）自然一致。WEID 字段位置：extra_start 起的 4 字节（htyp bit2 置位时），现有 extra 布局解析已按 WEID→WSID→WTMS 顺序跳过，需把 WEID 值留存而非仅跳过。
- **D3 映射键联动**：`ctxt.register/lookup` 的 ecu 入参改传 ECU 现值；持久缓存文件内旧键（存储头口径）不做迁移——真实场景中 WEID 与存储头通常稳定，键口径变化仅影响「修复前写回的缓存」首轮未命中，重新解码注册后自然重建（缓存为辅助数据，MUST NOT 影响解码；无迁移成本收益）。
- **D4 受影响用例同步**（期望值随官方口径修正）：
  - 快照字面量行文本：`dlt_ctxt_registration_row_untouched`（0x41：`[MOBI]→[NAV]`、`[error]→[info]`；`[log]` 不变）、含 REC_USE 行的用例（0x51：`[8] [2]→[log] [warn]`）、`decode_real_sample_strg_record` 等含真实 msin 的存量用例逐一对账。
  - gen 侧用例：msin 数值变化但期望文本不变（打包与提取同改，净效果文本一致），个别直接断言 msin 字节的用例需核对。
  - 新增：位宽口径 2 条、ECU 取值 2 条、映射键联动 1 条（spec 场景对应）。
- **D5 mcp 文案**：`search` 描述「storage-header ECU id」若与新语义冲突，改为与官方口径一致的表述（不绑定「存储头」字样），`filter-contract-align.test.ts` 断言同步；`rows` 描述若涉及 ECU 来源字样一并核对。mcp/ 有代码/文案改动 → 按 §2.7 部署冒烟。

## 风险与回退

- 级别语义变化会影响用户已保存的过滤器/书签中的级别条件值（error↔info 等）——属正确性修正，随发版说明披露，不做数据迁移。
- 快照字面量用例期望批量更新，遗漏面由全量收口兜底（rust + cs + next + mcp 四面）。
