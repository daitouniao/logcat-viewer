# Proposal: invalid-arg-error-detail

## Why

`rgsearch` 的 `before` / `after` 每个方向硬帽 10 行，但这条约束既不在工具描述也不在主规范里；越界后用户只看到：

```text
TOOL_FAILED: Invalid argument: before/after
```

既没有上限数值，也没有说是 `before` 还是 `after` 越界，更看不到自己传了多少（引擎 `invalid_arg` 只带 `field` 与 `reason`，映射层又把 `reason` 丢掉）。维护者实测复现即此形态，且同类模糊文案对 `maxHits`、`offset` 等一切参数类拒绝普遍存在（`mcp` 规范「取值域硬帽…原样透传引擎错误」与现状不符：现状把原因丢了，不算原样透传）。

## What Changes

- 引擎参数类拒绝把「越界的一侧」拆成独立字段：`before` 与 `after` 各自校验、各自拒绝（不再合并成 `before/after`）。
- 宿主映射层把参数类拒绝渲染为「字段名 + 约束原文」：`Invalid argument: before (must not exceed 10)`，错误码保持 `TOOL_FAILED` 不变；引擎未提供原因（不同代产物）时降级为仅字段名。
- 导出受理守卫对 `Invalid argument: ` 前缀的字符串切片解析改为读取结构化字段，避免文案演进破坏 `format` / `columns` 分流。
- `rgsearch` 工具描述与 `before` / `after` 入参描述披露硬帽数值 10，并强调两者是「上下文行数」而非行号区间。
- 规范补口径：`logcore/raw-search` 写明硬帽数值与「指明越界一侧」；`mcp/file-search` 新增「上下文上限对外披露」与「参数错误可读透传」两项要求。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `logcore/raw-search`：上下文行窗口要求补硬帽数值与越界侧归属（现行文只写「超出引擎硬帽」）。
- `mcp/file-search`：新增上下文上限的对外披露要求、参数错误可读透传要求。

## Impact

- 代码：`crates/core/src/raw_search.rs`（校验拆分与字段名）、`mcp/src/logcore/codes.ts`（文案模板）、`mcp/src/docs/manager.ts`（结构化分流）、`mcp/src/tools/rgsearch.ts`（描述）、对应测试与部署冒烟断言。
- 对外行为：错误文案变更属公开契约（码不变、成功路径零变化）；工具描述新增上限字样，需同步描述一致性断言与部署冒烟检查项。
- 不做（本 change 范围外）：不调整上限数值（保持 10）、不给 `rgsearch` 增响应体积截断、不处理「GBK 大文件未走转码」旁证、不引入「越界当前值」回显（需引擎新增参数，另议）。
- 风险点：仓库内按前缀解析该文案的消费方（`mcp/src/docs/manager.ts`）必须同批改；客户端若对文案做正则匹配，只增不减的附加说明属低风险。
