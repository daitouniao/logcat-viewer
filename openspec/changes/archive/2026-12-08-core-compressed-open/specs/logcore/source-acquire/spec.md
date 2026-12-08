# Spec Delta

## MODIFIED Requirements

### Requirement: 两段式获取流程

源获取 SHALL 分为 plan 与 commit 两段：文件源的 plan 阶段完成存在性检查、格式判定（含压缩源魔数判定与目录列举型容器源的容器目录解析，先于 DLT 魔数判定与文本嗅探）、文本嗅探与代理路由决策，返回获取计划；采集会话的 plan 跳过上述判定，直接返回设备流计划。commit 阶段才执行暂存、解码与索引装载；格式判为 DLT 的源在 commit 阶段执行本地解码后进入索引装载，压缩源与容器源按压缩打开行为装载。plan 阶段 MUST 不写盘、不建索引、不改变任何持久状态，文件源的副作用止于读取首尾样本与文件元数据（大小、修改时间）、压缩源的内存解压判定样本、目录列举型容器源的容器目录解析读取、必要时拉起代理；本地直读源与本地解码源的四要素身份由此算全并随计划结果返回，代理暂存与采集源的身份为空。plan 成功 SHALL 返回计划与可继续 commit 的句柄；commit MUST 复用该句柄，plan 与 commit 两阶段的取消均作用于该句柄。

#### Scenario: plan 只判定不装载

- **GIVEN** 一个可读的本地日志文件与合法配置快照
- **WHEN** 宿主发起 plan
- **THEN** 返回的路由与大小信息可判定来源走向，且该文件内容与所在目录均无任何写入痕迹

#### Scenario: 计划句柄贯穿两阶段

- **GIVEN** 文件源 plan 成功且已拉起代理
- **WHEN** 宿主以同一句柄发起 commit
- **THEN** commit 复用 plan 阶段的判定结果与代理连接，不重复拉起

#### Scenario: plan 之后取消

- **GIVEN** plan 已成功返回、commit 尚未发起
- **WHEN** 宿主以该句柄取消本次获取
- **THEN** 不产生任何装载产物，已拉起的代理连接被释放

#### Scenario: 采集会话跳过探测与代理

- **GIVEN** 宿主以采集会话发起获取，配置模式为自动
- **WHEN** plan 与 commit 执行
- **THEN** 不执行存在性、格式、文本嗅探与代理决策，路由为设备流，采集文件由 core 在暂存目录创建

#### Scenario: DLT 源 plan 判定

- **GIVEN** 一个首部魔数命中的 `.dlt` 文件
- **WHEN** 宿主发起 plan
- **THEN** 返回格式 `Dlt` 与本地解码路由，身份四要素已算全随计划返回，未写盘、未建索引

#### Scenario: DLT 源 commit 解码

- **GIVEN** DLT 源 plan 成功
- **WHEN** 宿主发起 commit
- **THEN** 受理后执行流式解码并进入索引装载，装载完成前宿主以终态事件为准

#### Scenario: 目录列举型容器 plan 解析目录

- **GIVEN** 一个首部命中目录列举型容器魔数且容器目录完好的文件
- **WHEN** 宿主发起 plan
- **THEN** 返回容器类别与 entry 清单，读取范围止于容器目录解析，未写盘、未建索引

### Requirement: 不支持的格式拒绝

文件源在解析之前 SHALL 判定格式：首部命中压缩源魔数时交由压缩源行为处理（不按二进制拒收）；未命中压缩魔数时，首部命中 DLT 魔数 `44 4C 54 01` 判为 DLT；文本嗅探判为非文本的判为二进制；其余按日志文本继续。压缩源魔数判定 MUST 先于 DLT 魔数判定与文本嗅探，格式判定 MUST 先于身份摘要与缓存查找。plan 阶段可判定的拒绝 SHALL 同步返回 UNSUPPORTED_FORMAT（14），`format` 参数取 `Dlt` 或 `Binary`，不建立句柄；commit 受理后才可判定的拒绝（暂存副本）SHALL 发同码错误事件，句柄进入失败态，不发布任何行。拒绝 MUST NOT 产生缓存条目、MUST NOT 改变源描述的渠道与格式轴、MUST NOT 产出成功态的源描述。

#### Scenario: 直读文件非文本被拒

- **GIVEN** 模式为自动或显式关闭、文件可直接打开、首部未命中压缩源魔数与 DLT 魔数且嗅探判为非文本
- **WHEN** plan 执行
- **THEN** 同步返回 UNSUPPORTED_FORMAT，`format` 参数为 `Binary`，不建立句柄、不发布事件，也不产生缓存条目

#### Scenario: DLT 魔数给出格式标签

- **GIVEN** 文件首部 4 字节为 `44 4C 54 01`，其余字节即使会被嗅探判为非文本
- **WHEN** plan 执行
- **THEN** 同步返回 UNSUPPORTED_FORMAT，`format` 参数为 `Dlt`（魔数判定先于嗅探）

#### Scenario: 压缩魔数命中不按二进制拒收

- **GIVEN** 文件首部命中压缩源魔数
- **WHEN** plan 执行
- **THEN** 转入压缩源行为判定，不返回 UNSUPPORTED_FORMAT 的二进制拒收

#### Scenario: 暂存副本非文本被拒

- **GIVEN** 模式为显式开启，或自动模式下直接打开失败已转代理；暂存完成且副本未命中压缩源与 DLT 魔数、嗅探判为非文本
- **WHEN** 装载开始
- **THEN** 发布 UNSUPPORTED_FORMAT 错误事件且 `format` 参数为 `Binary`，句柄进入失败态，不发布任何行，不产生缓存条目

#### Scenario: 拒绝先于缓存查找

- **GIVEN** 目标文件为非文本，且缓存目录中存在其身份键对应的条目
- **WHEN** plan 执行
- **THEN** 同步返回拒绝，不读取、不命中、也不复用该条目
