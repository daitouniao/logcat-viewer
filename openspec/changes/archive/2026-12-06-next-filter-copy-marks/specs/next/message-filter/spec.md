# next/message-filter Specification

## MODIFIED Requirements

### Requirement: 结构化条件组合

过滤 SHALL 支持级别、PID、TID、Tag 与分钟五类结构化条件，并与正文条件、「仅看标记」共同组成一份过滤条件。不同维度之间 MUST 全部满足；同一维度内 MUST 任一命中。级别条件为空集合或包含全部七个有效级别时 MUST 视为未启用；PID、TID、Tag 与分钟为空集合时 MUST 视为该项未启用。启用 PID、TID、分钟或 Tag 条件时，不具备对应元数据的记录 MUST 不命中。PID 与 TID 条件 SHALL 支持排除模式：缺省不排除；开启排除后，取值命中的记录 MUST 被剔除，不具备对应元数据的记录 MUST 保留。

#### Scenario: 级别子集只保留所选级别

- **GIVEN** 文档含 Info、Warn 与 Error 各一行
- **WHEN** 用户只勾选 Warn 与 Error
- **THEN** 列表只显示 Warn 与 Error 两行，Info 不命中

#### Scenario: 级别全选等同未启用

- **GIVEN** 文档含全部有效级别各一行，另有一行级别未知
- **WHEN** 用户选中全部七个级别
- **THEN** 结果与未设置级别条件一致，级别未知的行同样命中

#### Scenario: 级别子集不命中未知级别

- **GIVEN** 文档含一行 Error 级别与一行级别未知的记录
- **WHEN** 用户只勾选 Error
- **THEN** 只有 Error 行命中，级别未知的行不命中

#### Scenario: 仅看标记与结构化条件同时满足

- **GIVEN** 一行 Error 级别已标记，另一行 Error 级别未标记
- **WHEN** 用户勾选 Error 并开启「仅看标记」
- **THEN** 只有已标记的 Error 行命中

#### Scenario: PID 多值任一命中

- **GIVEN** 文档含 PID 100 与 PID 200 的行
- **WHEN** 用户在 PID 条件输入 `100 200`
- **THEN** 两个 PID 的行都命中

#### Scenario: 维度之间同时满足

- **GIVEN** 一行级别为 Error、Tag 为 `ActivityManager`，另一行级别为 Error、Tag 为 `WindowManager`
- **WHEN** 用户选择级别 Error 并在 Tag 条件输入 `Activity`
- **THEN** 只有第一行命中

#### Scenario: Tag 子串且忽略大小写

- **GIVEN** 某行 Tag 为 `ActivityManager`
- **WHEN** 用户在 Tag 条件输入 `manager`
- **THEN** 该行命中

#### Scenario: 分钟条件按分钟字段匹配

- **GIVEN** 一行时间戳分钟为 30，另一行分钟为 45
- **WHEN** 用户在分钟条件输入 `30`
- **THEN** 只有分钟为 30 的行命中

#### Scenario: 仅结构化条件也生效

- **GIVEN** 正文条件为空
- **WHEN** 用户只选择级别 Error
- **THEN** 列表只显示 Error 级别记录，并呈现命中数

#### Scenario: 无对应元数据的记录不命中

- **GIVEN** 文档含一行 PID 100 的记录与一行 PID 未知的记录
- **WHEN** 用户以 PID `100` 过滤
- **THEN** 只有 PID 100 的记录命中，PID 未知的记录不命中

#### Scenario: PID 排除剔除命中值

- **GIVEN** 文档含 PID 100 与 PID 200 的行
- **WHEN** 用户在 PID 条件输入 `100` 并开启排除
- **THEN** PID 100 的行被剔除，PID 200 的行保留

#### Scenario: PID 排除保留未知进程号的记录

- **GIVEN** 文档含 PID 100 的行与一行 PID 未知的记录
- **WHEN** 用户在 PID 条件输入 `100` 并开启排除
- **THEN** PID 100 的行被剔除，PID 未知的记录保留

#### Scenario: TID 排除与多值组合

