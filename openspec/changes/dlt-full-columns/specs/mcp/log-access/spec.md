# mcp/log-access Specification

## MODIFIED Requirements

### Requirement: 条件计数查询

服务端 SHALL 支持对已打开文档提交匹配条件并返回命中行数。条件 SHALL 为按列分键的对象，原样透传引擎过滤 JSON，不做形状改写：`msg` SHALL 支持子串（`mode:"substring"`，缺省）与正则（`mode:"regex"`）两种匹配模式；`tags` / `pids` / `tids` / `levels` / `minutes` / `ecus` / `sessions` / `apids` / `ctids` / `types` / `subtypes` / `messageCounters` / `noars` 列条件 SHALL 可用；条件间相交、同列多值间的逻辑组合（`op`）、排除（`exclude`）与大小写开关（`case`）语义 SHALL 与引擎既有的过滤语义一致（以 `crates/core/src/filter.rs` 为准）。`markedOnly` 为 `true` 时 SHALL 命中文档当前标记行集（含文档打开时从文档侧车文件恢复的标记与会话内标记变更，标记写入通道由标记能力承担）；文档当前无标记时单独提交 `markedOnly` SHALL 返回命中数 0 而非错误。计数请求 SHALL 携带至少一个有效匹配条件：有效条件指任一列条件非空（数组列 `levels` / `minutes` / `sessions` / `messageCounters` / `noars` 元素非空，对象列 `pids` / `tids` / `tags` / `ecus` / `apids` / `ctids` / `types` / `subtypes` / `msg` 的 `values` 非空）或 `markedOnly` 为 `true`；不含任何有效条件（空条件）的计数请求 SHALL 以参数错误拒绝，错误码取 `TOOL_FAILED`，SHALL NOT 退化为全量行数统计（全量行数由元信息查询承担）。条件不满足引擎校验（如正则表达式非法、`sessions` / `messageCounters` / `noars` 取负值）时 SHALL 以错误结果拒绝，错误码取 `TOOL_FAILED`，错误描述 SHALL 保留引擎给出的拒绝原因。查询结果 SHALL 只含计数与查询概况（含扫描行数与耗时概况），SHALL NOT 返回任何行文本。

#### Scenario: 子串计数

- **GIVEN** 客户端已打开一个日志文档，其内容含若干含关键词 `ANR` 的行
- **WHEN** 客户端对该文档提交子串条件 `ANR` 请求计数
- **THEN** 服务端返回命中行数，数值等于该文档内含 `ANR` 的行数，且结果不含任何行文本

#### Scenario: 正则计数

- **GIVEN** 客户端已打开一个日志文档，其内容含若干含 `ANR in res` 与含 `ANR timeout` 的行
- **WHEN** 客户端对该文档提交正则条件 `ANR (in|timeout)` 请求计数
- **THEN** 服务端返回的命中行数同时涵盖两类行，且结果不含任何行文本

#### Scenario: 大小写不敏感计数

- **GIVEN** 客户端已打开一个日志文档，其内容分别含 `anr` 与 `ANR`
- **WHEN** 客户端以大小写不敏感方式提交子串条件 `anr` 请求计数
- **THEN** 服务端返回的命中行数同时涵盖 `anr` 与 `ANR` 的行

#### Scenario: 排除条件的计数

- **GIVEN** 客户端已打开一个日志文档，其内容同时含含 `ANR` 与含 `ANR in res` 的行
- **WHEN** 客户端提交子串条件 `ANR` 并以排除条件排除 `res`
- **THEN** 服务端返回的命中行数不含含 `res` 的行

#### Scenario: 列条件与多条件相交的计数

- **GIVEN** 客户端已打开一个多行日志文档，其内同时存在满足列条件与不满足列条件的含关键词行
- **WHEN** 客户端同时提交列条件（如 `levels` 取值数组）与正文子串条件请求计数
- **THEN** 服务端返回的命中行数只计同时满足两个条件的行（条件相交语义）

#### Scenario: DLT 头部字段条件计数

- **GIVEN** 客户端已打开一个 DLT 文档，其中 ECU 为 `MGUL` 与 `TEST` 的行各若干
- **WHEN** 客户端提交 `ecus` 条件 `MGUL` 请求计数
- **THEN** 服务端返回的命中行数等于 ECU 为 `MGUL` 的行数，且结果不含任何行文本

#### Scenario: 消息计数与 Noar 数组条件计数

- **GIVEN** 客户端已打开一个 DLT 文档，其中消息计数与 Noar 取值不同的行各若干
- **WHEN** 客户端仅提交数组列条件（如 `{"messageCounters":[77]}` 或 `{"noars":[0]}`）请求计数
- **THEN** 服务端返回对应取值行的命中行数，请求不被判为空条件拒绝

#### Scenario: markedOnly 计数命中恢复的标记行

- **GIVEN** 客户端已打开一个文档，其标记集非空（含文档打开时恢复的标记行）
- **WHEN** 客户端提交 `markedOnly` 为 `true` 的条件请求计数
- **THEN** 服务端返回的命中行数等于当前标记行数，且结果不含任何行文本

