# Spec Delta: logcore/raw-search

## MODIFIED Requirements

### Requirement: glob 文件过滤

搜索 SHALL 支持调用方提供 glob 模式列表过滤参与搜索的文件；匹配语义与 ripgrep 原始 glob 口径一致：模式按文件相对起始路径匹配，支持以 `!` 前缀的排除模式，同一文件被多个模式命中时以靠后的模式为准。提供白名单 glob 时，被其匹配的文件重新参与搜索，覆盖 ignore 规则与隐藏项判定对该文件的排除（rg 原生口径，已以 rg 实测取证）。仅提供排除模式时不存在白名单，ignore 规则与隐藏项判定照常生效。提供 glob 时，仅匹配过滤结果的文件参与搜索；未提供时不额外过滤。

#### Scenario: glob 收窄范围

- **GIVEN** 目录含 `.log` 与 `.txt` 文件各含目标内容
- **WHEN** 以 `*.log` glob 发起搜索
- **THEN** 仅 `.log` 文件产生命中

#### Scenario: glob 排除模式

- **GIVEN** 目录含 `a.log` 与子目录 `node_modules/b.log` 均含目标内容
- **WHEN** 以 `["*.log", "!node_modules/**"]` glob 发起搜索
- **THEN** `a.log` 产生命中，`node_modules/b.log` 被排除不产生命中

#### Scenario: 白名单 glob 覆盖隐藏项与 ignore 排除

- **GIVEN** 目录含含目标内容的普通文件、点开头的隐藏文件，以及被目录内 ignore 规则排除的文件
- **WHEN** 以能匹配这三类文件的白名单 glob 发起搜索
- **THEN** 三类文件均参与搜索并产生命中

#### Scenario: 仅排除模式不覆盖隐藏项与 ignore 排除

- **GIVEN** 目录含点开头的隐藏文件与被目录内 ignore 规则排除的文件，二者均含目标内容
- **WHEN** 以仅含 `!` 排除模式、不含白名单的 glob 发起搜索
- **THEN** 隐藏文件与被 ignore 规则排除的文件均不产生命中

#### Scenario: 后置排除模式优先于前置包含模式

- **GIVEN** 目录含两个均被同一包含模式命中的目标文件
- **WHEN** 以「包含模式 + 靠后的排除模式排除其中之一」的 glob 发起搜索
- **THEN** 仅未被靠后排除模式排除的文件产生命中

#### Scenario: 后置包含模式优先于前置排除模式

- **GIVEN** 目录含一个被排除模式排除、同时被包含模式命中的目标文件
- **WHEN** 以「排除模式在前 + 靠后的包含模式」的 glob 发起搜索
- **THEN** 该文件产生命中（靠后的包含模式胜出），排除模式未生效
