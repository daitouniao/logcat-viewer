# Spec Delta

## MODIFIED Requirements

### Requirement: 显式路径打开日志文档

服务端 SHALL 支持客户端以显式绝对路径请求打开一个日志文档，并以只读方式访问该文件；成功打开 SHALL 返回该文档的元信息，元信息至少含文档标识、请求路径、源格式、声明列集、装载模式、源路径、总行数、编码标识与文档打开时恢复的标记行数（文档无侧车文件或侧车文件无可恢复标记时标记行数为 0；源文件变化重建文档后，标记行数 SHALL 按重建后的恢复结果如实返回）。服务端 SHALL 支持客户端在打开请求中可选地显式指定编码，取值为 `Utf8`、`Gbk`、`Utf16Le` 或 `Utf16Be`；省略时由引擎自动判定。服务端 SHALL NOT 自行判定或转换编码：文件源编码由引擎判定或采纳客户端显式指定值，元信息中的编码标识取引擎返回的编码轴，正文按引擎归一后的文本返回。引擎不支持显式编码能力、或无法确认其能力时，携带编码指定的打开请求 SHALL 以错误结果拒绝，错误码取 `TOOL_ENGINE_UNAVAILABLE`，MUST NOT 静默退化为自动判定。服务端 SHALL NOT 支持目录、通配符或多文件聚合打开。输入不是文本日志（二进制或本服务端不支持的格式）SHALL 以错误结果拒绝，错误码取 `TOOL_FORMAT_UNSUPPORTED`。服务端 SHALL NOT 对文件大小设硬性上限；超大文件的打开代价经进度通知（见打开进度与取消）向调用方披露。

#### Scenario: 成功打开并返回元信息

- **GIVEN** 存在一个本服务端支持的文本日志文件
- **WHEN** 客户端以该文件的显式绝对路径请求打开文档
- **THEN** 服务端返回成功结果，其中元信息包含文档标识、请求路径、源格式、声明列集、装载模式、源路径、总行数与编码标识，且总行数与文件实际记录数一致

#### Scenario: 打开 GBK 日志

- **GIVEN** 目标路径指向一个 GBK 编码的中文日志文件
- **WHEN** 客户端以该路径请求打开文档
- **THEN** 打开成功，元信息编码标识为 `Gbk`，分页读取的行文本为可正常显示的中文，不因编码误判出现整行替换字符

#### Scenario: 显式指定编码打开

- **GIVEN** 目标路径指向前段纯 ASCII、尾部 GBK 中文的日志文件
- **WHEN** 客户端以该路径并在打开请求中显式指定编码 `Gbk`
- **THEN** 打开成功，元信息编码标识为 `Gbk`，分页读取的尾部中文可正常显示

#### Scenario: 显式指定 UTF-16 编码打开

- **GIVEN** 目标路径指向一个 UTF-16LE 或 UTF-16BE 编码、以对应方向换行的日志文件
- **WHEN** 客户端在打开请求中显式指定编码 `Utf16Le` 或 `Utf16Be`
- **THEN** 打开成功，元信息编码标识为指定方向，分页读取的行文本按对应方向归一为可读 UTF-8

#### Scenario: 省略编码时由引擎自动判定

- **GIVEN** 目标路径指向前段纯 ASCII、尾部 GBK 中文的日志文件
- **WHEN** 客户端以该路径打开文档且不指定编码
- **THEN** 打开成功，编码标识取引擎多窗口自动判定结果

#### Scenario: 引擎不支持或无法确认显式编码时拒绝

- **GIVEN** 所加载引擎未声明显式编码能力，或能力自省不可用导致无法确认其能力
- **WHEN** 客户端在打开请求中显式指定编码
- **THEN** 服务端返回错误码 `TOOL_ENGINE_UNAVAILABLE` 的错误结果，不产生部分打开的文档

#### Scenario: 元信息含恢复的标记行数

- **GIVEN** 目标文档存在文档侧车文件且其中含若干可恢复的标记行
- **WHEN** 客户端以该文档的显式绝对路径请求打开文档
- **THEN** 返回的元信息中标记行数等于恢复的标记行数

#### Scenario: 无恢复标记时元信息标记数为零

- **GIVEN** 目标文档无文档侧车文件，或侧车文件中无可恢复的标记行
- **WHEN** 客户端以该文档的显式绝对路径请求打开文档
- **THEN** 返回的元信息中标记行数为 0，打开本身不因此失败

