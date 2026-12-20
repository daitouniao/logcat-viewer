# Design

## Context

- `marks` 现有动作五值（mark/unmark/clear/next/prev），单行写入经 `manager.marksWrite` → worker `mark`/`unmark`/`clearMarks` 通道；引擎原语 `logcore_mark` / `logcore_unmark`（单行写）与 `logcore_mark_bits`（区间读，`binding.ts` 已绑、`manager.ts` 已在 markedOnly 扫描使用）均可用，**引擎零改动**。
- 条件命中的行号解析通道已存在：`search` 的 resolve/计数形态（`manager` 既有查询调用），按条件批量可复用。
- 错误映射现状：`codes.ts` 的 `mapEngineError` 承担打开/查询路径；`manager.exportErrorToToolError` 是导出作业终态失败的**另一条通道**（运行期失败统一 `TOOL_FAILED`，是导出 spec 锁定的受理守卫口径之外的运行期口径，非漂移）。`codes.ts` 的 `IO_ERROR` 分支按字符串判型 `osError`，而引擎以 `raw_os_error()` 下发原始数字 → 恒显示 "unknown error"。码表缺 21（`DLT_DECODE_FAILED`，params `{offset}`）与 22–24（容器 entry 三码，`ENTRY_NOT_SELECTED`/`ENTRY_NOT_FOUND`/`ENTRY_UNSUPPORTED`）。
- `export` 工具描述含 "byte-identical to what rows returns"；`rows` 有 `MAX_TEXT_CHARS = 2000` 截断，两者对超长行不一致，spec「导出内容与查询口径一致」已随本刀 delta 修正。

## Goals / Non-Goals

- Goals：批量标记三动作 + 标记清单落地；错误映射残余收口（数字渲染、码表补全、消除硬编码）；export 描述与 spec 口径对齐并补对照用例。
- Non-Goals：不做引擎批量写原语（宿主循环够用，见 D3）；不做 marks 配置面（上限为常量，见 D2）；不动 A9/A10/A11/A12（独立排期）；不改契约版本（纯增量扩展，旧调用形态不变）。

## Decisions

- **D1 `marks` 入参形态：扩展既有 action 枚举，不另立工具**
  - `mark`/`unmark` 增加可选 `range: {from, to}`（与 `row` 互斥，同时携带按参数错误拒绝）；新增 action `markByFilter` / `unmarkByFilter`（2026-12-20 拍板，对称取消一并落地；必带 `filter`，形状与 `search` 一致）与 `listMarks`。
  - 出参统一增加：`written`（收口口径：单行 mark/unmark 为 1，区间/条件批量写入为实际目标行数，clear 与导航为 null）；`rows`（仅 `listMarks`，升序行号数组）。schema 为增量扩展。
  - 备选：独立 `marksBatch` 工具 —— 拒绝，工具面膨胀且清单/批量与既有 marks 语义同源。
- **D2 批量上限：常量 `MAX_BATCH_MARKS = 10_000`，不入 config.json**
  - 区间长度、条件命中数、清单行数共用同一常量；超限统一 `TOOL_FAILED` + 提示先计数/用 markedOnly 分页。
  - 理由：避免配置面扩张；10 万行以上本就该走 `markedOnly` 分页读取而非数组回传。备选 config 可配 —— 需求未要求，YAGNI。
- **D3 批量写入实现：宿主循环单行原语**
  - 区间/条件批量（标记与取消标记）= 解析目标行号后逐行 `logcore_mark`/`logcore_unmark`；条件批量先走既有 resolve 分页通道取命中行号。1 万次 worker 往返在本地 stdio 量级为秒级，可接受。
  - 备选：新增引擎批量写原语 —— 拒绝，引擎改动需跨仓发版，收益仅是去掉循环开销。
  - 中途失败的原子性：不承诺事务性（spec 已定「SHALL NOT 部分写入」仅指**超限拒绝**场景；循环中引擎失败的收口在实现时按「报错 + 回报已写入数」处理，见 Open Questions）。
- **D4 标记清单实现：`mark_bits` 分块扫描**
  - 按 `rowCount` 分块调 `logcore_mark_bits` 收集置位行号，升序天然成立；清单行数 > `MAX_BATCH_MARKS` 拒绝。
  - 备选：`next/prev` 循环遍历 —— 拒绝，导航语义不含全集且开销不确定。
- **D5 错误映射收口：统一码表与渲染，保留通道策略**
  - `codes.ts`：`osError` 数字/字符串双形态兼容（数字 → `os error N`）；`EngineCode` 表补 21–24；新增 osError 渲染 helper。
  - `manager.exportErrorToToolError`：**保留**导出运行期 `TOOL_FAILED` 通道口径（其注释即有意设计），但码值硬编码 `15` 改用 `EngineCode.IoError`、osError 渲染改用统一 helper —— 消除的是「两套码表」，不是「两条映射策略」。
  - 笔记 A6 原文「合并两套映射」按此修正：合并发生在码表层；映射策略按通道保留。
  - 21 → `TOOL_FAILED` + 携带 offset 的解码失败描述（解码失败非「文件不可读」，不映射 `TOOL_FILE_UNREADABLE`）；23 `ENTRY_NOT_FOUND` → `TOOL_FILE_NOT_FOUND`；22/24 → `TOOL_FAILED` + entry 名与原因。
- **D6 export 一致口径：行为不变，只修描述与 spec 表述 + 补对照用例**
  - 超长行用例：构造 >2000 字符消息行，断言 rows 截断（`truncated` + `originalLength`）而导出文件含完整原文——这是 spec delta 场景的直接验证。

## Risks / Trade-offs

- [批量循环 1 万次往返慢于理想] → 上限守卫 + 描述披露「大批量建议分批」；实测过慢时在 apply 期再议 worker 批量协议（不回填本设计）。
- [条件批量中途失败留下半写入状态] → 结果如实回报 `written` 与失败原因；spec 不承诺事务性，描述披露「重试幂等安全」。
- [`marks` 出参加字段对旧客户端的兼容] → 纯增量字段，旧客户端忽略即可；契约版本不递增。
- [码表补全后 22–24 的错误码归档变化] → 现状落 default 分支已是 `TOOL_FAILED`，23 改 `TOOL_FILE_NOT_FOUND` 是唯一码值变化，容器 entry 缺失本就语义等同文件缺失；用例显式锁定。

## Migration Plan

实现 → 测试（mcp 全量 + 描述断言）→ 按 AGENTS §2.7 部署（备份 dist → 同步 → 冒烟含 marks 批量与 export 描述文案断言）→ wt 合入 → 归档。回滚 = 恢复 `dist.bak-*`；无数据迁移（标记侧车格式不变）。

## Open Questions

- 无需当前拍板的项：批量循环的每行失败收口形态（报错点截断 vs 收集后统一报错）在 apply 期按用例反馈定，两形态均满足 spec（超限拒绝不写入的守卫在循环前判定）。
