# Spec Delta: next/log-view-rendering

## ADDED Requirements

### Requirement: 表头与可见列一一对应

列标题 SHALL 与当前可见数据列一一对应：每个可见数据列 MUST 有对应表头并呈现该列的列文案，MUST NOT 出现有数据列而缺表头的空白列位，MUST NOT 残留已隐藏列的表头。表头的显隐与位置 SHALL 随列集变化、列宽拖拽同步更新；语言切换后每个表头 SHALL 按列声明的文案键刷新。

#### Scenario: DLT 缺省八列表头齐全

- **GIVEN** 已装载 DLT 文件且缺省可见列生效
- **WHEN** 用户查看列标题
- **THEN** 时间、时间戳、ECU、类型、子类型、APID、CTID 与 Payload 各有一个表头，顺序与可见列一致，不存在只有数据或只有列宽而无表头的列位

#### Scenario: 隐藏列的表头即时消失

- **GIVEN** 时间戳列处于可见状态
- **WHEN** 用户取消勾选时间戳列
- **THEN** 该列表头与数据同时消失，其后各表头左移补齐

#### Scenario: 语言切换刷新每个表头

- **GIVEN** 已装载 DLT 文件且时间戳列可见
- **WHEN** 用户切换界面语言
- **THEN** 每个表头按列声明的文案键刷新，时间戳表头在中文为「时间戳」、英文为 Timestamp
