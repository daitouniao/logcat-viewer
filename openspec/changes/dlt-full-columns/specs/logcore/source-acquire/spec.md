# logcore/source-acquire Specification

## MODIFIED Requirements

### Requirement: 列声明下发

列集 SHALL 由 core 按源格式组装并随源描述下发，宿主 MUST 按列声明的稳定标识渲染表头、执行导出与标记，不得按列位置索引。列标识 MUST 跨版本稳定。logcat 源的列集 SHALL 保持既有集合不变；DLT 源的列集 SHALL 为固定集合（时间、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、级别、消息），不含进程号、线程号与复合 Tag 列，行序不作为数据列下发。

#### Scenario: 按声明渲染表头

- **GIVEN** commit 返回的描述携带列声明
- **WHEN** 宿主重建表头
- **THEN** 列数与顺序与声明一致，且后续按列标识取值不因列集变化而错位

#### Scenario: 格式切换列集

- **GIVEN** 同一次宿主会话中先后打开 logcat 源与 DLT 源
- **WHEN** 宿主按各自描述重建表头
- **THEN** 两个列集各自与声明一致，logcat 列集与既有集合一致，DLT 列集为十一列且不含进程号、线程号与复合 Tag 列，按列标识取值互不错位

#### Scenario: DLT 列标识稳定

- **GIVEN** 同一 DLT 源先后被两个版本一致的宿主打开
- **WHEN** 宿主按列标识取值
- **THEN** 各列标识与声明一致，不因列位置或宿主实现变化而改变含义
