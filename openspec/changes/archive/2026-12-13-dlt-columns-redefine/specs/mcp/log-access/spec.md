# Spec Delta: mcp/log-access

## MODIFIED Requirements

### Requirement: DLT 行记录字段

分页读行与上下文窗口的行记录 SHALL 在源格式为 DLT 时携带该行的 DLT 字段：`ecu`、`session`、`messageCounter`、`noar`、`type`、`subtype`、`apid`、`ctid`、`timestamp`。不可取值或为空字符串的字段 SHALL 缺省不下发，MUST NOT 以空字符串或 `-1` 占位；数值字段的零是有效值，`messageCounter` 与 `noar` 为零时 SHALL 照常下发。`timestamp` SHALL 为 `秒.微秒` 形态的字符串（秒为自 UTC 纪元的整数秒、微秒零填充六位、MUST NOT 做时区换算），与该行的时间文本为同一时刻；时间不可得时该字段缺省不下发。DLT 行 MUST NOT 下发 `pid`、`tid` 与 `tag` 字段；logcat 源的行记录形状 SHALL 保持既有契约不变（不含 DLT 字段与 `timestamp`）。`text` 字段 SHALL 继续保持该行原文口径：二进制解码源为规范文本行，外部导出文本源为文件原行。标记与崩溃摘要相关字段的既有语义 SHALL 不变。行记录 MUST NOT 因服务端无界面而承担列显隐语义：所有 DLT 字段 SHALL 恒下发，与宿主是否隐藏对应列无关。

#### Scenario: DLT 行携带完整字段

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行含 ECU、会话标识、消息计数、Noar、Type、Subtype、APID 与 CTID
- **WHEN** 客户端读取该行
- **THEN** 行记录含上述字段与 `timestamp` 且取值与文档一致，不出现 `pid` 与 `tid`

#### Scenario: 时间戳形态与时间一致

- **GIVEN** 某 DLT 行的时间文本对应 UTC 秒 `1311688847` 与微秒 `476917`
- **WHEN** 客户端读取该行
- **THEN** `timestamp` 为 `1311688847.476917`，与 `text` 行首时间表示同一时刻

#### Scenario: DLT 行缺失字段缺省

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行不含扩展头
- **WHEN** 客户端读取该行
- **THEN** 行记录缺省 `type`、`subtype`、`apid`、`ctid` 与 `session`，仍含 `ecu`、`messageCounter`、`noar`、`timestamp` 与 `text`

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

### Requirement: 文档元信息含源描述

`list` 成功返回的文档元信息 SHALL 在既有字段之外包含 `format`（引擎源格式标识）、`columns`（有序声明列集，每项含 `id` / `labelKey` / `width` / `defaultVisible`）、`loadMode`（`OneShot` 或 `Progressive`）与 `sourcePath`（引擎实际读取路径）。`defaultVisible` SHALL 表达该列在该源格式下是否默认呈现，供调用方区分列池与缺省可见列。字段值 SHALL 原样取自引擎描述符，服务端 MUST NOT 猜测或改写；描述符缺失某字段时 SHALL 以空字符串、空数组、`null` 或「缺省视为可见」表示，MUST NOT 使 `list` 失败。工具描述 SHALL 说明这些字段的用途，便于调用方按列标识构造查询与导出。

#### Scenario: logcat 文档列结构

- **GIVEN** 已打开一个 logcat 文本日志
- **WHEN** 客户端调用 `list` 查询元信息
- **THEN** `format`、`columns`、`loadMode` 与 `sourcePath` 均存在，`columns` 按声明顺序含 `time` / `level` / `pid` / `tid` / `tag` / `message`，各列 `defaultVisible` 均为真

#### Scenario: DLT 文档列结构

- **GIVEN** 已打开一个 DLT 文档
- **WHEN** 客户端调用 `list` 查询元信息
- **THEN** `columns` 为 DLT 列池十二列（含 `timestamp`），其中时间、时间戳、ECU、类型、子类型、APID、CTID 与 Payload 的 `defaultVisible` 为真，会话标识、消息计数、Noar 与级别为假，`format` 标识为 DLT

#### Scenario: 渐进装载元信息

- **GIVEN** 已打开一个以渐进模式装载的文档
- **WHEN** 客户端调用 `list` 查询元信息
- **THEN** `loadMode` 为 `Progressive`

#### Scenario: 描述符字段缺失不失败

- **GIVEN** 引擎描述符未提供某个新字段
- **WHEN** 客户端调用 `list`
- **THEN** 该字段以空字符串、空数组或 `null` 返回，其余元信息与打开结果不受影响
