# logcore/dlt-decode Specification

## MODIFIED Requirements

### Requirement: payload 分派与级别映射

记录 payload SHALL 按消息类型分派：普通 verbose 消息按参数个数逐个解析参数并产出参数文本，参数类型 SHALL 按 AUTOSAR 官方 TypeInfo 类型位识别（字符串、有符号整数、无符号整数、浮点、布尔、原始字节六类），MUST NOT 使用自定义类型编码；定长数值类型的数据宽度 SHALL 由同一字段的宽度声明确定。字符串参数末尾的终止 NUL SHALL 不进入正文；参数字节不足时 SHALL 按损坏记录处理；参数类型未被识别时 SHALL 将该参数及其后剩余字节按原始字节十六进制呈现并停止后续参数，MUST NOT 因此判记录损坏。non-verbose 消息产出「十进制标识 + 原始字节十六进制」文本（本代不做 FIBEX 驱动的全解析）；控制消息产出「服务名或十进制标识 + 原始字节十六进制」文本。级别列 SHALL 仅在消息类型为日志类时由消息子类型映射为六级之一，其余消息类型（应用跟踪、网络跟踪、控制）级别 SHALL 为空。Tag 元数据 SHALL 取应用标识与上下文标识的复合，供 tag 条件与兼容消费使用；记录未携带扩展头时为空。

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
- **THEN** 该行级别列为空，Tag 元数据与消息正文照常产出

### Requirement: 规范文本形态与列语义

解码产物 SHALL 为 UTF-8 无 BOM 规范文本，一行一消息；真实换行 SHALL 转义为字面转义序列以保证行边界不破坏。行首 SHALL 为可识别的时间戳形态（连字符分隔日期 + 固定六位小数秒），时间取存储头时间原值显示、MUST NOT 做时区换算。时间之后 SHALL 依次为 ECU、Session、消息计数、Noar、APID、CTID、消息类型、消息子类型八个固定字段段，其后为消息正文；字段段顺序与段数对所有记录一致，缺失字段 SHALL 以固定缺省占位呈现，MUST NOT 省略对应段。无扩展头记录的应用标识、上下文标识、消息类型与消息子类型 SHALL 以缺省占位呈现，Noar SHALL 为零。解码产物的列语义 SHALL 为：时间列取行首时间；ECU 列取存储头 ECU；Session 列取扩展字段中的会话标识；消息计数列取标准头计数；Noar 列取扩展头参数个数；Type 列取消息类型；Subtype 列取消息子类型；APID 列与 CTID 列分别取应用标识与上下文标识；级别列取映射结果；消息列取解码正文。复合 Tag 不再作为列，仅保留为元数据。

#### Scenario: 规范行形态

- **GIVEN** 一条已知内容的记录
- **WHEN** 解码完成
- **THEN** 产出行行首时间戳可被行首识别命中，其后八个字段段按声明顺序排列，秒为固定六位小数

#### Scenario: 规范行含完整字段段

- **GIVEN** 一条含扩展头、ECU 与会话标识的完整记录
- **WHEN** 解码完成
- **THEN** 行首时间戳可被行首识别命中且秒为固定六位小数，其后依次为 ECU、Session、消息计数、Noar、APID、CTID、消息类型、消息子类型八段，最后为消息正文

#### Scenario: 无扩展头记录的字段占位

- **GIVEN** 一条不含扩展头的记录
- **WHEN** 解码完成
- **THEN** 行仍包含八个固定字段段，APID、CTID、消息类型与消息子类型为缺省占位，Noar 为零，ECU 与消息计数照常产出，级别列与复合 Tag 元数据为空

#### Scenario: 换行转义

- **GIVEN** 一条 payload 内含真实换行的记录
- **WHEN** 解码执行
- **THEN** 换行以字面转义序列呈现，产出行仍为一行一消息，消息正文不跨行

#### Scenario: 时间不换算时区

- **GIVEN** 存储头时间为 UTC 原值
- **WHEN** 解码执行
- **THEN** 产出行时间按原值显示，不做本地时区换算

#### Scenario: 十一列取值

- **GIVEN** 一条已知 ECU、会话标识、消息计数、Noar、APID、CTID、消息类型与消息子类型的记录
- **WHEN** 宿主按列声明读取该行
- **THEN** 十一列各自取到对应字段值，缺少字段的列为空，消息列为解码正文

### Requirement: 外部导出文本直读

dlt-viewer 导出的 ASCII 文本 SHALL 作为 DLT 文本源原样直读：plan 阶段在文本嗅探判为文本后，SHALL 对样本执行 DLT 导出行首形态匹配（可选数字索引 + 斜杠分隔日期），命中时判 `format = Dlt` 且路由为本地直读，使列声明在受理骨架期即为 DLT 列集；行首识别 SHALL 同时接受 logcat 文本形态与外部导出形态。列提取 SHALL 按外部导出行形态执行：ECU、Session、消息计数、Noar、消息类型、消息子类型、APID、CTID 各自成列，级别取子类型字段，正文取载荷段；复合 Tag 仅作元数据，MUST NOT 作为列呈现。外部导出文本的原文 SHALL 保持文件原值，MUST NOT 改写为自研解码规范行；MUST NOT 复用 `.dlt` 二进制解码器。外部导出文本的编码判定按普通文件源执行。外部导出文本的时间显示 SHALL 按文件原值，与自研解码通道的时间形态差异 SHALL 被接受，两通道 MUST NOT 追求口径一致。

#### Scenario: plan 阶段判出外部导出形态

- **GIVEN** 一份 dlt-viewer 导出的 ASCII 文本，嗅探判为文本
- **WHEN** plan 执行
- **THEN** 行首形态匹配命中，`format = Dlt`、路由为本地直读，受理骨架的列声明即为十一列 DLT 列集

#### Scenario: 外部导出文本打开

- **GIVEN** 一份 dlt-viewer 导出的 ASCII 文本完成装载
- **WHEN** 宿主读取行与列
- **THEN** 各列按导出行字段取值，行数与导出行数一致，原文与文件该行一致

#### Scenario: 行首双形态并存

- **GIVEN** 一次获取会话中先后打开 logcat 文本与外部导出文本
- **WHEN** 各自解析
- **THEN** 两种行首形态均被识别，互不误判
