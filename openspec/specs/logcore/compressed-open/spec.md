# logcore/compressed-open Specification

## Purpose
定义压缩文件与压缩容器源的打开行为契约：压缩魔数识别优先于既有格式判定链，流式压缩源以解压流接入装载管线，容器源按列举形态提供 entry 清单、选择与时间范围扫描，压缩源身份与缓存、各类拒收形态在此收口。

## Requirements

### Requirement: 压缩源识别与内层判定

获取的文件源 SHALL 在 DLT 魔数判定与文本嗅探之前按头部魔数识别压缩形态，识别出的压缩源分两类：流式压缩源（gzip）与容器源（zip、tar.gz、7z）。流式压缩源的内层内容 SHALL 以解压首块为样本执行既有格式判定链：内层命中 DLT 魔数走本地解码，内层判为文本走日志文本直读，内层判为非文本按二进制拒收。经代理暂存获取的压缩源 SHALL 与直读文件执行同一判定与装载行为。plan 阶段的压缩源判定 MUST NOT 写盘，判定所用样本全部来自内存中的解压首块。扩展名 MUST NOT 参与识别，识别只依据内容魔数。

#### Scenario: gzip 流源内层为日志文本

- **GIVEN** 文件首部为 gzip 魔数，解压首块经嗅探判为文本
- **WHEN** plan 执行
- **THEN** 按日志文本路由，plan 阶段不产生解压临时文件（落盘止于 commit 受理后的解压产物）

#### Scenario: gzip 流源内层为 DLT

- **GIVEN** 文件首部为 gzip 魔数，解压首块命中 DLT 魔数
- **WHEN** plan 执行
- **THEN** 路由为本地解码，装载走 DLT 解码链路

#### Scenario: gzip 内层判非文本

- **GIVEN** 文件首部为 gzip 魔数，解压首块经嗅探判为非文本
- **WHEN** plan 执行
- **THEN** 同步返回不支持的格式拒绝，格式参数为二进制，不建立句柄

#### Scenario: 代理暂存副本上的压缩源

- **GIVEN** 压缩文件不可直读，获取经代理暂存副本执行
- **WHEN** plan 与 commit 执行
- **THEN** 判定、entry 列举、选择与装载行为与直读同一压缩文件完全一致

### Requirement: 解压产物装载与损坏处理

流式压缩源的 commit 阶段 SHALL 先解压落临时装载产物、再接入既有装载管线：产物创建、锁标记、独占命名、close 清理与 startup maintain 孤儿回收全部与解码产物同规（产物命名采用压缩专属前缀，maintain 识别该前缀）。落盘只发生在 commit 受理之后，plan 阶段 MUST NOT 写盘。磁盘预检 SHALL 按解压后估算大小执行。下游解析、索引与缓存行为不变。多成员 gzip 流 SHALL 解压全部成员，MUST NOT 只装载首个成员后静默截断。解压过程中遭遇损坏流或意外终止时，SHALL 发布装载失败错误事件，句柄进入失败态，与既有装载失败语义一致，且不产生缓存条目。缓存命中的压缩源 SHALL 仍执行解压与产物落盘以供分页回读（缓存命中免索引、不免解压）。

#### Scenario: 多成员 gzip 全量装载

- **GIVEN** gzip 文件由多个拼接的成员流组成
- **WHEN** commit 装载完成
- **THEN** 行数覆盖全部成员的内容，无成员被静默丢弃

#### Scenario: 损坏流中途失败

- **GIVEN** gzip 文件中部存在损坏的压缩数据
- **WHEN** 装载进行到损坏处
- **THEN** 发布装载失败错误事件，句柄进入失败态，不产出成功态的源描述，不产生缓存条目

#### Scenario: 解压产物随句柄生命周期回收

- **GIVEN** 流式压缩源 commit 受理，解压产物已在宿主 tempDir 创建
- **WHEN** 宿主关闭句柄
- **THEN** 产物被删除；进程残留的孤儿产物在下次启动维护中按压缩产物前缀与锁标记年龄被识别回收

### Requirement: 容器 entry 列举

容器源按列举形态分两类：目录列举型（zip、7z）的 plan 阶段 SHALL 解析容器目录并返回完整 entry 清单，每项含名称与未压缩大小；流式列举型（tar.gz）的 plan 阶段 SHALL 只返回容器类别与列举形态，entry 清单 SHALL 随列举扫描任务渐进上报（见时间范围扫描），plan 不等待全量列举。目录列举型的容器目录损坏或不可解析时 SHALL 同步拒收，不建立句柄；流式列举型的解压流损坏时 SHALL 经列举任务报错终结，由宿主按错误呈现。两类列举均 MUST NOT 写盘，目录列举型的读取范围止于容器目录解析。

#### Scenario: 目录列举型容器 plan 返回清单

- **GIVEN** 文件首部命中目录列举型容器魔数且容器目录完好
- **WHEN** plan 执行
- **THEN** plan 返回完整 entry 清单（名称与大小），读取止于容器目录，文件所在目录无任何写入痕迹

#### Scenario: 流式列举型容器 plan 不等待全量列举

- **GIVEN** 文件首部为 gzip 魔数且解压首块确认内层为 tar 容器
- **WHEN** plan 执行
- **THEN** plan 即时返回容器类别与流式列举形态，entry 清单随后续列举任务渐进到达，plan 未解压整份流

#### Scenario: 目录列举型容器目录损坏拒收

- **GIVEN** 文件首部命中目录列举型容器魔数但容器目录损坏不可解析
- **WHEN** plan 执行
- **THEN** 同步返回拒绝，不建立句柄

#### Scenario: 流式列举型容器流损坏报错