- **GIVEN** 文档含 TID 200 与 TID 300 的行
- **WHEN** 用户在 TID 条件输入 `200 300` 并开启排除
- **THEN** 两个 TID 的行都被剔除，其余行保留

## ADDED Requirements

### Requirement: 文本条件的组合方式、大小写与排除

Tag 与正文条件 SHALL 各自提供三项开关：组合方式（任一命中 / 全部命中）、区分大小写、排除模式。缺省口径与旧壳对齐：任一命中、忽略大小写、不排除。开启「全部命中」时该维度 MUST 要求所有取值同时命中；开启「区分大小写」后 MUST 按大小写敏感比较；开启排除后，满足该维度条件的记录 MUST 被剔除——Tag 排除时无 Tag 的记录 MUST 保留，正文排除照常按正文内容判定。开关状态 SHALL 属于过滤条件的一部分：开关变化后提交或自动生效时 MUST 重建结果集；开关状态未变化时与既有「条件未变化不重建」口径一致。开关随所属条件输入同显隐：所属输入因源格式列集缺失而不呈现时，其开关 SHALL 一并隐藏，已生效过滤条件 MUST NOT 包含该维度。开关状态在会话内保持（语言与主题切换不重置），应用重启后回到缺省值。DLT 字符串维度不提供上述开关，维持其固定口径。

#### Scenario: 正文全部命中

- **GIVEN** 一行正文同时含 `anr` 与 `main`，另一行正文只含 `anr`
- **WHEN** 用户在正文条件输入 `anr main` 并切到「全部命中」后生效
- **THEN** 只有第一行命中

#### Scenario: 正文任一命中为缺省

- **GIVEN** 一行正文含 `anr`，另一行正文含 `main`
- **WHEN** 用户在正文条件输入 `anr main` 并按缺省开关生效
- **THEN** 两行都命中

#### Scenario: 正文区分大小写

- **GIVEN** 一行正文含 `ANR`，不含小写 `anr`
- **WHEN** 用户开启「区分大小写」后以 `anr` 过滤
- **THEN** 该行不命中；关闭「区分大小写」后同样条件该行命中

#### Scenario: Tag 全部命中

- **GIVEN** Tag 条件输入 `a b` 并切到「全部命中」
- **WHEN** 对某行生效过滤
- **THEN** 只有 Tag 同时含 `a` 与 `b` 的行命中

#### Scenario: 正文排除

- **GIVEN** 一行正文含 `debug`，另一行不含
- **WHEN** 用户在正文条件输入 `debug` 并开启排除后生效
- **THEN** 含 `debug` 的行被剔除，另一行保留

#### Scenario: Tag 排除保留无 Tag 记录

- **GIVEN** 一行 Tag 为 `ActivityManager`，另一行无 Tag
- **WHEN** 用户在 Tag 条件输入 `Activity` 并开启排除后生效
- **THEN** Tag 含 `Activity` 的行被剔除，无 Tag 的记录保留

#### Scenario: 开关变化触发重建

- **GIVEN** 正文条件 `timeout` 已按任一命中生效
- **WHEN** 用户切到「全部命中」并提交（或自动生效到点）
- **THEN** 结果集按新开关重建，计数区随之更新

#### Scenario: 开关未变化不重建

- **GIVEN** 正文条件 `timeout` 已生效，开关为缺省组合
- **WHEN** 用户再次回车提交且任何输入与开关均未变化
- **THEN** 结果集、滚动位置与选择保持不变

#### Scenario: 开关随所属输入同显隐

- **GIVEN** 用户打开 DLT 文件，进程、线程与标签条件输入因列集缺失不呈现
- **WHEN** 用户查看过滤行
- **THEN** 这些输入对应的开关一并隐藏，正文与分钟、级别的既有控件照常呈现

#### Scenario: 开关随会话保持、重启回默认

- **GIVEN** 用户开启了正文「区分大小写」
- **WHEN** 用户切换语言或主题
- **THEN** 开关状态保持；应用重启后该开关回到关闭（忽略大小写）
