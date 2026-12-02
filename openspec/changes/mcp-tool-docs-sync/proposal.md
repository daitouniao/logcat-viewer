# Proposal

## Why

`mcp-marks-resolve` 归档后，`marks` 工具已提供标记写入与导航，`search` 描述也已改为新口径，但 `list` / `rows` 的工具描述仍停留在"标记只读、本服务端从不写标记"的旧口径。三者同时出现在 `tools/list` 里自相矛盾：只读 `list` / `rows` 描述的模型会得出"不能自己标记"的错误结论（外部 agent 实测已踩中此误判）。此外 `marks` 描述对持久化只有一句笼统表述，`export` 描述完全未提空结果集行为，均存在同类误导风险。

## What Changes

- `list` 工具描述：移除 "marks are read-only here" 旧文案，标记来源改为与 `search` 同口径——文档打开时从侧车恢复的标记加上本会话经 `marks` 工具写入的标记；`markedCount` 的措辞同步覆盖其真实语义（会话内写入后经驻留快照回填，反映当前标记总数而非仅打开时恢复值）。
- `rows` 工具描述：移除 "written by a desktop shell session — this server never writes marks" 旧文案，口径同上。
- `marks` 工具描述：补持久化事实——写入动作即时生效且只及标记集；持久化由引擎异步落盘承担，写入后经短暂延迟跨会话可恢复；落盘为尽力而为，失败不作为写入错误上报（引擎仅发内部警告事件，调用方不可见）。同时修正末句 "Use 'list' for the open-time restored mark count" 的失真表述——`list` 的 `markedCount` 在会话内写入后即当前总数，不是打开时快照。
- `search` 工具标题：`Count matching log rows` 与描述（"Query log rows…"）及 resolve 模式不符（mcp-marks-resolve 遗留失真），随本 change 对齐。
- `search` 工具描述：补两句列范围事实——`msg` 条件只匹配正文（message 列），tag 要用 `tags` 条件搜（外部黑盒测试实测踩中：按 grep 全行搜索直觉对仅出现在 tag 位置的字符串用 `msg` 搜，得 0 命中误判为索引损坏）；`case` 缺省 `false` 即默认大小写不敏感（现有描述只列形状未写缺省值，测试者据此误提"增加大小写不敏感选项"）。
- `export` 工具描述：补一句空结果集行为——过滤命中 0 行时目标文件被创建为 0 字节文件且调用成功返回；引导调用方先用 `list` 查 `markedCount` / 用 `search` 计数再导出。
- 同步更新上述工具描述的断言测试：新增正向关键句断言，并为 list / rows 补反向断言（不得再出现"只读 / 从不写"旧口径），与 marks 测试对 search 的既有反向断言同款，形成防漂移看护。
- 顺手修正 `list` 输出模式中 `markedCount` 的字段注释（现写"打开时从侧车恢复"，与回填行为不符；代码注释，不进协议）。

纯描述口径修正：不改任何工具的行为、入参、结果形状与错误通道。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

（无——本 change 不改变任何规范契约：标记来源与写入通道的契约在 `mcp/marks` 与 `mcp/log-access` 已正确；空结果集零字节文件是 `mcp/export` 的明文 SHALL。工具描述文案属当前实现状态，按规范冻结粒度归 design.md，不进 specs。`.openspec.yaml` 已声明 `skip_specs: true`。）

## Impact

- 代码：`mcp/src/tools/list.ts`、`mcp/src/tools/rows.ts`、`mcp/src/tools/marks.ts`、`mcp/src/tools/export.ts` 的描述常量，`mcp/src/tools/search.ts` 的标题常量，`list.ts` 输出模式中 `markedCount` 的字段注释；`mcp/test/` 中对应描述断言用例（marks 测试的既有断言组）。
- 无行为变化、无 API 形状变化、无依赖变化；引擎（Rust 侧）不涉及。
- 交付后按既有惯例同步 MCP 部署副本（JS 产物，引擎 dll 不变），冒烟通过后再交付。

## 非目标（Out of Scope）

- `export` 空结果集"不创建文件或给出警告"的行为变更——现行为是 `mcp/export` 规范明文 SHALL，改行为须另立 change 修订规范；本 change 仅补描述引导。
- 引入 resources / 资源模板——服务端不声明资源与提示能力是既有设计决定（server-shell 注释明示），如需调整另立 change。
- `marks` 持久化机制本身的行为改动——规范明文持久化由引擎既有机制承担，服务端不新增持久化行为。
- 引擎侧（Rust）任何改动。
