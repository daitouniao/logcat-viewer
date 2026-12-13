# Spec Delta: logcore/dlt-decode

## MODIFIED Requirements

### Requirement: 规范文本形态与列语义

解码产物 SHALL 为 UTF-8 无 BOM 规范文本，一行一消息；真实换行 SHALL 转义为字面转义序列以保证行边界不破坏。行首 SHALL 为可识别的时间戳形态（连字符分隔日期 + 固定六位小数秒），时间取存储头时间原值显示、MUST NOT 做时区换算。时间之后 SHALL 依次为 ECU、Session、消息计数、Noar、APID、CTID、消息类型、消息子类型八个固定字段段，其后为消息正文；字段段顺序与段数对所有记录一致，缺失字段 SHALL 以固定缺省占位呈现，MUST NOT 省略对应段。无扩展头记录的应用标识、上下文标识、消息类型与消息子类型 SHALL 以缺省占位呈现，Noar SHALL 为零。ECU 列取值 SHALL 为：扩展头置 WEID 位且 WEID 携带的 ECU id（截 NUL、去尾空白）非空且全为可打印非空白字符时取该值；该值为空或含不可打印字符时 SHALL 回退取存储头 ECU；扩展头未置 WEID 位时取存储头 ECU，与官方查看器口径一致。下游消费（ECU 条件过滤、聚合维度取值、上下文注册映射键）SHALL 一律使用该 ECU 现值。解码产物的列语义 SHALL 为：时间列取行首时间；时间戳列取该行对应时刻的秒与微秒组成的 `秒.微秒` 形态（秒为自 UTC 纪元的整数秒、微秒为零填充六位，与时间列为同一时刻且 MUST NOT 做时区换算）；ECU 列取 ECU 现值（WEID 优先）；Session 列取扩展字段中的会话标识；消息计数列取标准头计数；Noar 列取扩展头参数个数；类型列取消息类型；子类型列取消息子类型；APID 列取应用标识；CTID 列取上下文标识，上下文注册映射命中时取映射长名（口径见「上下文注册缓存与长短名替换」）；级别列取映射结果；Payload 列取解码正文。复合 Tag 不再作为列，仅保留为元数据，取应用标识与上下文标识现值（映射替换后为长名）的复合。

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

- **GIVEN** 一条存储头为固定秒 `1311688847` 与微秒 `476917` 的记录
- **WHEN** 宿主读取该行的时间列与时间戳列
- **THEN** 时间列按原值格式化为日期时间且秒的小数部分为 `476917`，时间戳列为 `1311688847.476917`，两者为同一时刻且未做时区换算

#### Scenario: 微秒不足六位零填充

- **GIVEN** 一条存储头微秒为 `7` 的记录
- **WHEN** 宿主读取该行的时间戳列
- **THEN** 时间戳列的小数部分为 `000007`，MUST NOT 呈现为单个 `7`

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

### Requirement: 外部导出文本直读

dlt-viewer 导出的 ASCII 文本 SHALL 作为 DLT 文本源原样直读：plan 阶段在文本嗅探判为文本后，SHALL 对样本执行 DLT 导出行首形态匹配（可选数字索引 + 斜杠分隔日期），命中时判 `format = Dlt` 且路由为本地直读，使列声明在受理骨架期即为 DLT 列池；行首识别 SHALL 同时接受 logcat 文本形态与外部导出形态。列提取 SHALL 按外部导出行形态执行：ECU、Session、消息计数、Noar、消息类型、消息子类型、APID、CTID 各自成列，级别取子类型字段，Payload 取载荷段；时间列取文件中的日期时间原值，时间戳列取该日期时间按 UTC 折算的 `秒.微秒`（该通道无原始秒值，口径为此折算值）。复合 Tag 仅作元数据，MUST NOT 作为列呈现。外部导出文本的原文 SHALL 保持文件原值，MUST NOT 改写为自研解码规范行；MUST NOT 复用 `.dlt` 二进制解码器。外部导出文本的编码判定按普通文件源执行。外部导出文本的时间显示 SHALL 按文件原值，与自研解码通道的时间形态差异 SHALL 被接受，两通道 MUST NOT 追求口径一致。

#### Scenario: plan 阶段判出外部导出形态

- **GIVEN** 一份 dlt-viewer 导出的 ASCII 文本，嗅探判为文本
- **WHEN** plan 执行
- **THEN** 行首形态匹配命中，`format = Dlt`、路由为本地直读，受理骨架的列声明即为 DLT 列池

#### Scenario: 外部导出文本打开

- **GIVEN** 一份 dlt-viewer 导出的 ASCII 文本完成装载
- **WHEN** 宿主读取行与列
- **THEN** 各列按导出行字段取值，行数与导出行数一致，原文与文件该行一致

#### Scenario: 外部导出文本时间戳可读

- **GIVEN** 一份 dlt-viewer 导出的 ASCII 文本，行首日期时间为 `2026/10/13 08:00:00.123456`
- **WHEN** 宿主读取该行的时间戳列
- **THEN** 时间戳列为该时刻按 UTC 折算的 `秒.123456`，时间列仍为文件原值

#### Scenario: 行首双形态并存

- **GIVEN** 一次获取会话中先后打开 logcat 文本与外部导出文本
- **WHEN** 各自解析
- **THEN** 两种行首形态均被识别，互不误判
