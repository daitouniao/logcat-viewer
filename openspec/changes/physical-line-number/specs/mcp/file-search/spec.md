# Spec Delta

## MODIFIED Requirements

### Requirement: 搜索结果与错误通道

rgsearch 输出按结果形态 SHALL 为：content 返回命中列表（每项含相对起始路径的文件路径、0 基物理行号、原始行文本与上下文行）、count 返回精确命中总数与命中文件数、files 返回命中文件分布（路径 + 各文件命中数）；截断标志、行号映射与分页跳过 MUST 与引擎一致透传。命中行号 SHALL 为 0 基物理行号（源文件行序减一），上下文行的行号同基址，MUST NOT 使用 1 基行号。引擎的超时标志（部分结果）与命中来源编码标注 MUST 与引擎一致透传：超时标志与截断标志在输出中为相互独立的字段。引擎的路径错误 MUST 原样透传；引擎加载不可用时 SHALL 沿懒加载降级口径返回错误。正则语法不合法时 SHALL 以失败结果拒绝，错误码取 `TOOL_FAILED`，错误描述 SHALL 为专用形态而非通用失败前缀：描述 SHALL 指出出错 pattern 原文、给出错误位置的字节偏移与行列号，并附上带指示符的引擎诊断原文，且指示符指向该 pattern 原文内的出错字符。工具描述与标题 MUST 写明引擎正则语法口径、「0 基物理行号、原始行文本、不经日志解析」的定位说明、各参数缺省语义与大结果工作流（结果过多时先 count 摸规模、再 files 看分布、以 glob 收窄后 offset 分页取明细），并 MUST 写明：路径受允许根策略约束、未配置允许根时任何调用被整体禁用及其自纠反馈口径、目录搜索缺省注入排除模式、搜索受超时时限约束且超时返回部分结果、非 UTF-8 文件探测转码后命中标注来源编码、白名单 glob 覆盖 ignore 规则与隐藏项判定、该覆盖使隐藏项开关与无视 ignore 开关对被匹配文件不再生效、同一文件被多个模式命中时以靠后的模式为准、以及以靠后的排除模式收窄命中范围的写法；描述与实际参数形状、取值域一致，以显式断言测试固化。

#### Scenario: 目录递归返回文件与行号

- **GIVEN** 一个目录含多文件，不同文件内有目标内容
- **WHEN** 以目录路径调用 rgsearch
- **THEN** 返回的命中项分别携带相对路径与 0 基物理行号，截断标志为否

#### Scenario: 命中行号为物理行序减一

- **GIVEN** 一个文件，目标内容位于该文件第 1 行与第 5 行
- **WHEN** 以该文件路径调用 rgsearch
- **THEN** 两条命中的行号分别为 0 与 4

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
- **THEN** 返回跳过前 N 个命中后的窗口内命中，上下文归属与引擎口径一致（被跳过命中不贡献上下文行），截断标志与引擎一致

#### Scenario: 超时部分结果透传

- **GIVEN** 服务端配置的超时时限小于某目录全量扫描耗时
- **WHEN** 以该目录调用 rgsearch
- **THEN** 返回时限内已收集的部分结果，超时标志为是，截断标志与上限口径一致

#### Scenario: 编码标注透传

- **GIVEN** 目录含 GBK 编码且含中文目标内容的文件
- **WHEN** 以该中文内容调用 rgsearch
- **THEN** 该文件命中正常返回且携带来源编码标注，其余命中不带该标注

#### Scenario: 相对路径呈现

- **GIVEN** 目录递归命中子目录内文件
- **WHEN** 调用 rgsearch
- **THEN** 命中项文件路径为相对起始目录的路径

#### Scenario: 单文件搜索

- **GIVEN** 一个含目标内容的文件
- **WHEN** 以该文件路径调用 rgsearch
- **THEN** 返回该文件内命中，文件路径与 0 基物理行号正确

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
- **THEN** 命中携带跨行起始行号与上下文行，与引擎返回一致，行号口径同为 0 基物理行号

#### Scenario: 截断标志透传

- **GIVEN** 目录下命中总数超过 maxHits
- **WHEN** 以该 maxHits 调用 rgsearch
- **THEN** 返回命中数等于 maxHits，截断标志为是，超时标志为否

#### Scenario: 路径错误透传

- **WHEN** 以不存在的路径调用 rgsearch
- **THEN** 返回路径错误，错误码与引擎口径一致，不吞不改

#### Scenario: 引擎不可用降级

- **GIVEN** 引擎加载不可用
- **WHEN** 调用 rgsearch
- **THEN** 沿引擎懒加载降级口径返回引擎不可用错误

#### Scenario: 非法正则以专用形态拒绝

- **GIVEN** 路径存在
- **WHEN** 以语法不合法的 pattern `[unclosed` 调用 rgsearch
- **THEN** 返回错误码 `TOOL_FAILED` 的错误结果，错误描述为专用形态：含该 pattern 原文、出错位置的字节偏移与行列号、带指示符的引擎诊断原文，指示符指向该原文内的出错字符

#### Scenario: 引擎不同代时正则拒绝降级为不含位置的形态

- **GIVEN** 已加载的引擎产物不提供正则诊断能力（错误参数中无诊断附注键）
- **WHEN** 以语法不合法的 pattern 调用 rgsearch
- **THEN** 仍返回错误码 `TOOL_FAILED` 的错误结果，错误描述指出正则无效且不携带位置与诊断原文，SHALL NOT 伪装成带定位信息的形态

#### Scenario: 描述写明白名单 glob 覆盖口径

- **GIVEN** 工具描述文案与 glob 参数描述
- **WHEN** 检视其中对 glob 语义的说明
- **THEN** 写明白名单 glob 覆盖 ignore 规则与隐藏项判定、该覆盖使隐藏项开关与无视 ignore 开关对被匹配文件不再生效、同一文件被多个模式命中时以靠后的模式为准、以及以靠后的排除模式收窄命中范围的写法
