# mcp/file-search Specification

## Purpose
定义 MCP 通用文件检索工具 `rgsearch` 的行为契约：把引擎的通用行级搜索契约（见 logcore/raw-search）以 MCP 工具形式暴露——任意路径（文件或目录）的 ripgrep 式检索，明确参数形状与校验、结果与截断透传、错误 envelope 通道与描述文案一致性。工具不绑定驻留文档，`mcp/log-access` 既有需求不受影响。

## Requirements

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

rgsearch 输出按结果形态 SHALL 为：content 返回命中列表（每项含相对起始路径的文件路径、1 基物理行号、原始行文本与上下文行）、count 返回精确命中总数与命中文件数、files 返回命中文件分布（路径 + 各文件命中数）；截断标志、行号映射与分页跳过 MUST 与引擎一致透传。引擎的超时标志（部分结果）与命中来源编码标注 MUST 与引擎一致透传：超时标志与截断标志在输出中为相互独立的字段。引擎的路径错误 MUST 原样透传；引擎加载不可用时 SHALL 沿懒加载降级口径返回错误。正则语法不合法时 SHALL 以失败结果拒绝，错误码取 `TOOL_FAILED`，错误描述 SHALL 为专用形态而非通用失败前缀：描述 SHALL 指出出错 pattern 原文、给出错误位置的字节偏移与行列号，并附上带指示符的引擎诊断原文，且指示符指向该 pattern 原文内的出错字符。工具描述与标题 MUST 写明引擎正则语法口径、「物理行号、原始行文本、不经日志解析」的定位说明、各参数缺省语义与大结果工作流（结果过多时先 count 摸规模、再 files 看分布、以 glob 收窄后 offset 分页取明细），并 MUST 写明：路径受允许根策略约束、未配置允许根时任何调用被整体禁用及其自纠反馈口径、目录搜索缺省注入排除模式、搜索受超时时限约束且超时返回部分结果、非 UTF-8 文件探测转码后命中标注来源编码、白名单 glob 覆盖 ignore 规则与隐藏项判定、该覆盖使隐藏项开关与无视 ignore 开关对被匹配文件不再生效、同一文件被多个模式命中时以靠后的模式为准、以及以靠后的排除模式收窄命中范围的写法；描述与实际参数形状、取值域一致，以显式断言测试固化。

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

### Requirement: 路径允许根策略

rgsearch 的搜索路径 SHALL 受允许根白名单约束：白名单来源为服务端部署侧配置文件，由用户编辑维护。搜索路径（单文件与目录同等受限）SHALL 经规范化处理后与白名单逐项比对，规范化 MUST 消除相对段与别名形态（含符号链接与大小写形态），白名单比对 SHALL 以规范化后的形态进行；未落在任一允许根内的路径 MUST 以路径越界错误拒绝，错误码取 `TOOL_PATH_FORBIDDEN`，错误描述指明该路径不受允许并 SHALL 附带当前生效的允许根清单，供调用方自选合法路径重试。白名单未配置或为空时 rgsearch MUST 整体禁用：任何调用均以 `TOOL_PATH_FORBIDDEN` 拒绝，不发起任何搜索。禁用态的错误描述 SHALL 为可自纠口径，SHALL 同时包含三项要素：禁用原因（未配置允许根白名单，非路径或模式错误）、配置文件落位与所需配置项（允许根白名单）、配置保存后重试即生效（无需重启服务端）。禁用态下该工具 SHALL 仍保持注册与可列举，其描述含禁用行为说明，MUST NOT 因禁用从工具清单移除。

#### Scenario: 白名单内目录正常搜索

- **GIVEN** 配置文件白名单含某目录，该目录内文件含目标内容
- **WHEN** 以该目录调用 rgsearch
- **THEN** 正常返回命中

#### Scenario: 白名单外路径拒绝

- **GIVEN** 配置文件白名单不含某路径
- **WHEN** 以该路径调用 rgsearch
- **THEN** 返回错误码 `TOOL_PATH_FORBIDDEN` 的错误结果，错误描述指明该路径并附带当前允许根清单，不发起搜索

#### Scenario: 相对段与别名不可绕过

- **GIVEN** 白名单含某目录
- **WHEN** 分别以携带相对段（父目录再折返）与符号链接别名形态的路径指向白名单外的目标调用 rgsearch
- **THEN** 规范化后均判定为白名单外，拒绝且错误描述指明实际目标

#### Scenario: 未配置时整体禁用

