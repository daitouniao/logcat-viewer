# logcore/filter Specification

## MODIFIED Requirements

### Requirement: 条件模型与组合

过滤条件 SHALL 由级别、进程号、线程号、时间戳分钟字段、tag、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、正文子串、标记与崩溃类别十六类组成。不同类别之间 MUST 全部满足。级别、进程号、线程号、分钟、会话标识、消息计数、Noar 与崩溃类别为集合条件，记录命中集合内任一值即满足；tag、ECU、Type、Subtype、APID、CTID 与正文的多值组合可由调用方选择「全部命中」或「任一命中」，缺省 tag 与 DLT 字符串字段为「任一命中」、正文为「全部命中」。tag、ECU、Type、Subtype、APID、CTID 与正文缺省按子串匹配，会话标识、消息计数与 Noar 按数值精确匹配。大小写与排除 SHALL 由调用方给出，默认忽略大小写、不排除；进程号、线程号、tag、DLT 头部字段与正文支持排除，级别、分钟、标记与崩溃类别不支持排除。标记为布尔条件，缺省不启用；启用时只保留已标记行。崩溃类别条件缺省不启用；启用时只保留带该集合内任一类别崩溃摘要的记录行。集合类条件取值为空集合时视为该类别未启用；正文条件即使因空词而恒真，MUST NOT 因此视为未启用。未提供任何类别（或该类别等同未启用）时结果集 MUST 为恒等视图。

#### Scenario: 无条件返回恒等视图

- **GIVEN** 文件源装载完成、文档有 1000 行
- **WHEN** 以不含任何条件的过滤表达式执行过滤
- **THEN** 结果集含全部 1000 行，顺序与文档一致

#### Scenario: 不同类别之间全部满足

- **GIVEN** 文档中一行级别为 Error、进程号为 100，另一行级别为 Error、进程号为 200
- **WHEN** 同时按级别 Error 与进程号 100 过滤
- **THEN** 只有第一行命中

#### Scenario: 同类多值任一命中

- **GIVEN** 文档含级别为 Debug、Info、Error 的各一行
- **WHEN** 以级别集合 Debug 与 Error 过滤
- **THEN** Debug 与 Error 两行命中，Info 不命中

#### Scenario: 时间区间与其他类别全部满足

- **GIVEN** 文档中一行时间戳落在区间内且进程号为 100，另一行时间戳落在区间内但进程号为 200
- **WHEN** 同时按时间区间与进程号 100 过滤
- **THEN** 只有第一行命中

#### Scenario: DLT 头部字段与正文相交

- **GIVEN** 文档中一行 ECU 为 `MGUL` 且正文含 `cpu`，另一行 ECU 为 `MGUL` 但正文不含 `cpu`
- **WHEN** 同时按 ECU `MGUL` 与正文 `cpu` 过滤
- **THEN** 只有同时满足两个条件的行命中

## ADDED Requirements

### Requirement: DLT 头部字段条件

ECU、Type、Subtype、APID、CTID 条件 SHALL 与 tag 条件同形：支持子串与整串匹配、多值逻辑组合、大小写开关与排除；会话标识、消息计数与 Noar 条件 SHALL 为数值集合条件，按精确值匹配。启用任一 DLT 头部字段条件时，不具备该字段的记录 MUST 不命中；开启排除时这些记录 MUST 保留。会话标识、消息计数与 Noar 的取值 MUST 为非负整数，负数或非整数 SHALL 以参数错误拒绝，MUST NOT 静默忽略。空的取值集合 SHALL 视为该条件未启用。

#### Scenario: ECU 子串命中

- **GIVEN** 文档含 ECU 为 `MGUL` 与 `TEST` 的各一行
- **WHEN** 以 ECU `MG`、子串匹配、不排除过滤
- **THEN** `MGUL` 行命中，`TEST` 行不命中

#### Scenario: APID 整串任一命中

- **GIVEN** 文档含 APID 为 `MON` 与 `CM` 的各一行
- **WHEN** 以 APID `MON` 与 `CM`、整串匹配、任一命中过滤
- **THEN** 两行均命中

#### Scenario: 缺失字段在启用时不命中、排除时保留

- **GIVEN** 文档含一行 ECU 为 `MGUL`、一行 ECU 为空
- **WHEN** 以 ECU `MGUL` 过滤
- **THEN** 只有 `MGUL` 行命中；同一条件开启排除时，`MGUL` 行被剔除、ECU 为空的行保留

#### Scenario: 消息计数集合命中

- **GIVEN** 文档含消息计数为 77 与 78 的各一行
- **WHEN** 以消息计数集合 `77` 过滤
- **THEN** 只有消息计数为 77 的行命中

#### Scenario: Noar 零值可被显式匹配

- **GIVEN** 文档含 Noar 为 0 与 1 的各一行
- **WHEN** 以 Noar 集合 `0` 过滤
- **THEN** Noar 为 0 的行命中，为 1 的行不命中

#### Scenario: 负数计数条件被拒绝

- **GIVEN** 已装载一个文档
- **WHEN** 以会话标识、消息计数或 Noar 的负数取值提交过滤
- **THEN** 返回参数错误，不执行扫描，不产生部分结果
