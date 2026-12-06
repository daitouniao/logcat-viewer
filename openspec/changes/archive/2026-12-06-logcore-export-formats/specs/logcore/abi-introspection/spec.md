# Spec Delta

## MODIFIED Requirements

### Requirement: 自省入口与返回形状

引擎 SHALL 提供无需源句柄、在任意引擎状态下可调用的自省入口，导出符号为 `logcore_abi_info`，成功返回 UTF-8 JSON 对象文本，至少含 `abiVersion`（整数）、`engineVersion`（字符串）与 `capabilities`（字符串数组）三个键。ABI 兼容版本 SHALL 为整数；引擎版本 SHALL 为可展示的版本串；能力标识集合 SHALL 为无重复的字符串集合并按字典序输出。调用 MUST NOT 改变引擎状态、事件队列或任何源的行为。成功返回的缓冲 MUST 由消费方经既有字符串释放入口交还。

#### Scenario: 无源句柄可调用

- **GIVEN** 引擎已加载但没有任何源句柄
- **WHEN** 调用方请求自省信息
- **THEN** 返回成功结果，含 ABI 兼容版本、引擎版本与能力标识集合

#### Scenario: 调用不改变引擎状态

- **GIVEN** 引擎处于任一状态且存在活动源
- **WHEN** 调用方请求自省信息后读取该源的状态与事件
- **THEN** 源的状态与事件保持调用前的结果，自省调用不产生新事件

#### Scenario: 返回字段齐全

- **GIVEN** 自省入口可调用
- **WHEN** 调用方解析返回结果
- **THEN** `abiVersion` 为整数，`engineVersion` 为非空版本串，`capabilities` 为无重复字符串集合且按字典序排列

#### Scenario: 首版取值

- **GIVEN** 首版引擎构建
- **WHEN** 调用方请求自省信息
- **THEN** `abiVersion` 为 1，`capabilities` 按字典序且无重复，其具体标识集合随构建实际支持的能力变化，不由规范固定枚举
