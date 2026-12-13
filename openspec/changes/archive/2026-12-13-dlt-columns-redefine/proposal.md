# Proposal: dlt-columns-redefine

## Why

DLT 视图当前列集（十一列：时间、ECU、会话、消息计数、Noar、Type、Subtype、APID、CTID、级别、正文）与官方 dlt-viewer 主表不一致，且不可调整：

1. **缺时间戳列**：官方主表同时给出「时间」（格式化）与「时间戳」（存储头秒.微秒原值）。我们只有格式化时间，跨工具对表时要手工换算。
2. **噪音列占宽度**：会话标识、消息计数、Noar、级别对日常排查多为噪音，却恒占列宽；而不同 ECU 的关注点不同，用户无法按需隐藏。
3. **缺 Payload 术语**：正文列在 DLT 语境下官方称 Payload，现有文案与官方对不上。
4. **消息类型无法筛选**：DLT 四类消息（log / app-trace / nw-trace / control）混排，控制类消息刷屏，只能靠逐条 `types` 条件绕过，没有常驻开关。

## What Changes

- **logcore/source-acquire**（MODIFY ×1）：列声明新增「缺省可见」标记；DLT 列池改为十二列（时间、时间戳、ECU、会话标识、消息计数、Noar、类型、子类型、APID、CTID、级别、Payload），缺省可见八列（时间、时间戳、ECU、类型、子类型、APID、CTID、Payload）；行序号列仍不作为数据列下发。
- **logcore/dlt-decode**（MODIFY ×2）：「规范文本形态与列语义」新增时间戳列口径（存储头秒.微秒，UTC 原值，六位微秒），消息列更名 Payload 列；「外部导出文本直读」的列提取同步时间戳口径。
- **logcore/paging**（MODIFY ×1）：页布局版本升至 3，行记录尾部追加时间戳数值（秒 u64 + 微秒 u32），现有字段偏移与页头不变；非 DLT 源两字段为零。
- **next/log-view-rendering**（MODIFY ×3、REMOVED ×1、ADDED ×2）：可见行内容与复制列按可见列更新；「列集与列序随源格式」以「列集、列序与可见列随源格式」重组（列池 + 缺省可见 + 仅 DLT 可切换）；新增「表头列选择与列显隐」（DLT 表头右键菜单、显隐记录存隐藏集合、隐藏列不渲染不复制、过滤输入同显隐）；列宽记录改为按列标识持久化。
- **next/message-filter**（MODIFY ×3、ADDED ×1）：条件输入改为按可见列推导且级别筛选恒在（级别列隐藏时入口移至过滤行行首区）；级别多选与结构化控件布局需求同步按可见列重排；新增「DLT 消息类型显示筛选」（设置菜单四类勾选，缺省全开，勾选变化即时重建结果集，不重新解码装载）。
- **next/app-storage**（MODIFY ×2）：设置键面新增 DLT 消息类型勾选与按源格式的隐藏列集合，不改变设置文件 schema 版本、旧文件缺键按缺省兼容；列宽记录由数组改为按列标识映射，旧数组按既有列序映射读取。
- **mcp/log-access**（MODIFY ×2）：DLT 行记录新增 `timestamp` 字段；`list` 的列结构随列池（含 `defaultVisible`）更新。
- **联动**（同 change 内收口）：描述符 `columns` 每项新增 `defaultVisible`；DLT 的正文列改用独立文案键 `column.payload`（logcat 保持 `column.message`），表头与导出对话框改为按列声明的文案键取文案；宿主渲染/过滤行/表格行复制、MCP 三端页解码与行呈现、双语列文案、描述断言测试同步；`docs/TESTING.md` 用例数联动。

## Non-goals

- logcat 源列集与行为不变。
- 不显示原始 payload 十六进制：Payload 列即现有解码正文，只改文案与缺省显示策略。
- 不做时区换算：时间与时间戳同为 UTC 原值（延续既有口径）。
- 列选择器只对 DLT 源开放：logcat 源不提供表头列菜单，其列集与行为完全不变。
- 列选择器只做显隐，不做列序拖拽或排序。
- 旧列宽记录按既有固定列序映射为按列标识后沿用（映射不上则回落默认宽），不改写其他历史布局数据。
- 旧 WinForms 查看器不动。
- MCP 不新增列条件维度：`timestamp` 仅作行字段，不参与过滤/聚合/排序。
- 导出列选择对话框不跟随可见列（维持按列池全量勾选）。

## Impact

- 受影响 spec：`logcore/source-acquire`、`logcore/dlt-decode`、`logcore/paging`、`next/log-view-rendering`、`next/message-filter`、`next/app-storage`、`mcp/log-access`。
- 受影响代码：`crates/core/src/descriptor.rs`（列池与缺省可见、DLT 正文列文案键、校验）、`parse.rs`（行首时间戳换算）、`sidecar.rs`（DLT 行元数据新增两数组）、`page.rs`（布局 v3 编解码）、`export.rs`（时间戳列取值）；`logcat-next`（列布局与列参数、画布单元格、表头右键菜单、主窗口表头/过滤行/级别入口、导出对话框文案键、设置服务与设置模型、双语文案）；`mcp`（页布局解码、行呈现、`rows`/`context` 字段与描述、`list` 元信息）。
- 受影响测试：core 与 `parse`/`page`/`export` 单测、`Next.Tests` 列渲染与设置用例、`Next.Tests` 端到端 DLT 装载（含「十一列」期望同步）、`mcp/test` 页解码（合成页夹具升 v3）与描述断言。
- 描述面：`rows` / `context` / `list` 工具描述与断言同步；README 无 DLT 列描述，无需改动。
- mcp/ 有代码与文案改动 → 按部署冒烟流程收口（§2.7）。
- 用例数预计净增若干（时间戳、页 v3、列显隐、类型筛选、MCP 字段），`docs/TESTING.md` 同批更新。
