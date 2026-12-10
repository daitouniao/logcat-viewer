# Proposal

## Why

两轮 MCP 黑盒测试暴露一类系统性缺陷：错误路径的返回体（错误信封）与各工具声明的出参模式形状不符，校验型客户端将其上报为协议错误 -32602，真实错误码与错误描述被吞，调用方完全看不到失败原因。同时黑盒测试揭示 DLT 源的三项可用性问题：级别列大面积缺失（实测 45.9 万 / 47.7 万行 missing）、聚合维度不支持 ECU / 应用标识 / 消息类型、以及 ecus 与 apids 过滤语义易混淆。

## What Changes

- **错误信封纳入出参模式**：全部数据工具的出参模式改为「成功形状或错误信封」的任一匹配（anyOf）声明，使错误结果的返回体也符合声明模式；服务端行为不变（错误码与描述仍同时承载于文本内容块与结构化内容）。修复校验型客户端把工具失败误报为 -32602、掩盖真实错误原因的问题。
- **聚合维度扩展**：统计分布聚合新增 ECU、应用标识（APID）、消息类型三个维度（现有 level / tag / pid / minute 四维度保留）。行侧元数据（ecu / apid / type_name）已随行数据携带，引擎聚合器与 MCP 工具入参同步扩容。
- **DLT 级别映射扩展（探针门控）**：以黑盒样本或合成样本探针取证 DLT 日志类消息的 MSIN mtin 半字节是否携带级别码；证实则引擎级别映射由「仅子类型名」扩展为「子类型名或 mtin 级别码」，使非 verbose 记录的级别列不再大面积缺失；证伪则记录笔记、维持现状并修订对应 spec delta。
- **对外描述面修正**：search 描述将「msg 只扫消息体、搜 tag 用 tags」提升至首句醒目位置；补写 DLT 场景的 ecus（存储头 ECU）与 apids / ctids（扩展头标识）语义区分、tag 列为 APID/CTID 复合值的说明；补写 DLT 时间基准说明（timeRange 按行内时间填写，存储头时间不做时区换算）。
- 契约版本标识由 0.3.0 递增至 0.4.0（出参模式声明放宽，向后兼容）。

**非目标（out of scope）**：

- marks 导航落空的回显扩展（anchor 回显字段）不在本 change 内，另行立项。
- 聚合维度仅扩 ECU、应用标识、消息类型三种；tid、ctid、消息子类型、session 等其余候选维度不加（行侧数据虽现成，但黑盒两轮均未提出需求），记入 BACKLOG 供后续增量。
- DLT 时间基准不改引擎行为（仍按存储头时间原值显示、不做时区换算），只做描述面澄清。
- sum 汇总、crashes 工具的进一步维度增强不在本 change 内。
- 采集态查询、实时过滤等采集侧能力不受影响。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `mcp/server-shell`：出参模式声明要求由「覆盖成功结果的结构化内容」扩展为「同时覆盖成功与失败（错误信封）两种形态」。
- `mcp/analysis`：统计分布聚合的支持维度集合由四种扩展为七种（新增 ECU、应用标识、消息类型），缺失项语义沿用既有口径。
- `logcore/aggregation`：分布聚合维度由四种固定维度扩展为七种，新增维度取自行侧 ECU / 应用标识 / 消息类型元数据。
- `logcore/dlt-decode`：级别列映射来源由「仅消息子类型映射」扩展为「子类型名或日志类消息的 mtin 级别码」（以探针结论为实施门控，见 design）。

## Impact

- **代码**：`mcp/src/server.ts` 与各工具的出参模式声明（union 化 + 共享错误信封 schema）、`mcp/src/tools/summarize.ts`（维度枚举与描述）、`mcp/src/contract.ts`（契约版本）；`crates/core/src/aggregate.rs`（维度枚举与计数分支）、`crates/core/src/format/dlt/decode.rs`（级别映射，探针证实后实施）。
- **FFI**：聚合请求为 JSON 字符串透传，预期零 FFI 变更；若有变更在 design 记录。
- **描述面核查清单**（proposal 规则要求）：`search` / `summarize` / `list` / `info` 工具描述与标题、各工具入参字段的 `describe` 文案、README 的 MCP 工具清单段落（如有）。对应描述断言测试同步更新，防止描述漂移。
- **测试**：mcp 契约与工具测试（错误信封过出参模式断言、描述断言、summarize 新维度）、core 聚合单测（新维度计数与缺失项）、DLT 级别映射单测（mtin 路径）。
- **部署**：mcp 改动按 AGENTS.md §2.7 部署到部署目标并冒烟（含描述文案显式断言）；引擎改动同步 vendor dll 并注明 profile。
- **风险**：mtin 探针可能证伪（mtin 无级别语义或样本不适用）；届时 dlt-decode 的 delta 须回评审修订，本 change 其余部分不受影响。
