# Spec Delta

## ADDED Requirements

### Requirement: 时间区间过滤参与聚合

统计分布聚合 SHALL 接受与条件计数查询同口径的 `timeRange` 过滤条件：取 `{from?, to?}`，端点格式为 `MM-DD HH:MM:SS`，闭区间，至少一端非空。仅携带时间区间时 MUST NOT 被判为空条件拒绝；端点格式非法、起始晚于结束或两端均空时 SHALL 以 `TOOL_FAILED` 拒绝，错误描述保留引擎拒绝原因。时间区间与其它条件组合时 SHALL 按维度相交聚合。

#### Scenario: 仅时间区间聚合

- **GIVEN** 客户端已打开一个日志文档，其内存在不同时间的行
- **WHEN** 客户端仅携带 `timeRange` 请求按级别聚合
- **THEN** 服务端返回区间内各级别命中行数，请求不被判为空条件拒绝

#### Scenario: 时间区间与列条件相交聚合

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端同时携带时间区间与级别条件请求聚合
- **THEN** 聚合计数只统计同时满足两个条件的行

#### Scenario: 非法时间区间聚合被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端携带非法端点或起始晚于结束的 `timeRange` 请求聚合
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，不返回部分聚合