- **GIVEN** 服务端无配置文件或白名单为空
- **WHEN** 以任意存在路径调用 rgsearch
- **THEN** 返回错误码 `TOOL_PATH_FORBIDDEN`，错误描述同时含禁用原因、配置文件落位与所需配置项、配置保存后重试即生效三项要素，不发起任何搜索

#### Scenario: 禁用态下工具仍可列举

- **GIVEN** 服务端无配置文件或白名单为空
- **WHEN** 客户端发出工具列举请求
- **THEN** rgsearch 仍在工具清单中且描述含禁用行为说明，未从清单移除

### Requirement: 搜索配置文件

服务端 SHALL 从部署侧配置文件读取搜索策略，配置项 SHALL 含：允许根白名单（路径列表）、缺省排除模式列表、搜索超时时限（毫秒）。配置文件 SHALL 由用户编辑维护，服务端随构建携带缺省模板（白名单为空），配置文件缺失或缺项时对应策略按禁用/缺省口径执行且 MUST NOT 使服务端启动失败。单项配置取值非法时 SHALL 逐项回落到该项缺省口径并经标准错误通道输出诊断，MUST NOT 使服务端启动失败或使其他配置项失效；允许根条目不校验存在性，指向不存在路径的条目按比对口径自然拒绝。缺省排除模式 SHALL 注入目录形态搜索的排除过滤（与调用方 glob 叠加，缺省排除不可被调用方包含模式解除；单文件形态不适用，与引擎对显式文件参数的口径一致）；搜索超时时限 SHALL 随每次搜索下发给引擎。配置文件的落位路径与文件名属于部署约定，MUST 在 mcp 侧文档与工具描述可触达的说明中写明。

#### Scenario: 缺省排除注入目录搜索

- **GIVEN** 配置缺省排除含常见编译产物目录模式，目录树内该类目录与普通目录均含目标内容
- **WHEN** 不带 glob 调用 rgsearch
- **THEN** 编译产物目录内无命中，普通目录正常命中

#### Scenario: 调用方 glob 与缺省排除叠加

- **GIVEN** 同上配置，目录含 `.log` 文件且部分位于缺省排除目录内
- **WHEN** 以 `glob: ["*.log"]` 调用 rgsearch
- **THEN** 命中仅来自缺省排除目录之外的 `.log` 文件

#### Scenario: 单文件形态不受缺省排除影响

- **GIVEN** 一个位于缺省排除目录内的文件含目标内容
- **WHEN** 以该文件路径直接调用 rgsearch
- **THEN** 该文件照常搜索并命中

#### Scenario: 超时时限下发引擎

- **GIVEN** 配置超时时限为某取值
- **WHEN** 发起一次超过该时限的搜索
- **THEN** 搜索在时限量级停止并返回部分结果与超时标志

#### Scenario: 配置缺失不致启动失败

- **GIVEN** 部署目录无配置文件
- **WHEN** 客户端拉起服务端并握手
- **THEN** 服务端正常启动，其余工具不受影响，rgsearch 按未配置口径整体禁用

#### Scenario: 非法配置值逐项回落并诊断

- **GIVEN** 配置文件中搜索超时时限为非法取值（如负数）
- **WHEN** 服务端读取该配置并发起搜索
- **THEN** 超时时限回落缺省值，标准错误输出该项诊断，允许根与缺省排除等其余配置项不受影响，调用不失败

### Requirement: 搜索不阻塞服务端消息处理

rgsearch 的引擎执行 SHALL 在不占用服务端消息处理主线的形态下进行：搜索进行期间，服务端 MUST 能够继续受理并完成其他工具调用（含已打开文档的读取与查询类调用）；已打开文档的解析与查询 MUST NOT 因正在进行的搜索而失去响应。rgsearch 工具调用本身 SHALL 维持同步请求响应形态：不引入作业标识、轮询或订阅通道；超时后 SHALL 以该次调用的响应返回部分结果与超时标志。

#### Scenario: 搜索期间其他工具调用可完成

- **GIVEN** 一次耗时超过配置时限量级的目录搜索正在进行
- **WHEN** 并发调用任一已打开文档的读取类工具
- **THEN** 该调用在正常时限内完成返回，不因搜索阻塞而失败或悬挂

#### Scenario: 搜索仍为同步请求响应

- **GIVEN** 任意 rgsearch 调用
- **WHEN** 检查其响应形态
- **THEN** 该调用以单一响应返回最终结果（含超时时的部分结果），无作业标识或后续轮询通道
