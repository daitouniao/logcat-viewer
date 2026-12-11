# Design

## Context

- 错误信封现状：工具抛出带码失败后，壳层返回 `isError: true` + 错误信封 `{error:{code,message}}`（文本与结构化同源同值）；各工具的出参模式只描述成功形状。仓内自带的 SDK 客户端对 `isError` 结果跳过出参校验，因此仓内测试全绿；校验型黑盒客户端对 isError 结果也校验，返回体被出参模式拒绝 → 协议层 -32602，真实错误码被吞。
- 聚合现状：引擎聚合维度为固定四值（level/tag/pid/minute），行侧 `PageRow` 已携带 `ecu` / `apid` / `ctid` / `type_name` / `subtype_name`，聚合器只是未接入；聚合请求经 FFI 以 JSON 字符串透传（`query_aggregate`），MCP 侧 `summarize` 的入参枚举与引擎同名。
- DLT 级别现状：引擎仅从消息子类型名映射六级（`subtype_level`），spec 明文规定「仅由消息子类型映射」；黑盒实测 45.9 万 / 47.7 万行 level missing。DLT 官方协议中日志类记录的 MSIN mtin 半字节承载日志级别码，此前 dlt-log-format change 实测过 mtin 级别表（3=warn、4=info）。
- 描述面现状：search 描述已有「msg 只扫消息体」NOTE（埋在中段）与 DLT 维度清单；ecus 与 apids 的语义区分、DLT 时间基准口径未写。

## Goals / Non-Goals

Goals：错误返回体在任意客户端都符合出参模式；聚合维度扩到七种；描述面与行为对齐并固化断言。（DLT 级别缺失收窄原列目标，探针证伪后取消。）

Non-Goals：不改错误信封的承载方式（仍双载体）；不改引擎时间基准；不触碰 marks 输出形状；不引入新工具。

## Decisions

**D1 — 出参模式 union 化（成功形状 ∪ 错误信封），不改错误信封本身；info 一并纳入。**
错误信封形状在全部工具上一致且固定，提取为共享错误信封 schema，各工具出参模式改为任一匹配（anyOf）。纳入范围含 info（自述工具）：info 的 handle 同样受壳层异常兜底路径保护，意外异常产出的错误信封若不被其出参模式覆盖，校验型客户端仍会误报 -32602，豁免只省一行改动却留一个洞。备选 A「错误结果不带结构化内容」被否：与 server-shell 现有「错误码双载体」契约冲突，且对「声明出参模式但缺结构化内容即报错」的严格客户端仍有风险；备选 C「只升级客户端」被否：换客户端复踩。union 化后成功路径校验语义不变，失败路径在任意版本客户端可过校验。这是声明放宽，`CONTRACT_VERSION` 递增到 0.4.0（沿 0.3.0 向后兼容增量的先例）。

**D2 — 错误信封 schema 单点定义，壳层出口统一。**
共享错误信封 schema 定义在契约常量实现处（`contract.ts` 邻域），各工具引用同一份；壳层对失败路径不再只拼信封，还以其做一次自校验（防御性，成本一次 parse），防止未来信封形状漂移再次与声明脱节。

**D2b — anyOf 根与 SEP-2106 legacy wrap：保持 anyOf，e2e 实证兜底。**
zod union 序列化后的出参模式根为 anyOf 而非 object，SDK 对非对象根存在旧 era 协商下的声明包装（SEP-2106 legacy wrap），包装后的校验口径可能与直接 anyOf 不同。决策：保持 anyOf，实施时以 e2e 实测 SDK 行为为准并在部署冒烟中记录结论；仅当实证踩坑（旧 era 客户端校验失败或声明被错误包装）才降级到顶层 object 方案（成功字段转 optional + error optional，代价是成功形状校验弱化）。

**D3 — 聚合维度走「枚举加变体 + 计数分支」最小扩展。**
引擎 `Dimension` 枚举加 ecu / apid / type 三变体，计数复用既有「取值 + 缺失桶」机制（文本型维度，与 tag 同型）；MCP 侧 `AGGREGATE_DIMENSIONS` 同步扩容，聚合请求 JSON 原样透传，FFI 零改动。新增维度取值文本与 search 的 ecus/apids 条件取值同源（ECU 取存储头 ECU，APID 取扩展头应用标识，type 取消息类型名），保证「过滤维度取值 = 聚合维度取值」的口径互认。

**D4 — DLT 级别映射：探针门控，已证伪取消。**
原设想映射顺序为「子类型名优先、mtin 级别码兜底」。探针结论（`openspec/notes/2026-12-10-DLT-MTIN-LEVEL-PROBE.md`，合成字节探针 3 用例）：无 UEH 记录的标准头仅 4 字节，wire 上不存在 MSIN，mtin 无处安放；带 UEH 的日志帧 mtin 0–6 已全部经 mtin_name → subtype_level 既有路径映射，兜底零增量。级别列大面积缺失源于无级别数据的记录（无 UEH 或非日志类），非解析缺口。处置（2026-12-11 用户拍板）：引擎不改，dlt-decode delta 整体删除，探针笔记留档。

**D5 — 描述面修正集中一次过，断言同步。**
search 描述首句前置「msg 只扫消息体、搜 tag 用 tags」；DLT 场景补 ecus（存储头 ECU）与 apids/ctids（扩展头标识）区分句、tag 列复合值说明；DLT 时间基准补「timeRange 按行内时间填写，存储头时间不做时区换算」句。所有文案改动以描述断言测试固化（沿 mcp-tool-docs-sync 的教训：描述漂移必须显式断言）。

## Risks / Trade-offs

- [mtin 探针证伪] → 已发生并收口：D4 门控按设计执行，只做笔记不改引擎，dlt-decode delta 删除（用户确认），其余部分不受影响。
- [anyOf 根触发 SEP-2106 legacy wrap，旧 era 客户端校验口径异常] → D2b：e2e 实证 SDK 行为，部署冒烟记录结论；踩坑才降级顶层 object 方案。
- [union 化使 tools/list 的出参模式体积增大] → 任意匹配由共享信封 schema 派生，模式结构规整；客户端消费成功形状不受影响。
- [聚合新增维度对超大文档的性能] → 复用既有单遍计数机制，文本桶与 tag 同型，无新增遍历。
- [描述文案改动影响依赖描述文本的测试] → 全部以断言同步更新，部署冒烟含文案断言。

## Migration Plan

apply 完成即按 AGENTS.md §2.7 从 wt 部署：备份原 `dist/` → 同步构建产物 → 冒烟（工具清单 + 描述文案断言 + 错误路径返回体断言）→ 引擎改动同步 vendor dll 并注明 profile。回滚沿 dist.bak-YYYYMMDD。合入目标分支前以 CI 同口径验证（cargo build + run-tests-en-us.sh）。

## Open Questions

（无——mtin 数值表为可探针回答的实施细节，不改变 spec 与任务拆分。）
