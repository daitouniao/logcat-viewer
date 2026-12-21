# Spec Delta: mcp/log-access

## ADDED Requirements

### Requirement: 过滤条件的容器形状校验

服务端 SHALL 在接受过滤条件的入口触碰引擎之前校验容器形态：对象列（`pids`、`tids`、`tags`、`sessions`、`messageCounters`、`noars`、`ecus`、`apids`、`ctids`、`types`、`subtypes`、`msg`）SHALL 为对象（形如 `{"values":[123]}`），数组列（`levels`、`minutes`、`crashKinds`）SHALL 为数组，`timeRange` SHALL 为对象，`markedOnly` SHALL 为布尔。形状不符时 SHALL 以参数错误拒绝（错误码取 `TOOL_FAILED`），错误描述 SHALL 点明不合规的列名、期望形状与一条符合期望的示例。形状合规的条件 SHALL 原样透传引擎，既有取值级校验与错误描述不变。

#### Scenario: 对象列传裸数组被拒并给出期望形状

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"pids":[123]}`
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述点明列名 `pids`、期望的对象形态与一条符合期望的示例，且未向引擎发起查询

#### Scenario: 数组列传对象形态被拒

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"levels":{"values":[3]}}`
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述点明列名 `levels` 与数组形态期望

#### Scenario: 时间区间传非对象形态被拒

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"timeRange":"12-21 10:00:00"}`
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述点明 `timeRange` 期望的形状，且不被报为「空条件被拒绝」

#### Scenario: 仅看标记传非布尔被拒

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"markedOnly":1}`
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述点明 `markedOnly` 期望布尔值，且不被报为「空条件被拒绝」

#### Scenario: 形状合规的等价写法不被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"pids":{"values":[123]}}` 或 `{"levels":[3]}`
- **THEN** 服务端按既有条件语义返回命中结果，不因本校验新增拒绝

#### Scenario: 多列形状不合规时点明不合规列

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交同时含多处形状不合规列的条件
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述至少点明其中一个不合规列名及其期望形状

#### Scenario: 各接受过滤条件的入口口径一致

- **GIVEN** 客户端已打开一个日志文档，并持有一份形状不合规的过滤条件
- **WHEN** 客户端分别将该条件用于条件计数查询、分页读行、统计聚合、按条件批量标记与导出
- **THEN** 各入口均返回同一口径的形状错误结果，均未向引擎发起查询

### Requirement: 过滤条件的未知列名提示

服务端 SHALL 在接受过滤条件的入口校验顶层键属已知集合（上述列键与 `timeRange` / `markedOnly`）；出现未知顶层键时 SHALL 以参数错误拒绝（错误码取 `TOOL_FAILED`），错误描述 SHALL 点明该键并列出可用列名，SHALL NOT 只回不含键名的泛化失败文案。对象列内部的嵌套键与取值元素级校验 SHALL 仍由引擎承担，其拒绝原因 SHALL 原样保留。

#### Scenario: 未知列名被拒并列出可用列

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"pid":[123]}`
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述点明 `pid` 为未知列名并列出可用列名

#### Scenario: 嵌套键拼写错误仍由引擎拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交条件 `{"pids":{"value":[123]}}`
- **THEN** 服务端返回错误结果，错误描述保留引擎给出的拒绝原因，不新增宿主侧嵌套键校验
