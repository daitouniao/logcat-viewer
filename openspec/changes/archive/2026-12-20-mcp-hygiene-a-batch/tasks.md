# Tasks

> worktree 标识：apply 时在 `logcat-wt/mcp-hygiene-a-batch/`（分支 `wt/mcp-hygiene-a-batch`）实施；目标合入分支 = master。

## 1 marks 批量能力（spec delta：mcp/marks）

- [x] 1.1 `mcp/src/tools/marks.ts`：扩展入参 schema——`mark`/`unmark` 增加可选 `range:{from,to}`（与 `row` 互斥校验）、新增 action `markByFilter` / `unmarkByFilter`（必带 `filter`）与 `listMarks`；出参增加 `written`（单行写入=1、批量=实际行数、clear/导航=null）与 `rows`（仅 listMarks）；描述同步披露批量上限、幂等与「大批量建议分批」。验证：`npm --prefix mcp test` 中 marks schema/描述断言用例全绿。
- [x] 1.2 `mcp/src/docs/manager.ts`：新增批量写入通道——区间/条件批量解析目标行号后逐行经既有 mark/unmark worker 通道写入（条件批量复用过滤分页通道取命中行号）；清单经 `markBits` 分块扫描收集。行数守卫 `MAX_BATCH_MARKS = 10_000`（常量，超限在循环前拒绝，不部分写入）。验证：新增 manager 级用例（区间批量、条件批量标记/取消、清单、超限拒绝）。
- [x] 1.3 批量语义用例：含端点、非法区间拒绝、空条件拒绝（标记与取消两形态）、条件无命中成功（written=0）、幂等重复批量、批量后 markedCount/listMarks/元信息总数三方一致。验证：用例全绿。
- [x] 1.4 错误映射用例：`mapEngineError` 对 IO_ERROR/DIRECT_OPEN_FAILED 的 `osError` 数字形态渲染 `os error N`（字符串形态保持兼容）；码表 21–24 的映射断言（21 → TOOL_FAILED 含 offset；23 → TOOL_FILE_NOT_FOUND；22/24 → TOOL_FAILED 含 entry 信息）；`exportErrorToToolError` 改用 `EngineCode.IoError` 与统一 osError 渲染 helper 后既有导出失败文案断言不变。验证：用例全绿。

## 2 export 一致口径（spec delta：mcp/export）

- [x] 2.1 `mcp/src/tools/export.ts`：描述修正——移除与 rows "byte-identical" 的失真表述，改为「未截断行逐字节一致、超长行导出完整原文、行读取按截断口径返回」。验证：描述关键句断言用例更新后全绿。
- [x] 2.2 超长行对照用例：构造 >2000 字符消息行，断言 rows 返回截断（`truncated` + `originalLength`）且导出文件该行为完整原文。验证：用例全绿。

## 3 收尾联动

- [x] 3.1 schema 与描述逐项核对（AGENTS §2.7）：marks/export 两工具的入参必填可选、类型、取值域、描述文案与实现一致，核对结论以显式断言固化。验证：断言用例全绿。
- [x] 3.2 契约版本确认：marks 入参/出参为增量扩展，`CONTRACT_VERSION` 不递增；`info` 契约版本用例维持现状。验证：版本断言用例全绿。
- [x] 3.3 数字联动：mcp 用例数变化后同批更新 `docs/TESTING.md` §0 基线表与双 README 徽章/状态行。验证：数字与实际跑出的基线一致。

## 4 全量验证与部署

- [x] 4.1 `npm --prefix mcp test` 全量（含发现链回退定点用例）零新增失败；已知 skip 类别如实报口径。验证：全量输出。
- [x] 4.2 按 AGENTS §2.7 部署：备份 `D:\06.install\LogcatUse\logcat-mcp\dist` → 同步 wt 构建产物 → 冒烟（工具清单齐全 + marks 批量与 export 描述关键文案显式断言）。验证：冒烟断言全部通过，汇报备份位置与同步清单。

## Workflow follow-up（非跟踪项）

- 用户验收通过后：`git merge wt/mcp-hygiene-a-batch` 合入 master → `openspec archive mcp-hygiene-a-batch` → 清除 worktree。
- 同批归档探索笔记：无（本刀直接从盘点笔记立项，无独立探索笔记）。
- 盘点笔记刷新（可与归档同批）：`2026-12-06-MCP-CAPABILITY-BACKLOG.md` 将 A4/A6/A7 标已落地、A2/C5/A13 标已落地（随近期 change）。
