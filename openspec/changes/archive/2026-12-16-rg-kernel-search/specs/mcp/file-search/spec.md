# Spec Delta — mcp/file-search

## Purpose

定义 MCP 通用文件检索工具 `rgsearch` 的行为契约：把引擎的通用行级搜索契约（见 logcore/raw-search）以 MCP 工具形式暴露——任意路径（文件或目录）的 ripgrep 式检索，明确参数形状与校验、结果与截断透传、错误 envelope 通道与描述文案一致性。工具不绑定驻留文档，`mcp/log-access` 既有需求不受影响。

## ADDED Requirements

### Requirement: 搜索工具参数面

服务端 SHALL 提供 `rgsearch` 工具，入参 SHALL 为：`path`（必填非空字符串，文件或目录路径）、`pattern`（必填非空字符串，正则语法为引擎正则语法）、`mode`（可选枚举 content / count / files，缺省 content）、`offset`（可选非负整数，仅明细形态生效）、`glob`（可选字符串数组，文件过滤模式，rg 原生口径，支持 `!` 排除模式）、`case`（可选枚举 sensitive / insensitive / smart，缺省 sensitive）、`maxHits`（可选正整数，缺省 100）、`before` 与 `after`（可选非负整数，上下文行数，缺省 0，仅明细形态生效，其余形态忽略）、`multiline` / `hidden` / `noIgnore`（可选布尔，缺省否）。

#### Scenario: 参数清单与缺省语义

- **WHEN** 检视 rgsearch 的 schema 定义
- **THEN** 入参键与上述清单一致，各可选参数缺省语义与上述一致

### Requirement: 参数校验职责划分

参数校验 SHALL 为严格模式：未声明的键 MUST 拒绝。服务端本地校验 SHALL 限于形状与类型（空 path 或 pattern、非正 maxHits、负 before/after/offset、非法枚举以 invalid arguments 拒绝）；取值域硬帽（maxHits 超引擎硬帽、offset 超宽松上限等）MUST NOT 本地预判，SHALL 由引擎权威判定并原样透传引擎错误。

#### Scenario: 非法参数拒绝

- **GIVEN** 任意可搜索路径
- **WHEN** 以空 pattern、0 的 maxHits、负数 before、负数 offset 或非法枚举任一调用 rgsearch
- **THEN** 返回 invalid arguments 并标明无效项

#### Scenario: 严格模式拒绝未声明键

- **WHEN** 入参携带未声明的键调用 rgsearch
- **THEN** 返回 invalid arguments

#### Scenario: 取值域越帽透传引擎错误

- **GIVEN** 任意可搜索路径
- **WHEN** 以超出引擎硬帽的 maxHits 或超出宽松上限的 offset 调用 rgsearch
- **THEN** 返回引擎的参数错误原样透传，不以 invalid arguments 本地拒绝

### Requirement: 搜索结果与错误通道

rgsearch 输出按结果形态 SHALL 为：content 返回命中列表（每项含相对起始路径的文件路径、1 基物理行号、原始行文本与上下文行）、count 返回精确命中总数与命中文件数、files 返回命中文件分布（路径 + 各文件命中数）；截断标志、行号映射与分页跳过 MUST 与引擎一致透传。引擎的路径错误 MUST 原样透传；引擎加载不可用时 SHALL 沿懒加载降级口径返回错误。工具描述与标题 MUST 写明引擎正则语法口径、「物理行号、原始行文本、不经日志解析」的定位说明、各参数缺省语义与大结果工作流（结果过多时先 count 摸规模、再 files 看分布、以 glob 收窄后 offset 分页取明细），并与实际参数形状、取值域一致，以显式断言测试固化。

#### Scenario: 目录递归返回文件与行号

- **GIVEN** 一个目录含多文件，不同文件内有目标内容
- **WHEN** 以目录路径调用 rgsearch
- **THEN** 返回的命中项分别携带相对路径与物理行号，截断标志为否

#### Scenario: 计数形态返回精确规模

- **GIVEN** 目录下命中总数超过缺省 maxHits
- **WHEN** 以 mode count 调用 rgsearch
- **THEN** 返回精确命中总数与命中文件数，无命中明细，截断标志为否

#### Scenario: 文件分布形态

- **GIVEN** 目录下多文件含目标内容
- **WHEN** 以 mode files 调用 rgsearch
- **THEN** 返回命中文件路径与各自命中数，无命中明细

#### Scenario: 分页透传

- **GIVEN** 目录下命中总数超过 maxHits
- **WHEN** 以 offset 与 maxHits 调用 rgsearch
- **THEN** 返回跳过前 N 个命中后的窗口内命中，截断标志与引擎一致

#### Scenario: 相对路径呈现

- **GIVEN** 目录递归命中子目录内文件
- **WHEN** 调用 rgsearch
- **THEN** 命中项文件路径为相对起始目录的路径

#### Scenario: 单文件搜索

- **GIVEN** 一个含目标内容的文件
- **WHEN** 以该文件路径调用 rgsearch
- **THEN** 返回该文件内命中，文件路径与行号正确

#### Scenario: glob 过滤生效

- **GIVEN** 目录含 `.log` 与 `.txt` 文件均含目标内容
- **WHEN** 以 `glob: ["*.log"]` 调用 rgsearch
- **THEN** 仅 `.log` 文件产生命中

#### Scenario: 大小写缺省敏感

- **GIVEN** 文件含大小写变体内容
- **WHEN** 不带 case 调用 rgsearch
- **THEN** 仅与 pattern 大小写一致的行命中；显式 insensitive 后变体行均命中

#### Scenario: 上下文与多行透传

- **GIVEN** 目录文件含跨行目标内容与命中前后相邻行
- **WHEN** 以 multiline 与 before/after 调用 rgsearch
- **THEN** 命中携带跨行起始行号与上下文行，与引擎返回一致

#### Scenario: 截断标志透传

- **GIVEN** 目录下命中总数超过 maxHits
- **WHEN** 以该 maxHits 调用 rgsearch
- **THEN** 返回命中数等于 maxHits，截断标志为是

#### Scenario: 路径错误透传

- **WHEN** 以不存在的路径调用 rgsearch
- **THEN** 返回路径错误，错误码与引擎口径一致，不吞不改

#### Scenario: 引擎不可用降级

- **GIVEN** 引擎加载不可用
- **WHEN** 调用 rgsearch
- **THEN** 沿引擎懒加载降级口径返回引擎不可用错误
