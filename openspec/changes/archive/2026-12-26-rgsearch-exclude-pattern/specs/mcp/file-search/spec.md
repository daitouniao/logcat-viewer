# Spec Delta：mcp/file-search

## ADDED Requirements

### Requirement: 排除参数的描述披露

`rgsearch` 的工具描述与 `excludePattern` 参数描述 SHALL 写明：剔除在三种结果形态下统一生效、被剔除项不计入计数形态总数与结果上限且不占分页序号、排除判定与主正则共用大小写口径、多行命中以整块判定、非法排除正则的错误指明归属字段。该披露 SHALL 以显式断言测试固化，描述缺失任一条即失败。

#### Scenario: 描述写明三态统一口径

- **WHEN** 检视 `rgsearch` 工具描述与 `excludePattern` 参数描述
- **THEN** 写明剔除同时作用于明细、计数与文件分布三态，计数与分布均为剔除后口径

#### Scenario: 描述写明不计入上限与分页

- **WHEN** 检视上述描述文案
- **THEN** 写明被剔除项不占 `offset` 分页序号、不计入 `maxHits` 上限

#### Scenario: 描述写明大小写与多行口径

- **WHEN** 检视上述描述文案
- **THEN** 写明排除判定与主正则共用 `case` 口径，且多行命中以整块判定

#### Scenario: 非法排除正则的错误可辨识归属

- **GIVEN** 主正则合法、排除正则语法不合法
- **WHEN** 调用 `rgsearch`
- **THEN** 返回 `TOOL_FAILED` 的错误结果，错误描述指明出错的是 `excludePattern`，并携带该原文的定位诊断

#### Scenario: 披露由测试固化

- **GIVEN** 描述一致性测试集
- **WHEN** 描述缺少上述任一情报点
- **THEN** 断言失败

## MODIFIED Requirements

### Requirement: 搜索工具参数面

服务端 SHALL 提供 `rgsearch` 工具，入参 SHALL 为：`path`（必填非空字符串，文件或目录路径）、`pattern`（必填非空字符串，正则语法为引擎正则语法）、`excludePattern`（可选非空字符串，行内容排除正则，引擎正则语法，缺省不启用）、`mode`（可选枚举 content / count / files，缺省 content）、`offset`（可选非负整数，仅明细形态生效）、`glob`（可选字符串数组，文件过滤模式，rg 原生口径，支持 `!` 排除模式）、`case`（可选枚举 sensitive / insensitive / smart，缺省 sensitive）、`maxHits`（可选正整数，缺省 100）、`before` 与 `after`（可选非负整数，上下文行数，缺省 0，仅明细形态生效，其余形态忽略）、`multiline` / `hidden` / `noIgnore`（可选布尔，缺省否）。

#### Scenario: 参数清单与缺省语义

- **WHEN** 检视 rgsearch 的 schema 定义
- **THEN** 入参键与上述清单一致，各可选参数缺省语义与上述一致

#### Scenario: 缺省不启用内容排除

- **WHEN** 以不携带 `excludePattern` 的入参调用 rgsearch
- **THEN** 行为与未引入该参数时一致，任一命中均不被剔除

#### Scenario: 空排除正则按形状错误拒绝

- **WHEN** 以空字符串作为 `excludePattern` 调用 rgsearch
- **THEN** 返回 invalid arguments 并标明无效项，不发起搜索

### Requirement: 描述情报覆盖与体积预算

`rgsearch` 的工具描述与参数描述 SHALL 在不重复的前提下覆盖全部既定情报点：同一情报 MUST 只在一处给细则，另一处至多给摘要；MUST NOT 因压缩而丢失任何情报点（覆盖度以本 change design 的情报点清单为准，并逐条由测试固化）。工具描述 SHALL 保留三条兜底摘要：上下文前后各至多 10 行且两侧独立且为上下文行数而非行号区间、不存在 `context` 参数、`maxHits` 缺省与引擎硬帽数值。

描述体积 SHALL 受上限约束：工具描述不超过 4100 字符，单个参数描述不超过 800 字符，工具描述与全部参数描述合计不超过 6900 字符。该上限 SHALL 以显式断言测试固化，超限即失败。

#### Scenario: 情报点全覆盖

- **GIVEN** 本 change design 列出的情报点清单
- **WHEN** 检视 `rgsearch` 的工具描述与各参数描述
- **THEN** 每个情报点至少在工具描述或对应参数描述中出现一次，且不存在同一细则在两处逐字重复

#### Scenario: 三条硬约束留在工具描述

- **WHEN** 只读取 `rgsearch` 的工具描述、不读任何参数描述
- **THEN** 仍能得知上下文前后各至多 10 行且两侧独立、`before`/`after` 是上下文行数而非行号区间、不存在 `context` 参数、`maxHits` 缺省 100 与引擎硬帽 1000

#### Scenario: 体积上限由测试固化

- **GIVEN** 描述一致性测试集
- **WHEN** 工具描述超过 4100 字符、任一参数描述超过 800 字符、或合计超过 6900 字符
- **THEN** 断言失败

#### Scenario: 参数面与行为不变

- **WHEN** 对比本次变更前后的 `tools/list`
- **THEN** 参数名集合仅新增 `excludePattern`，其余参数名、参数类型、必填性、结果形态与错误码完全一致，描述文本仅按披露需要扩写
