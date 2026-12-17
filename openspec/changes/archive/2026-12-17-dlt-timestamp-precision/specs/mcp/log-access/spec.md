# Spec Delta: mcp/log-access

## MODIFIED Requirements

### Requirement: DLT 行记录字段

分页读行与上下文窗口的行记录 SHALL 在源格式为 DLT 时携带该行的 DLT 字段：`ecu`、`session`、`messageCounter`、`noar`、`type`、`subtype`、`apid`、`ctid`、`timestamp`。不可取值或为空字符串的字段 SHALL 缺省不下发，MUST NOT 以空字符串或 `-1` 占位；数值字段的零是有效值，`messageCounter` 与 `noar` 为零时 SHALL 照常下发。`timestamp` SHALL 为该行标准头扩展相对时间戳（0.1 毫秒计数）换算的 `分:秒.四位小数` 形态字符串（分不封顶可超 59，秒取 `⌊计数/10000⌋` 对 60 取余并两位补零，小数取 `计数 % 10000` 原值并四位补零——1 计数 = 0.1 毫秒 = 0.0001 秒，四位小数与计数的原生分辨率一一对应，MUST NOT 再截断到百分秒），与官方 DLT 查看器的 Timestamp 列**数据来源同源（同一 tm 计数）**，MUST NOT 以存储头时间或时间文本折算替代；行未携带相对时间戳时该字段缺省不下发。DLT 行 MUST NOT 下发 `pid`、`tid` 与 `tag` 字段；logcat 源的行记录形状 SHALL 保持既有契约不变（不含 DLT 字段与 `timestamp`）。`text` 字段 SHALL 继续保持该行原文口径：二进制解码源为规范文本行，外部导出文本源为文件原行。标记与崩溃摘要相关字段的既有语义 SHALL 不变。行记录 MUST NOT 因服务端无界面而承担列显隐语义：所有 DLT 字段 SHALL 恒下发，与宿主是否隐藏对应列无关。

#### Scenario: DLT 行携带完整字段

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行含 ECU、会话标识、消息计数、Noar、Type、Subtype、APID 与 CTID
- **WHEN** 客户端读取该行
- **THEN** 行记录含上述字段与 `timestamp` 且取值与文档一致，不出现 `pid` 与 `tid`

#### Scenario: 时间戳形态与时间一致

- **GIVEN** 某 DLT 行携带相对时间戳计数 `72453`（0.1 毫秒单位，即 7.2453 秒），存储头时间为任意固定值
- **WHEN** 客户端读取该行
- **THEN** `timestamp` 为 `0:07.2453`，与该行 `text` 行首时间（存储头时间）来源独立、MUST NOT 强制为同一时刻或相互换算

#### Scenario: 分超六十不进位封顶

- **GIVEN** 某 DLT 行携带相对时间戳计数 `54000000`（0.1 毫秒单位，即 90 分钟整）
- **WHEN** 客户端读取该行
- **THEN** `timestamp` 为 `90:00.0000`，分钟值原样呈现、MUST NOT 折算成小时

#### Scenario: 未携带相对时间戳的行缺省字段

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行未携带相对时间戳
- **WHEN** 客户端读取该行
- **THEN** 行记录缺省 `timestamp`，其余可取字段照常下发

#### Scenario: DLT 行缺失字段缺省

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行不含扩展头
- **WHEN** 客户端读取该行
- **THEN** 行记录缺省 `type`、`subtype`、`apid`、`ctid` 与 `session`，仍含 `ecu`、`messageCounter`、`noar`、`text`，携带相对时间戳时还含 `timestamp`

#### Scenario: 隐藏列仍下发字段

- **GIVEN** 界面宿主已隐藏某 DLT 数据列
- **WHEN** 客户端通过服务端读取该行
- **THEN** 该列对应字段照常下发，字段形状不随宿主显隐设置变化

#### Scenario: DLT 上下文窗口同样携带字段

- **GIVEN** 客户端已打开一个 DLT 文档并请求某行的上下文窗口
- **WHEN** 服务端返回窗口行
- **THEN** 窗口内各行的字段形状与分页读行一致，同样不含 `pid` 与 `tid`

#### Scenario: logcat 行记录形状不变

- **GIVEN** 客户端已打开一个 logcat 格式文档
- **WHEN** 客户端读取该行
- **THEN** 行记录仍含 `pid` 与 `tid`，不出现 DLT 头部字段与 `timestamp`，其余形状与既有契约一致
