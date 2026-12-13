# Spec Delta: logcore/source-acquire

## MODIFIED Requirements

### Requirement: 列声明下发

列集 SHALL 由 core 按源格式组装并随源描述下发，宿主 MUST 按列声明的稳定标识渲染表头、执行导出与标记，不得按列位置索引。列标识 MUST 跨版本稳定。每个列声明 SHALL 携带稳定标识、文案键、建议宽度与缺省可见标记；缺省可见标记 SHALL 表达该列在该源格式下是否默认呈现，宿主无持久化显隐记录时 MUST 以其为准。logcat 源的列集 SHALL 保持既有集合不变，各列缺省可见。DLT 源的列池 SHALL 为固定集合（时间、时间戳、ECU、会话标识、消息计数、Noar、类型、子类型、APID、CTID、级别、Payload），其中缺省可见列为时间、时间戳、ECU、类型、子类型、APID、CTID 与 Payload，会话标识、消息计数、Noar 与级别列缺省不可见；列池不含进程号、线程号与复合 Tag 列。行序号列 MUST NOT 作为数据列下发。

#### Scenario: 按声明渲染表头

- **GIVEN** commit 返回的描述携带列声明
- **WHEN** 宿主重建表头
- **THEN** 列数与顺序与声明一致，且后续按列标识取值不因列集变化而错位

#### Scenario: 格式切换列集

- **GIVEN** 同一次宿主会话中先后打开 logcat 源与 DLT 源
- **WHEN** 宿主按各自描述重建表头
- **THEN** 两个列集各自与声明一致，logcat 列集与既有集合一致，DLT 列池为十二列且缺省可见八列，均不含进程号、线程号与复合 Tag 列，按列标识取值互不错位

#### Scenario: DLT 列标识稳定

- **GIVEN** 同一 DLT 源先后被两个版本一致的宿主打开
- **WHEN** 宿主按列标识取值
- **THEN** 各列标识与声明一致，不因列位置或宿主实现变化而改变含义

#### Scenario: 缺省可见标记随列声明下发

- **GIVEN** 宿主打开一个 DLT 源且本机无该源格式的显隐记录
- **WHEN** 宿主按列声明渲染
- **THEN** 呈现时间、时间戳、ECU、类型、子类型、APID、CTID 与 Payload 八列，会话标识、消息计数、Noar 与级别列不呈现，宿主仍可按列标识取到这些隐藏列的取值