#### Scenario: markedOnly 计数反映会话内标记变更

- **GIVEN** 客户端已打开一个文档，会话内已标记行 r
- **WHEN** 客户端提交 `markedOnly` 为 `true` 的条件请求计数
- **THEN** 服务端返回的命中行数包含行 r

#### Scenario: 无恢复标记时 markedOnly 计数为零

- **GIVEN** 客户端已打开一个当前无任何标记的文档
- **WHEN** 客户端提交 `markedOnly` 为 `true` 的条件请求计数
- **THEN** 服务端返回命中数 0 的成功结果，不返回错误

#### Scenario: 空条件的计数被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交不含任何有效匹配条件的计数请求（如空对象，或各列条件均为空值）
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的参数错误结果，不执行任何扫描

#### Scenario: 无效正则的计数被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交含非法正则表达式（如 `(abc`）的条件请求计数
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述保留引擎的拒绝原因，不产生部分计数结果

#### Scenario: 负数计数条件被拒绝

- **GIVEN** 客户端已打开一个文档
- **WHEN** 客户端提交 `messageCounters` 或 `noars` 含负数取值的条件请求计数
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，不执行扫描

#### Scenario: 数组列条件的计数被接受

- **GIVEN** 客户端已打开一个多行日志文档，其内存在不同级别取值的行
- **WHEN** 客户端仅提交数组列条件（如 `{"levels":[3]}`）请求计数
- **THEN** 服务端返回该级别行的命中行数，请求不被判为空条件拒绝

#### Scenario: 崩溃类别条件的计数

- **GIVEN** 客户端已打开一个含崩溃事件的日志文档，其内存在不同崩溃类别的行
- **WHEN** 客户端仅提交崩溃类别条件（如 `{"crashKinds":[0]}`）请求计数
- **THEN** 服务端返回该崩溃类别行的命中行数，请求不被判为空条件拒绝，且命中行不含无崩溃标记的行

#### Scenario: 崩溃类别条件与列条件相交

- **GIVEN** 客户端已打开一个含崩溃事件的日志文档
- **WHEN** 客户端同时提交崩溃类别条件与正文子串条件请求计数
- **THEN** 服务端返回的命中行数只计同时满足两个条件的行

#### Scenario: 等价于空条件的计数被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交的级别条件恰好覆盖该列的全部合法取值，且无其他有效条件
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的参数错误结果，SHALL NOT 退化为返回文档总行数

#### Scenario: 对未打开的文档发起查询

- **GIVEN** 客户端未在会话内打开任何文档，或引用了不存在的文档标识
- **WHEN** 客户端对该文档标识发起计数查询
- **THEN** 服务端返回错误码 `TOOL_DOC_NOT_FOUND` 的错误结果

## ADDED Requirements

### Requirement: DLT 行记录字段

分页读行与上下文窗口的行记录 SHALL 在源格式为 DLT 时携带该行的 DLT 字段：`ecu`、`session`、`messageCounter`、`noar`、`type`、`subtype`、`apid`、`ctid`。不可取值或为空字符串的字段 SHALL 缺省不下发，MUST NOT 以空字符串或 `-1` 占位；数值字段的零是有效值，`messageCounter` 与 `noar` 为零时 SHALL 照常下发。DLT 行 MUST NOT 下发 `pid`、`tid` 与 `tag` 字段；logcat 源的行记录形状 SHALL 保持既有契约不变。`text` 字段 SHALL 继续保持该行原文口径：二进制解码源为规范文本行，外部导出文本源为文件原行。标记与崩溃摘要相关字段的既有语义 SHALL 不变。

#### Scenario: DLT 行携带完整字段

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行含 ECU、会话标识、消息计数、Noar、Type、Subtype、APID 与 CTID
- **WHEN** 客户端读取该行
- **THEN** 行记录含上述八个字段且取值与文档一致，不出现 `pid` 与 `tid`

#### Scenario: DLT 行缺失字段缺省

- **GIVEN** 客户端已打开一个 DLT 文档，其中一行不含扩展头
- **WHEN** 客户端读取该行
- **THEN** 行记录缺省 `type`、`subtype`、`apid`、`ctid` 与 `session`，仍含 `ecu`、`messageCounter`、`noar` 与 `text`

#### Scenario: DLT 上下文窗口同样携带字段

- **GIVEN** 客户端已打开一个 DLT 文档并请求某行的上下文窗口
- **WHEN** 服务端返回窗口行
- **THEN** 窗口内各行的字段形状与分页读行一致，同样不含 `pid` 与 `tid`

#### Scenario: logcat 行记录形状不变

- **GIVEN** 客户端已打开一个 logcat 格式文档
- **WHEN** 客户端读取该行
- **THEN** 行记录仍含 `pid` 与 `tid`，不出现 DLT 头部字段，其余形状与既有契约一致
