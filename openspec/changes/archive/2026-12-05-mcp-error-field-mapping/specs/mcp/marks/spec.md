# Spec Delta

## ADDED Requirements

### Requirement: 标记写入错误的字段指向

标记写入被拒且失败原因指向行号字段时，错误描述 SHALL 指明出错的参数字段；错误码仍取 `TOOL_FAILED`，标记集 SHALL 不发生变化。

#### Scenario: 行号越界的错误描述指明行号字段

- **GIVEN** 客户端已打开一个总行数为 N 的日志文档
- **WHEN** 客户端以大于 N 的行号请求标记该行
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述中指明出错的行号字段，标记集不发生变化

#### Scenario: 行号非法被拒时同样指明行号字段

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端以行号 0、负数或非整数请求标记该行
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述中指明出错的行号字段
