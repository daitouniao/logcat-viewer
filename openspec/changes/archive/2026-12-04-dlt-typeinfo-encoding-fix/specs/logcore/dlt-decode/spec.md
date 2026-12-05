# logcore/dlt-decode Specification

## MODIFIED Requirements

### Requirement: payload 分派与级别映射

记录 payload SHALL 按消息类型分派：普通 verbose 消息按参数个数逐个解析参数并产出参数文本，参数类型 SHALL 按 AUTOSAR 官方 TypeInfo 类型位识别（字符串、有符号整数、无符号整数、浮点、布尔、原始字节六类），MUST NOT 使用自定义类型编码；定长数值类型的数据宽度 SHALL 由同一字段的宽度声明确定。字符串参数末尾的终止 NUL SHALL 不进入正文；参数字节不足时 SHALL 按损坏记录处理；参数类型未被识别时 SHALL 将该参数及其后剩余字节按原始字节十六进制呈现并停止后续参数，MUST NOT 因此判记录损坏。non-verbose 消息产出「十进制标识 + 原始字节十六进制」文本（本代不做 FIBEX 驱动的全解析）；控制消息产出「服务名或十进制标识 + 原始字节十六进制」文本。级别列 SHALL 仅在消息类型为日志类时由消息子类型映射为六级之一，其余消息类型（应用跟踪、网络跟踪、控制）级别 SHALL 为空。Tag SHALL 取应用标识与上下文标识的复合；记录未携带扩展头时 Tag 为空。

#### Scenario: verbose 参数文本

- **GIVEN** 一条 verbose 记录含若干已知类型参数
- **WHEN** 解码执行
- **THEN** 各参数按类型解析为文本并按序拼入消息正文

#### Scenario: 字符串参数按文本呈现

- **GIVEN** 一条 verbose 记录，参数类型声明为字符串类型（AUTOSAR 官方 TypeInfo），内容为 ASCII 文本
- **WHEN** 解码执行
- **THEN** 消息正文为该字符串文本，MUST NOT 降级为原始字节十六进制

#### Scenario: 字符串尾部 NUL 不进入正文

- **GIVEN** 一条 verbose 记录，字符串参数声明长度包含末尾终止 NUL
- **WHEN** 解码执行
- **THEN** 正文不含该 NUL 字符，其余字符按原值呈现

#### Scenario: 未识别参数类型降级为十六进制

- **GIVEN** 一条 verbose 记录，某参数的类型位不属于已识别类型
- **WHEN** 解码执行
- **THEN** 该参数及其后剩余字节以十六进制呈现，解码继续产出该行且不计损坏跳过

#### Scenario: non-verbose 十六进制回退

- **GIVEN** 一条 non-verbose 记录（无参数类型信息）
- **WHEN** 解码执行
- **THEN** 消息正文为十进制标识与原始字节十六进制文本，不依赖外部 FIBEX 描述

#### Scenario: 控制消息

- **GIVEN** 一条控制类记录，服务标识已知
- **WHEN** 解码执行
- **THEN** 消息正文以服务名开头并附原始字节十六进制；服务标识未知时以十进制标识开头

#### Scenario: 非日志类级别为空

- **GIVEN** 一条应用跟踪或控制类记录
- **WHEN** 解码执行
- **THEN** 该行级别列为空，Tag 与消息正文照常产出
