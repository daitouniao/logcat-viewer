# Design: dlt-msin-bitwidth-ecu-weid

## 关键决策

- **D1 位宽修正**：`decode_record` 内 `mstp=(msin>>1)&0x7`、`mtin=(msin>>4)&0xF`；`mstp_name` / `mtin_name` / `subtype_level` 的分支匹配不变（MSTP 取值域从 4 位收到 3 位，MTIN 从 3 位扩到 4 位；`subtype_level` 对未知名返回 `LVL_UNKNOWN=0`，故保留子类型 7–15 的级别列自然为空，无需改映射表）。gen 打包改 `mtin<<4`，真实组装点为 `log_record_ex` 与 `nonverbose_record`（`record` 只接收已组装 msin；`control_record` 的 mtin=0，数值不变但注释形态同步）；`tests.rs` 中直接组装 msin 的两处（`3<<1` 数值不变、`4<<5` 改 `4<<4`）一并同步。
- **D2 ECU 现值**：`decode_record` 计算 `ecu_out = weid 字段 trim 后非空 ? trim_name(weid) : trim_name(存储头字段)`；行内 ECU 字段段、CTXT 映射键、下游解析（parse 层从行文本取 ECU）自然一致。WEID 字段位置：extra_start 起的 4 字节（htyp bit2 置位时），现有 extra 布局解析已按 WEID→WSID→WTMS 顺序跳过，需把 WEID 值留存而非仅跳过。WEID 位已置位但取值为空（全零/不可打印）时回退存储头 ECU——用户拍板，避免把存储头仍有效的 ECU 抹成缺省占位。
- **D3 映射键联动**：`ctxt.register/lookup` 的 ecu 入参改传 ECU 现值；持久缓存文件内旧键（存储头口径）不做迁移、不做清理——用户拍板维持。真实场景中 WEID 与存储头通常稳定，键口径变化仅影响「修复前写回的缓存」首轮未命中，重新解码注册后自然重建（缓存为辅助数据，MUST NOT 影响解码；无迁移成本收益）。
- **D4 受影响用例同步**（期望值随官方口径修正）：
  - 快照字面量行文本：`dlt_ctxt_registration_row_untouched`（0x41：`[MOBI]→[NAV]`、`[error]→[info]`；`[log]` 不变）、含 REC_USE 行的用例（0x51：`[8] [2]→[log] [debug]`，官方枚举 5=debug）、`decode_real_sample_strg_record`（0x41：`[log] [error]→[log] [info]`）等含真实 msin 的存量用例逐一对账。
  - gen 侧用例：msin 数值变化但期望文本不变（打包与提取同改，净效果文本一致），个别直接断言 msin 字节的用例需核对。
  - CTXT 持久缓存用例：`seed_ctxt_cache` 的 ECU 键由 `MOBI` 改 `NAV`（样本行 ECU 现值）；`dlt_ctxcache_merge_writeback_on_success` 的 `use_mobi` 夹具改为带 WEID `NAV`（或等价改密钥），否则跨会话命中断言失效。
  - 非 Rust 合成夹具：`logcat-next/Next.Tests/DltFileLoadIT.cs` 与 `mcp/test/analysis.test.ts` 均以 `mtin<<5` 组装 msin，须改 `mtin<<4`（断言文本与级别值不变）。
  - 新增：位宽口径 2 条、保留子类型级别为空 1 条、ECU 取值 3 条（含 WEID 空值回退）、映射键联动 1 条（spec 场景对应）。
- **D5 mcp 文案全量对齐**（用户拍板）：`search` 描述「storage-header ECU id」、`rows` 字段说明、`summarize` 的 `groupBy` 说明（两处）统一改为 ECU 现值口径（不绑定「存储头」字样）；`filter-contract-align.test.ts` 描述断言与 `dev/smoke-blackbox-alignment.mjs` 正则同步；`src/logcore/layout.ts` 注释同步；`openspec/specs/mcp/analysis` 的「（如存储头 ECU）」示例以本 change 的 mcp/analysis delta 修正。mcp/ 有代码/文案改动 → 按 §2.7 部署冒烟。
- **D6 诊断面口径（非目标）**：跳过记录诊断事件的 `ecu` 字段继续取存储头 ECU（诊断是头部快照，记录损坏时 WEID 未必可读），不改 `dlt-decode-diagnostics` 规范与实现；随本 change 显式记录以免与行内「ECU 现值」混淆。

## 风险与回退

- 级别语义变化会影响用户已保存的过滤器/书签中的级别条件值（error↔info 等）——属正确性修正，随发版说明披露，不做数据迁移，本 change 不改 README。
- MTIN 扩到 4 位后，日志类保留子类型（7–15）的级别列为空（`LVL_UNKNOWN`），与「非日志类级别为空」同形；属口径补全，不额外处置。
- 快照字面量用例期望批量更新，遗漏面由全量收口兜底（rust + cs + next + mcp 四面）。
