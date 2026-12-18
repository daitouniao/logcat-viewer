# Spec Delta: mcp/log-access

## MODIFIED Requirements

### Requirement: 条件计数查询

服务端 SHALL 支持对已打开文档提交匹配条件并返回命中行数。条件 SHALL 为按列分键的对象，原样透传引擎过滤 JSON，不做形状改写：`msg` SHALL 支持子串（`mode:"substring"`，缺省）与正则（`mode:"regex"`）两种匹配模式；`tags` / `pids` / `tids` / `levels` / `minutes` / `ecus` / `sessions` / `apids` / `ctids` / `types` / `subtypes` / `messageCounters` / `noars` / `crashKinds` 列条件 SHALL 可用；`timeRange` SHALL 可用，取 `{from?, to?}`，端点格式为 `MM-DD HH:MM:SS`，闭区间，至少一端非空。条件间相交、同列多值间的逻辑组合（`op`）、排除（`exclude`）与大小写开关（`case`）语义 SHALL 与引擎既有的过滤语义一致（以 `crates/core/src/filter.rs` 为准）。`markedOnly` 为 `true` 时 SHALL 命中文档当前标记行集（含文档打开时从文档侧车文件恢复的标记与会话内标记变更，标记写入通道由标记能力承担）；文档当前无标记时单独提交 `markedOnly` SHALL 返回命中数 0 而非错误。计数请求 SHALL 携带至少一个有效匹配条件：有效条件指任一列条件非空（数组列 `levels` / `minutes` / `crashKinds` 元素非空，对象列 `pids` / `tids` / `tags` / `sessions` / `messageCounters` / `noars` / `ecus` / `apids` / `ctids` / `types` / `subtypes` / `msg` 的 `values` 非空，`timeRange` 的 `from` 或 `to` 至少一个非空字符串）或 `markedOnly` 为 `true`；不含任何有效条件（空条件）的计数请求 SHALL 以参数错误拒绝，错误码取 `TOOL_FAILED`，SHALL NOT 退化为全量行数统计（全量行数由元信息查询承担）。条件不满足引擎校验（如正则表达式非法、`sessions` / `messageCounters` / `noars` 取负值、`timeRange` 端点格式非法或起始晚于结束）时 SHALL 以错误结果拒绝，错误码取 `TOOL_FAILED`，错误描述 SHALL 保留引擎给出的拒绝原因；其中正则表达式非法 SHALL 采用正则诊断专用形态：错误描述 SHALL 含该正则原文、诊断位置（字节偏移与行列号）与带指示符的引擎诊断原文，且指示符指向该正则原文内的出错字符，SHALL NOT 以通用失败文案掩盖定位信息。查询结果 SHALL 只含计数与查询概况（含扫描行数与耗时概况），SHALL NOT 返回任何行文本。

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

#### Scenario: 无效正则的计数被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交含非法正则表达式（如 `(abc`）的条件请求计数
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述采用正则诊断专用形态，含该正则原文、出错位置的字节偏移与行列号、带指示符的引擎诊断原文，指示符指向该正则原文内的出错字符，不产生部分计数结果

#### Scenario: 计数正则诊断位置以提交的原文为基准

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交非法正则 `a(b` 请求计数
- **THEN** 错误描述中给出的字节偏移与行列号对应客户端提交的原文 `a(b` 本身，SHALL NOT 对应引擎内部的包装形态文本

#### Scenario: 引擎不同代时正则拒绝降级为不含位置的形态

- **GIVEN** 已加载的引擎产物不提供正则诊断能力（错误参数中无诊断附注键）
- **WHEN** 客户端提交含非法正则的条件请求计数
- **THEN** 仍返回错误码 `TOOL_FAILED` 的错误结果，错误描述指出正则无效且不携带位置与诊断原文，SHALL NOT 伪装成带定位信息的形态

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

#### Scenario: 仅时间区间条件计数

- **GIVEN** 客户端已打开一个日志文档，其内存在不同时间的行
- **WHEN** 客户端仅提交 `{"timeRange":{"from":"12-06 10:00:00","to":"12-06 10:00:01"}}` 请求计数
- **THEN** 服务端返回该闭区间内的命中行数，请求不被判为空条件拒绝

#### Scenario: 时间区间与列条件相交

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端同时提交时间区间与正文子串条件请求计数
- **THEN** 服务端返回的命中行数只计同时满足两个条件的行

#### Scenario: 非法时间区间被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交端点格式非法、起止为空或起始晚于结束的 `timeRange`
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的错误结果，错误描述保留引擎拒绝原因，不执行扫描

#### Scenario: 工具描述列出时间区间与崩溃类别

- **GIVEN** 客户端读取 `search` / `rows` / `summarize` 的工具定义
- **WHEN** 检查过滤条件描述
- **THEN** 描述含 `timeRange` 的端点格式与闭区间口径，并列出 `crashKinds` 支持

#### Scenario: 空条件的计数被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交不含任何有效匹配条件的计数请求（如空对象，或各列条件均为空值）
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的参数错误结果，不执行任何扫描

#### Scenario: 等价于空条件的计数被拒绝

- **GIVEN** 客户端已打开一个日志文档
- **WHEN** 客户端提交的级别条件恰好覆盖该列的全部合法取值，且无其他有效条件
- **THEN** 服务端返回错误码 `TOOL_FAILED` 的参数错误结果，SHALL NOT 退化为返回文档总行数

#### Scenario: 对未打开的文档发起查询

- **GIVEN** 客户端未在会话内打开任何文档，或引用了不存在的文档标识
- **WHEN** 客户端对该文档标识发起计数查询
- **THEN** 服务端返回错误码 `TOOL_DOC_NOT_FOUND` 的错误结果