#### Scenario: 打开不支持的输入

- **GIVEN** 目标路径指向一个二进制文件
- **WHEN** 客户端以该路径请求打开文档
- **THEN** 服务端返回带错误标记的结果，错误码为 `TOOL_FORMAT_UNSUPPORTED`，不产生任何部分打开的文档

### Requirement: 条件计数查询

服务端 SHALL 支持对已打开文档提交匹配条件并返回命中行数。条件 SHALL 为按列分键的对象，原样透传引擎过滤 JSON，不做形状改写：`msg` SHALL 支持子串（`mode:"substring"`，缺省）与正则（`mode:"regex"`）两种匹配模式；`tags` / `pids` / `tids` / `levels` / `minutes` / `ecus` / `sessions` / `apids` / `ctids` / `types` / `subtypes` / `messageCounters` / `noars` / `crashKinds` 列条件 SHALL 可用；`timeRange` SHALL 可用，取 `{from?, to?}`，端点格式为 `MM-DD HH:MM:SS`，闭区间，至少一端非空。条件间相交、同列多值间的逻辑组合（`op`）、排除（`exclude`）与大小写开关（`case`）语义 SHALL 与引擎既有的过滤语义一致（以 `crates/core/src/filter.rs` 为准）。`markedOnly` 为 `true` 时 SHALL 命中文档当前标记行集（含文档打开时从文档侧车文件恢复的标记与会话内标记变更，标记写入通道由标记能力承担）；文档当前无标记时单独提交 `markedOnly` SHALL 返回命中数 0 而非错误。计数请求 SHALL 携带至少一个有效匹配条件：有效条件指任一列条件非空（数组列 `levels` / `minutes` / `crashKinds` 元素非空，对象列 `pids` / `tids` / `tags` / `sessions` / `messageCounters` / `noars` / `ecus` / `apids` / `ctids` / `types` / `subtypes` / `msg` 的 `values` 非空，`timeRange` 的 `from` 或 `to` 至少一个非空字符串）或 `markedOnly` 为 `true`；不含任何有效条件（空条件）的计数请求 SHALL 以参数错误拒绝，错误码取 `TOOL_FAILED`，SHALL NOT 退化为全量行数统计（全量行数由元信息查询承担）。条件不满足引擎校验（如正则表达式非法、`sessions` / `messageCounters` / `noars` 取负值、`timeRange` 端点格式非法或起始晚于结束）时 SHALL 以错误结果拒绝，错误码取 `TOOL_FAILED`，错误描述 SHALL 保留引擎给出的拒绝原因。查询结果 SHALL 只含计数与查询概况（含扫描行数与耗时概况），SHALL NOT 返回任何行文本。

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

## ADDED Requirements

### Requirement: 文档元信息含源描述

`list` 成功返回的文档元信息 SHALL 在既有字段之外包含 `format`（引擎源格式标识）、`columns`（有序声明列集，每项含 `id` / `labelKey` / `width`）、`loadMode`（`OneShot` 或 `Progressive`）与 `sourcePath`（引擎实际读取路径）。字段值 SHALL 原样取自引擎描述符，服务端 MUST NOT 猜测或改写；描述符缺失某字段时 SHALL 以空字符串、空数组或 `null` 表示，MUST NOT 使 `list` 失败。工具描述 SHALL 说明这些字段的用途，便于调用方按列标识构造查询与导出。

#### Scenario: logcat 文档列结构

- **GIVEN** 已打开一个 logcat 文本日志
- **WHEN** 客户端调用 `list` 查询元信息
- **THEN** `format`、`columns`、`loadMode` 与 `sourcePath` 均存在，`columns` 按声明顺序含 `time` / `level` / `pid` / `tid` / `tag` / `message`

#### Scenario: DLT 文档列结构

- **GIVEN** 已打开一个 DLT 文档
- **WHEN** 客户端调用 `list` 查询元信息
- **THEN** `columns` 为 DLT 十一列，`format` 标识为 DLT

#### Scenario: 渐进装载元信息

- **GIVEN** 已打开一个以渐进模式装载的文档
- **WHEN** 客户端调用 `list` 查询元信息
- **THEN** `loadMode` 为 `Progressive`

#### Scenario: 描述符字段缺失不失败

- **GIVEN** 引擎描述符未提供某个新字段
- **WHEN** 客户端调用 `list`
- **THEN** 该字段以空字符串、空数组或 `null` 返回，其余元信息与打开结果不受影响
