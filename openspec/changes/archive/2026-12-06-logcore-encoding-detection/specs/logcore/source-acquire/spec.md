# logcore/source-acquire Specification

## MODIFIED Requirements

### Requirement: 配置只经快照传入

core MUST NOT 读取任何配置文件，不感知设置存储路径、存储格式与默认值规则；判定与装载所需的全部配置（模式、代理参数、嗅探窗口与阈值、暂存目录、缓存目录与容量上限、可选编码覆盖）SHALL 由宿主在请求中一次性传入。请求 SHALL 为单一对象并按契约字段集校验：缺必填项或取值非法 MUST 返回参数错误并以字段路径指明位置；未声明字段 MUST 被忽略；缺省项 SHALL 按 core 声明的默认值生效；采集请求 MUST NOT 要求路径、代理配置与缓存目录。可选编码覆盖取值 SHALL 为 `Utf8` 或 `Gbk`，省略表示自动判定；取值非法 MUST 返回参数错误并以字段路径指明位置。

#### Scenario: core 不读配置文件

- **GIVEN** 宿主环境中存在任意内容的设置文件
- **WHEN** plan 与 commit 执行
- **THEN** 判定结果只取决于请求中传入的快照，与该文件内容无关

#### Scenario: 缺必填字段报字段名

- **GIVEN** 一个文件请求缺少代理配置
- **WHEN** plan 执行
- **THEN** 返回参数错误，参数中的字段路径指出缺失的是代理配置，且不产生任何装载副作用

#### Scenario: 缺省值生效

- **GIVEN** 文件请求省略嗅探窗口与阈值
- **WHEN** plan 执行
- **THEN** 按 core 声明的默认值判定，行为与显式传入默认值一致

#### Scenario: 未知字段被忽略

- **GIVEN** 请求携带契约未声明的字段
- **WHEN** plan 执行
- **THEN** 请求正常执行，不因未知字段报错

#### Scenario: 采集请求不要求文件字段

- **GIVEN** 采集会话请求只带暂存目录与设备标注
- **WHEN** plan 与 commit 执行
- **THEN** 不因缺少路径、代理配置与缓存目录报错

#### Scenario: 编码覆盖字段按字段路径校验

- **GIVEN** 一个文件请求携带无法识别的编码覆盖取值
- **WHEN** plan 执行
- **THEN** 返回参数错误，参数中的字段路径指向该编码字段，不产生任何装载副作用
