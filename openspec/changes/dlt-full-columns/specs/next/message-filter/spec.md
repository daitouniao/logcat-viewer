# next/message-filter Specification

## MODIFIED Requirements

### Requirement: 结构化条件控件布局与可用性

结构化条件控件 SHALL 与正文过滤输入位于同一行并位于列标题上方：源格式列集声明的每个可过滤数据列 SHALL 各有一个对应控件并覆盖该列——分钟输入覆盖 Time 列、PID 输入覆盖 PID 列、TID 输入覆盖 TID 列、级别多选入口覆盖 Lv 列、Tag 输入覆盖 Tag 列；DLT 源的 ECU、会话标识、消息计数、Noar、Type、Subtype、APID 与 CTID SHALL 各覆盖对应列。过滤行高度 SHALL 保持 24 DIP，不因新增控件增高。每个控件的左端 SHALL 对齐对应列的文本起点，宽度 SHALL 与该列宽一致。窗口宽度变化或拖拽列宽时，各控件 SHALL 同步跟随；窗口窄于内容时 SHALL 从右侧裁剪，MUST NOT 崩溃或改写已保存列宽。未打开文档时全部条件控件 MUST 不可编辑、不可展开；过滤查询进行中全部文本输入 SHALL 保持可编辑，级别入口与「仅看标记」MUST NOT 可展开或切换；语言或主题切换后 SHALL 按当前选择与文案重绘。

#### Scenario: 各控件与对应列对齐

- **GIVEN** 已打开一个 logcat 文件
- **WHEN** 用户查看过滤行与列标题
- **THEN** 分钟、PID、TID、级别与 Tag 控件分别位于 Time、PID、TID、Lv、Tag 列上方，左端与宽度同对应列一致

#### Scenario: DLT 头部字段控件与列对齐

- **GIVEN** 已打开一个 DLT 文件
- **WHEN** 用户查看过滤行与列标题
- **THEN** ECU、会话标识、消息计数、Noar、Type、Subtype、APID 与 CTID 控件分别位于对应列上方，左端与宽度同对应列一致，不呈现 PID、TID 与 Tag 控件

#### Scenario: 拖拽列宽后控件跟随

- **GIVEN** 用户正在拖动 Time 列的右边界
- **WHEN** Time 列宽度变化
- **THEN** 分钟输入的位置与宽度随该列同步变化，其余控件保持与各自列对齐

#### Scenario: 窄窗裁剪

- **GIVEN** 窗口宽度不足以容纳当前列宽总和
- **WHEN** 用户缩窄窗口
- **THEN** 过滤行从右侧裁剪，界面保持可用，不崩溃

#### Scenario: 无文档时结构化控件不可用

- **GIVEN** 应用尚未打开任何文件
- **WHEN** 用户查看过滤行
- **THEN** 结构化条件控件不可输入或展开，界面其余部分保持可用

#### Scenario: 查询进行中文本条件仍可编辑

- **GIVEN** 一次过滤查询尚未完成
- **WHEN** 用户查看过滤行
- **THEN** 全部文本条件输入保持可编辑，级别按钮与「仅看标记」不可用，界面保持进行中反馈

#### Scenario: 语言切换刷新条件文案

- **GIVEN** 过滤行可见且部分条件已设置
- **WHEN** 用户切换界面语言
- **THEN** 各条件占位提示、级别按钮与已设置的输入内容保持可用，文案按新语言刷新

## REMOVED Requirements

### Requirement: 不具备元数据维度的源的条件输入可用性

**Reason**: DLT 移除复合标签列并新增八个头部字段条件，条件输入改为按列集声明推导，原契约对 DLT 维度的列举与行为已失效。
**Migration**: 宿主按源格式列集的声明推导条件控件；DLT 不再呈现标签条件，改为呈现 ECU、会话标识、消息计数、Noar、Type、Subtype、APID 与 CTID 条件。

## ADDED Requirements

### Requirement: 按列集推导的条件输入可用性

当当前文档的源格式不存在某数据列时，宿主 SHALL NOT 呈现该列对应的条件输入，其已生效过滤条件 MUST NOT 包含该列；列集声明中具备的列（含 DLT 的头部字段）与「仅看标记」SHALL 照常可用。维度输入随文档装载确定，装载导致的条件清除与恢复按既有契约执行。用户输入其余条件并生效时，过滤行为与全维度格式下的既有契约一致。

#### Scenario: DLT 文件不呈现进程线程与标签条件

- **WHEN** 用户打开 DLT 文件并查看过滤行
- **THEN** 不呈现进程、线程与标签条件输入，级别、分钟、正文与 ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID 条件照常呈现且可用

#### Scenario: DLT 文件头部字段过滤正常生效

- **GIVEN** 已装载 DLT 文件
- **WHEN** 用户在 ECU 或 APID 条件输入取值并生效
- **THEN** 命中视图、计数与锚定行为与既有过滤契约一致，命中行按对应字段匹配

#### Scenario: DLT 文件正文过滤正常生效

- **GIVEN** 已装载 DLT 文件
- **WHEN** 用户在正文条件输入关键词并生效
- **THEN** 命中视图、计数与锚定行为与既有过滤契约一致

#### Scenario: 切回全维度格式条件恢复

- **WHEN** 用户查看完 DLT 文件后打开 logcat 格式文件
- **THEN** 进程、线程与标签条件输入恢复呈现，DLT 头部字段条件不再呈现，可用性与既有契约一致
