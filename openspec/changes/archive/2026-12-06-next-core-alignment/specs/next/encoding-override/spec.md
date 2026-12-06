# next/encoding-override Specification

## Purpose

定义 next 打开本地日志文件时的显式编码选择行为：取值集合、能力守卫、失败口径，以及与自动判定、采集源、DLT 源和设置持久化的边界。

## ADDED Requirements

### Requirement: 显式编码打开入口

界面 SHALL 提供「打开（指定编码）」入口，取值为 `Auto`（缺省）、`Utf8`、`Gbk`、`Utf16Le` 与 `Utf16Be`。选择非 `Auto` 时 SHALL 在文件源 plan 请求的 `options.encoding` 写入该值；选择 `Auto` 时 MUST 省略该字段并沿用引擎自动判定。该入口 SHALL 只影响本地文件源；采集源与 DLT 本地解码源的编码轴 MUST 保持既有行为。编码选择 MUST NOT 持久化，下一次打开 SHALL 回到 `Auto`。入口 SHALL 沿用既有文件选择与打开流程，取消文件选择 MUST NOT 产生装载或错误。

#### Scenario: 显式 GBK 打开

- **GIVEN** 目标文件前段为 ASCII、尾部为 GBK 中文
- **WHEN** 用户选择「打开（指定编码）」并选择 `Gbk`
- **THEN** 文档装载成功，状态栏/元信息编码为 `Gbk`，尾部中文可正常显示

#### Scenario: 显式 UTF-16 打开

- **GIVEN** 目标文件为 UTF-16LE 或 UTF-16BE 编码
- **WHEN** 用户选择对应方向并打开
- **THEN** 文档装载成功，行文本按对应方向归一为可读 UTF-8

#### Scenario: Auto 省略编码字段

- **GIVEN** 用户选择 `Auto`
- **WHEN** 文档打开
- **THEN** plan 请求不携带 `options.encoding`，行为与既有自动判定打开一致

#### Scenario: 取消文件选择

- **GIVEN** 用户已选择「打开（指定编码）」
- **WHEN** 用户在文件选择对话框取消
- **THEN** 不发起装载、不改变当前文档，状态栏无错误提示

### Requirement: 能力守卫与失败口径

打开前 SHALL 读取 `logcore_abi_info` 的 `encodingOverride` 能力：明确支持时允许显式编码；明确不支持或能力未知时，显式编码入口 SHALL 不可用并给出可理解的说明，`Auto` 打开 MUST 不受影响。显式编码被引擎拒绝、装载失败或取消时，界面 SHALL 按既有打开失败口径提示并保持当前文档不变，MUST NOT 留下部分装载的文档。

#### Scenario: 能力不支持时入口不可用

- **GIVEN** 运行中引擎的 ABI 能力集不含 `encodingOverride`
- **WHEN** 用户查看打开菜单
- **THEN** 「打开（指定编码）」不可用并给出说明，`Auto` 打开仍可用

#### Scenario: 能力未知时保守禁用

- **GIVEN** `logcore_abi_info` 缺失或解析失败
- **WHEN** 用户查看打开菜单
- **THEN** 显式编码入口不可用，既有自动判定打开不受影响

#### Scenario: 引擎拒绝时保持当前文档

- **GIVEN** 当前已打开文档 A
- **WHEN** 用户以显式编码打开文档 B 且引擎拒绝
- **THEN** 界面提示打开失败，文档 A 与视图保持不变，不产生部分装载的文档 B

### Requirement: 状态栏编码显示

文档装载成功后，状态栏 SHALL 显示当前文档的编码：显式覆盖时显示所选编码，自动判定时显示引擎判定结果；采集源与 DLT 源 SHALL 按装载回执同口径显示。编码 SHALL 以本地化标签呈现，语言切换后随状态栏刷新。装载失败或无文档时状态栏 MUST NOT 残留上一文档的编码显示。

#### Scenario: 显式编码装载后状态栏显示所选编码

- **GIVEN** 用户以「打开（指定编码）」选择 `Gbk` 并成功装载
- **WHEN** 装载完成
- **THEN** 状态栏编码显示为 `Gbk` 的本地化标签

#### Scenario: 自动判定装载后显示判定结果

- **GIVEN** 用户以既有「打开」路径（`Auto`）成功装载 UTF-16LE 文件
- **WHEN** 装载完成
- **THEN** 状态栏编码显示引擎判定结果（`Utf16Le` 的本地化标签）

#### Scenario: 语言切换后编码标签刷新

- **GIVEN** 状态栏已显示某文档编码
- **WHEN** 用户切换界面语言
- **THEN** 编码标签按新语言刷新，文档与其余状态栏内容不变

#### Scenario: 打开失败不残留编码

- **GIVEN** 当前已打开文档 A 且状态栏显示其编码
- **WHEN** 用户以显式编码打开文档 B 失败
- **THEN** 状态栏仍显示文档 A 的编码，不显示文档 B 的编码
