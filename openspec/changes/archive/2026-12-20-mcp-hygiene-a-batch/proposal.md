# Proposal

## Why

MCP 盘点笔记（`2026-12-06-MCP-CAPABILITY-BACKLOG.md`）A 批卫生项中，仍有三项实际开放（A2 descriptor 元信息、C5 UTF-16 编码枚举、A13 文档口径校正经代码复核均已落地，不在本刀范围）：

1. **`marks` 只有单行写入**：AI 想「标记所有崩溃行」「标记某区间」只能逐行循环调用，1 万命中就是 1 万次工具调用——这是分析面（crashes/summarize 已落地）之后最明显的调用成本缺口；
2. **错误映射三处残余**：引擎 `IO_ERROR`/`DIRECT_OPEN_FAILED` 的 `osError` 是原始数字（`crates/core/src/error.rs` 以 `raw_os_error()` 下发），`codes.ts` 却按字符串判型，失败时只显示 "unknown error"；引擎码 `DLT_DECODE_FAILED=21` 未入 `EngineCode` 表，落到 default 分支成无定位通用文案；`manager.ts` 导出路径另有一套内联 IO 映射，与 `codes.ts` 两套并存；
3. **export 描述与 spec 的「一致」表述失真**：`rows` 对超 2000 字符消息截断（`MAX_TEXT_CHARS`），export 写完整原文——工具描述却声称与 rows「byte-identical」，`mcp/export` spec 的「导出内容与查询口径一致」要求同样写成「逐字节一致」。这不是措辞瑕疵：按现 spec 文本，一条超长行即构成规范违反，而实际行为（export 写原文）才是正确口径。

三项均无引擎阻塞（core `mark`/`unmark`/`mark_bits` 原语已具备），打包一个 change 一次清账。

## What Changes

- **`marks` 批量能力**（capability `mcp/marks` 修改）：
  - 新增区间批量标记 / 取消标记（行号区间含端点，单次行数设上限守卫）；
  - 新增按过滤条件批量标记与取消标记（2026-12-20 拍板对称落地；filter 形状与 `search` 一致，命中行数受同一上限守卫，超限拒绝并提示先计数）；
  - 新增标记清单返回（复用引擎 `mark_bits` 读原语，返回当前全部标记行号，行数受上限守卫）；
  - 既有单行动作、导航、清空语义不变，入参为纯增量扩展。
- **错误映射残余收尾**（无规范级变更，实现修正 + 测试）：
  - `IO_ERROR` / `DIRECT_OPEN_FAILED` 的 `osError` 按数字渲染（`os error N`），字符串形态保持兼容；
  - `EngineCode` 表补 `DLT_DECODE_FAILED=21` 并给出可定位的错误描述；
  - 合并 `manager.ts` 导出路径的内联 IO 映射到 `codes.ts` 统一映射，宿主只保留一套引擎错误映射。
- **export 一致口径修正**（capability `mcp/export` 修改）：
  - spec delta 修正「导出内容与查询口径一致」要求：文本导出恒为完整记录原文；与分页读取的一致性表述改为「未截断行逐字节一致，超长行导出为完整原文、行读取按其截断口径返回（带截断标记与原始长度）」；
  - `export` 工具描述同步修正（移除与 rows "byte-identical" 的失真表述）；
  - 补超长行（>2000 字符）对照用例：rows 截断 + originalLength，export 文件含完整原文。
- **收尾联动**：`mcp` 用例数变化后同批更新 `docs/TESTING.md` 基线表与双 README 徽章/状态行（AGENTS §3.4 数字联动）；工具描述与入参 schema 逐项核对（AGENTS §2.7）；apply 收口后按 §2.7 部署。

**本刀不做**：A9 进度/取消可观察、A10 会话可靠性、A11 stderr 诊断日志、A12 部署可观测（中成本项，维持独立排期）。

## Capabilities

- **Modified Capabilities**：
  - `mcp/marks`：标记写入要求扩展批量动作（区间批量、按条件批量、标记清单），新增上限守卫与参数校验口径；
  - `mcp/export`：「导出内容与查询口径一致」要求的表述修正（超长行口径），行为本身（导出写原文）不变。
- **New Capabilities**：无。

## Impact

- **代码**：`mcp/src/tools/marks.ts`（入参/出参 schema、描述、handler）、`mcp/src/tools/export.ts`（描述）、`mcp/src/logcore/codes.ts`（码表与映射）、`mcp/src/docs/manager.ts`（合并内联映射、批量写入通道）；Rust 引擎零改动。
- **契约**：`marks` 入参/出参为增量扩展（旧调用形态与语义不变），契约版本不递增；`export` 对外行为不变。
- **测试**：`mcp/` 用例新增（批量三动作的守卫与幂等、osError 数字渲染、DLT 码 21 映射、超长行对照）；基线数字联动更新。
- **部署**：apply 收口后按 AGENTS §2.7 部署至 `D:\06.install\LogcatUse\logcat-mcp\`（备份 dist → 同步 → 冒烟含描述断言）；不涉及 `vendor/logcore.dll`。
