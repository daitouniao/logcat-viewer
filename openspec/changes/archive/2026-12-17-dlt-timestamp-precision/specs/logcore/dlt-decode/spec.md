# Spec Delta: logcore/dlt-decode

## MODIFIED Requirements

### Requirement: 规范文本形态与列语义

解码产物 SHALL 为 UTF-8 无 BOM 规范文本，一行一消息；真实换行 SHALL 转义为字面转义序列以保证行边界不被破坏。行首 SHALL 为可识别的时间戳形态（连字符分隔日期 + 固定六位小数秒），时间取存储头时间原值显示、MUST NOT 做时区换算。时间之后 SHALL 依次为 ECU、Session、消息计数、Noar、APID、CTID、消息类型、消息子类型八个固定字段段，其后为消息正文；字段段顺序与段数对所有记录一致，缺失字段 SHALL 以固定缺省占位呈现，MUST NOT 省略对应段。无扩展头记录的应用标识、上下文标识、消息类型与消息子类型 SHALL 以缺省占位呈现，Noar SHALL 为零。ECU 列取值 SHALL 为：扩展头置 WEID 位且 WEID 携带的 ECU id（截 NUL、去尾空白）非空且全为可打印非空白字符时取该值；该值为空或含不可打印字符时 SHALL 回退取存储头 ECU；扩展头未置 WEID 位时取存储头 ECU，与官方查看器口径一致。下游消费（ECU 条件过滤、聚合维度取值、上下文注册映射键）SHALL 一律使用该 ECU 现值。解码产物的列语义 SHALL 为：时间列取行首时间；时间戳列取标准头扩展的相对时间戳（标准头标志位置 WTMS 位时存在，0.1 毫秒计数原值），与官方查看器的 Timestamp 列**数据来源同源（同一 tm 计数）**，本需求不约束该列的呈现精度，WTMS 未置位时该列为空、MUST NOT 用存储头时间替代或换算补值；ECU 列取 ECU 现值（WEID 优先）；Session 列取扩展字段中的会话标识；消息计数列取标准头计数；Noar 列取扩展头参数个数；类型列取消息类型；子类型列取消息子类型；APID 列取应用标识；CTID 列取上下文标识，上下文注册映射命中时取映射长名（口径见「上下文注册缓存与长短名替换」）；级别列取映射结果；Payload 列取解码正文。复合 Tag 不再作为列，仅保留为元数据，取应用标识与上下文标识现值（映射替换后为长名）的复合。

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
- **THEN** 时间、ECU、Session、消息计数、Noar、类型、子类型、APID、CTID、级别与 Payload 十一列各自取到对应字段值，缺少字段的列为空，CTID 列为上下文标识或注册映射命中的长名，Payload 列为解码正文

#### Scenario: 时间戳列与时间列同一时刻

- **GIVEN** 一条 htyp 置 WTMS 位、tm 计数对应 7.2453 秒、存储头为固定秒与微秒的记录
- **WHEN** 宿主读取该行的时间列与时间戳列
- **THEN** 时间列按存储头时间原值格式化、MUST NOT 做时区换算，时间戳列为 tm 相对时间原值；两列来源独立、MUST NOT 相互换算或强制为同一时刻

#### Scenario: 微秒不足六位零填充

- **GIVEN** 一条 htyp 未置 WTMS 位、存储头时间非零的记录
- **WHEN** 宿主读取该行的时间戳列
- **THEN** 时间戳列为空，MUST NOT 呈现任何 `秒.微秒` 形态或折算补值

#### Scenario: 含 WEID 时 ECU 列取扩展头值

- **GIVEN** 一条 htyp 置 WEID 位、扩展头 ECU id 为 `NAV`、存储头 ECU 为 `MOBI` 的记录
- **WHEN** 解码执行
- **THEN** 行内 ECU 字段段为 `NAV`，列池的 ECU 列同值

#### Scenario: 无 WEID 时 ECU 列取存储头值

- **GIVEN** 一条 htyp 未置 WEID 位、存储头 ECU 为 `MOBI` 的记录
- **WHEN** 解码执行
- **THEN** 行内 ECU 字段段为 `MOBI`

#### Scenario: WEID 置位但值为空时回退存储头

- **GIVEN** 一条 htyp 置 WEID 位、WEID 字段全零（或含不可打印字符）、存储头 ECU 为 `MOBI` 的记录
- **WHEN** 解码执行
- **THEN** 行内 ECU 字段段为 `MOBI`，ECU 条件过滤与聚合维度取值同样使用 `MOBI`
