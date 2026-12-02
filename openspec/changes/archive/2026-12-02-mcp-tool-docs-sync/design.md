# Design

## Context

`mcp-marks-resolve`（已归档）为 MCP 服务端接入了 `marks` 工具与 `search` resolve 模式，但只更新了 `search` 的描述文案；`list` / `rows` 描述中的旧口径（"marks are read-only here"、"this server never writes marks"）遗留，与 `search` 新文案在同一 `tools/list` 中互相矛盾。引擎侧事实（marks 持久化）：写入即时生效；后台写线程以防抖方式异步落盘到文档侧车 `.lcm` 文件，随后跨会话可恢复；落盘失败仅发引擎警告事件、写入动作照常成功。见 proposal.md。

## Goals / Non-Goals

**Goals:**

- 四个工具（list / rows / marks / export）的描述相互一致且与实际行为一致。
- 描述断言测试与新文案同步，全量测试无新增失败。

**Non-Goals:**

- 不改任何工具行为、入参 schema、结果形状、错误通道（proposal 非目标）。
- 不把持久化的具体毫秒数等实现常数写进面向模型的文案。

## Decisions

**D1 skip_specs**：工具描述文案属"当前实现状态"，按规范冻结粒度归 design.md，不进 specs；`mcp/export` 的空结果集契约与 `mcp/marks` 的持久化契约本身已正确。`.openspec.yaml` 声明 `skip_specs: true`。

**D2 新口径以 `search` 现文案为准绳，最小 diff**：`search` 在 372dcb6 已定稿表述 "marks restored at open plus marks written via the 'marks' tool in this session"，list / rows 仅在各自现有段落内替换旧句子，不整段重写。理由：沿既有模式（该表述已随上个 change 过测试与评审），diff 面最小、断言测试改动最可控。备选"四工具描述统一重写"被否——改动面大、无行为收益。

**D3 marks 持久化表述不写具体时长，失败静默如实披露**：文案表述为"写入即时生效、只及标记集不改日志文件；持久化由引擎异步落盘承担，写入后稍候即可跨会话恢复；落盘为尽力而为，失败不作为写入错误上报"。理由：防抖时长是引擎实现常数（当前 500ms 量级），写死进描述会在引擎调参时静默失真，模型需要的是行为级事实而非常数；失败披露沿 list 描述如实披露 GBK 乱码的既有先例（mcp 工具描述的已知行为披露惯例）——落盘失败只发引擎警告事件、MCP 调用方不可见，不披露则模型会误判"标记成功即已持久化"。备选"不披露以控制描述长度"被否：半句成本远低于误判成本。

**D4 export 补句只描述既有契约**：补"空结果集会创建 0 字节目标文件并成功返回"与"导出前先用 `list` 查 `markedCount` 或用 `search` 计数"引导。理由：该行为是 `mcp/export` 规范明文 SHALL，描述与规范对齐即可；行为变更（0 行不建文件）已在 proposal 列为非目标。

**D5 测试口径**：断言落点为 marks 测试的既有描述断言组（其中已含对 search 描述的反向断言）与 server-shell 测试的通用断言（描述非空字符串）。更新内容：删除/反转旧的"只读/从不写"断言，为 list / rows 新增反向断言（不得再出现 `never writes marks`、`read-only here` 旧口径）——本次问题的根因正是旧文案零断言看护；为 marks / search / export 新增正向关键句断言；search 标题对齐后加标题断言。`npm test` 全量过（基线 167，mcp-marks-resolve 归档后口径）。

**D6 部署副本同步沿用既有惯例**：备份 → 同步 dist → 冒烟（工具清单含新文案）。引擎 dll 本 change 不涉及。同步属 change 外收口动作，随交付一并确认（沿 11-29 / 11-30 / 12-01 惯例，可回滚）。

**D7 `markedCount` 按"当前总数"口径表述，不改字段名**：`marksWrite` 成功后会把实时总数回填驻留快照，会话内写入后 `list` 的 `markedCount` 即当前标记总数而非打开时快照。影响三处措辞：list 描述不再把该字段仅表述为"恢复值"；marks 描述末句 "Use 'list' for the open-time restored mark count" 改为当前总数口径（marks 结果自带实时 `markedCount`，list 为另一取数口）；`list` 输出模式中该字段的代码注释顺手对齐（不进协议，防后续维护者误读）。字段名保持不变——改名属结果形状变更，超出本 change 范围。

**D8 search 补列范围事实（2026-12-02 并入）**：外部黑盒测试将"search 用 `msg` 搜 tag 字符串得 0 命中"误报为严重缺陷——过滤条件按列分键是 spec 明文契约（`mcp/log-access`）与引擎锁定行为（core 单测 `filter_msg_scope_ignores_header`），非缺陷；真缺口是描述未写明列范围。补两句：`msg` 只匹配正文、tag 用 `tags` 条件搜；`case` 缺省 `false` 即默认大小写不敏感。措辞锚定 spec 既有表述，不发明新契约。理由：模型按 grep 全行搜索的直觉调用是高频路径，一句范围说明的成本远低于误判排查成本；并入本 change 因同属描述口径修正且 change 尚未合入，避免再开小 change 的流程成本。

## Risks / Trade-offs

- [改文案破坏既有描述断言测试] → 断言更新与文案修改在同一 change 内完成，`npm test` 全量口径为准。
- [描述与行为再次漂移（本次问题的根因）] → marks 持久化与标记来源的表述均锚定已归档规范的既有语句，不发明新表述；后续再动标记能力时，把"同步 list/rows/marks/search 四处描述"列入 change tasks 的固定核查点。
- [部署副本漏同步导致 agent 探测到旧文案] → D6 冒烟显式断言部署副本中的新文案在位，不再只做工具清单冒烟。

## Open Questions

（无）
