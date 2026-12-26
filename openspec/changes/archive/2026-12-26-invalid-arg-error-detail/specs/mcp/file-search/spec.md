# Spec Delta：mcp/file-search

## ADDED Requirements

### Requirement: 上下文行上限的对外披露

`rgsearch` 的工具描述与 `before` / `after` 入参描述 SHALL 写明上下文行硬帽为前后各 10 行，并说明两者各自独立计算、越界会被拒绝；SHALL 说明二者是「每个命中前后附带的行数」而非行号区间。描述 MUST NOT 让调用方只能通过试错发现该上限。该披露 SHALL 以显式断言测试固化（描述含上限数值）。

#### Scenario: 描述披露上下文上限

- **WHEN** 检视 rgsearch 的工具描述与 `before` / `after` 入参描述
- **THEN** 均写明前后各至多 10 行，且说明两侧独立计算

#### Scenario: 上限披露由测试固化

- **GIVEN** 描述一致性测试集
- **WHEN** 运行描述断言
- **THEN** 断言在描述缺少上限数值时失败

### Requirement: 参数错误的可读透传

取值域类参数拒绝 SHALL 以错误码 `TOOL_FAILED` 返回，错误描述 SHALL 同时给出**引擎归属字段名**与**引擎给出的约束原因原文**（含硬帽数值），使调用方能判断哪一侧越界、上限多少；MUST NOT 只返回合并字段名（如 `before/after`）而无约束说明。引擎未提供原因（不同代产物）时 SHALL 降级为仅字段名，MUST NOT 伪造数值。

#### Scenario: 越界错误含字段与上限

- **GIVEN** 任意可搜索路径
- **WHEN** 以 `before` 为 11 调用 rgsearch
- **THEN** 返回 `TOOL_FAILED`，错误描述含字段名 `before` 与上限数值 10

#### Scenario: 后置越界同样可辨识

- **GIVEN** 任意可搜索路径
- **WHEN** 以 `after` 为 11 调用 rgsearch
- **THEN** 返回 `TOOL_FAILED`，错误描述含字段名 `after` 与上限数值 10，且不含合并字段名 `before/after`

#### Scenario: 原因缺失时降级不伪造

- **GIVEN** 被测引擎产物在参数错误中不提供原因键
- **WHEN** 以越界取值调用 rgsearch
- **THEN** 返回 `TOOL_FAILED`，错误描述仅含字段名，不出现任何自行编造的数值