- **GIVEN** 流式列举型容器中部压缩流损坏
- **WHEN** 列举任务进行到损坏处
- **THEN** 列举任务报错终结，已上报的 entry 清单保持有效，不产生装载结果

### Requirement: entry 选择与压缩源身份

容器源的 commit SHALL 携带所选 entry；多 entry 容器在未选择 entry 时 SHALL 以独立错误码同步拒绝且不建立句柄，所选 entry 在容器中不存在时 SHALL 以独立错误码同步拒绝；两类错误码 MUST NOT 复用格式不支持的既有码。单 entry 容器与流式压缩源无须选择。压缩源的身份 SHALL 由压缩文件字节与所选 entry 共同决定：同一容器同一 entry 的缓存条目可复用，不同 entry 之间 MUST NOT 互相命中，压缩文件字节变化后缓存 MUST NOT 命中。

#### Scenario: 多 entry 未选择拒收

- **GIVEN** 容器源含多个 entry
- **WHEN** commit 未携带 entry 选择
- **THEN** 以 entry 专属错误码同步拒绝且不建立句柄，错误码区别于格式不支持码

#### Scenario: 所选 entry 不存在

- **GIVEN** 容器源完好
- **WHEN** commit 携带的 entry 在容器中不存在
- **THEN** 以 entry 专属错误码同步拒绝且不建立句柄，错误码区别于格式不支持码

#### Scenario: 单 entry 容器免选择

- **GIVEN** 容器源仅含一个 entry
- **WHEN** commit 未携带 entry 选择
- **THEN** 直接装载该 entry，不拒绝

#### Scenario: 身份按 entry 隔离

- **GIVEN** 同一容器文件曾被打开且 entry A 已产生缓存条目
- **WHEN** 再次打开并选择 entry B
- **THEN** 不命中 entry A 的缓存条目，为 entry B 建立独立缓存

### Requirement: entry 内容格式判定与嵌套拒收

容器中选中 entry 的内容 SHALL 以其解压后的数据执行既有格式判定链：命中 DLT 魔数走本地解码，判为文本走日志文本直读，判为非文本按二进制拒收。entry 内容命中压缩源魔数时（容器内嵌套压缩文件），SHALL 按不支持的成员格式拒收，MUST NOT 递归展开。拒收均不建立句柄、不产生缓存条目。

#### Scenario: entry 内容为 DLT

- **GIVEN** 选中 entry 解压后首部命中 DLT 魔数
- **WHEN** commit 装载该 entry
- **THEN** 走 DLT 本地解码链路装载

#### Scenario: entry 内容为非文本

- **GIVEN** 选中 entry 解压后经嗅探判为非文本且未命中魔数
- **WHEN** commit 装载该 entry
- **THEN** 按二进制拒收，不建立句柄

#### Scenario: 嵌套压缩 entry 拒收

- **GIVEN** 容器中某 entry 解压后首部命中压缩源魔数（如容器内的 gzip 文件）
- **WHEN** commit 选中该 entry
- **THEN** 按不支持的成员格式拒收，不递归展开，不建立句柄

### Requirement: entry 时间范围扫描

容器源的 plan 完成后，宿主 SHALL 可发起列举扫描任务：目录列举型容器按 entry 渐进上报该 entry 内容的首条与末条时间戳；流式列举型容器的 entry 清单与时间范围由同一任务渐进上报，清单项先于或随其时间范围到达。扫描 MUST 不写盘、MUST NOT 改变装载结果与缓存状态。扫描 SHALL 可取消，取消后不再产生上报。无法从内容解析出时间戳的 entry SHALL 上报为时间范围不可用。commit 受理时进行中的扫描任务 SHALL 自动终止且不再产生上报。扫描完成后任务终结。

#### Scenario: 时间范围渐进上报

- **GIVEN** 容器源 plan 已完成且扫描任务已发起
- **WHEN** 各 entry 的时间范围逐个解析完成
- **THEN** 每 entry 完成即上报一条（首末时间戳），无需等待全部完成

#### Scenario: 流式列举型容器的清单渐进到达

- **GIVEN** 流式列举型容器 plan 已完成且列举扫描任务已发起
- **WHEN** 解压流推进、entry 逐个出现
- **THEN** 清单项（名称与大小）与其时间范围随扫描渐进上报，无需等待全部 entry 列举完成

#### Scenario: 无时间戳的 entry

- **GIVEN** 容器中某 entry 内容不含可识别的时间戳
- **WHEN** 该 entry 扫描完成
- **THEN** 上报该 entry 时间范围不可用，扫描继续其余 entry

#### Scenario: 取消扫描

- **GIVEN** 扫描任务进行中
- **WHEN** 宿主取消该任务
- **THEN** 不再产生任何上报，任务终止

#### Scenario: commit 受理后扫描自动终止

- **GIVEN** 扫描任务进行中
- **WHEN** 宿主以该句柄发起 commit 且受理
- **THEN** 扫描任务自动终止，不再产生任何上报，装载不受影响

### Requirement: 加密与不支持成员的拒收

容器中加密的 entry SHALL 在选中装载时按独立错误码拒收；容器中采用不支持压缩方法的 entry SHALL 在列举结果中可见，选中装载时按独立错误码拒收。两类拒收均不建立句柄、不产生缓存条目，错误按字段归属携带定位信息。

#### Scenario: 加密 entry 选中拒收

- **GIVEN** 容器中某 entry 加密保护
- **WHEN** commit 选中该 entry
- **THEN** 同步返回明确拒收错误，不建立句柄

#### Scenario: 不支持压缩方法的 entry 选中拒收

- **GIVEN** 容器中某 entry 采用不支持的压缩方法，列举时可见
- **WHEN** commit 选中该 entry
- **THEN** 同步返回明确拒收错误，不建立句柄
