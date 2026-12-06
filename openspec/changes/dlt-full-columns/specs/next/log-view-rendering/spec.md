# next/log-view-rendering Specification

## MODIFIED Requirements

### Requirement: 可见行内容与源一致

任一滚动位置下的可见行 SHALL 与源文件对应记录一致：logcat 源 SHALL 包括序号、时间、进程、线程、级别、标签与正文；DLT 源 SHALL 包括序号、时间、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、级别与正文。解码型格式（如 DLT）以解码产出的规范文本行为源，其可见行 SHALL 与该规范行一致。跨页边界处 MUST NOT 出现重复行或缺失行。

#### Scenario: 跨页边界滚动

- **WHEN** 用户从某页末尾连续滚动到下一页开头
- **THEN** 行序号连续递增，同一记录只出现一次，不跳过任何记录

#### Scenario: 对比可见行与源文件

- **WHEN** 用户在任意位置查看若干可见行
- **THEN** 这些行的各列与源文件中的对应记录一致；logcat 源为时间、级别、标签与正文，DLT 源为时间、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、级别与正文

## REMOVED Requirements

### Requirement: 列集随源格式

**Reason**: DLT 列集由四列扩展为十一列，旧列集与列序契约被新契约取代。
**Migration**: 宿主按引擎下发的十一列声明渲染；删除对 DLT 复合标签列与少列布局的依赖，按新列标识取值。

## ADDED Requirements

### Requirement: 列集与列序随源格式

日志列表呈现的固定列集合 SHALL 随当前文档的源格式列集变化：引擎为该源格式声明的每个数据列 SHALL 各呈现一列，序号列与正文列 SHALL 恒在。源格式未声明的维度 MUST NOT 呈现对应列。DLT 源的列序 SHALL 为时间、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、级别、正文；logcat 源的列序 SHALL 保持既有界面的时间、进程、线程、级别、标签顺序。对解码型格式（源文件为二进制、装载时本地解码），记录的原文与呈现内容 SHALL 指解码后的规范文本行，与列表可见行一致；选择、复制与完整记录等契约中的「源记录原文」同此口径。各列表头文案 SHALL 由本地化资源提供，新增列 MUST 有对应列名文案并随界面语言切换。列集变化 SHALL 同步驱动表头、列分隔线、自绘行内容与既有过滤行控件的排布；MUST NOT 因列集变化出现错位、崩溃或残留上一格式的列。行内容呈现 SHALL 只填充该源格式具备的字段，缺失字段留空。

#### Scenario: 打开 DLT 文件呈现十一数据列

- **GIVEN** DLT 源格式声明时间、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、级别与正文数据列，不含进程、线程与复合标签
- **WHEN** 用户打开 DLT 文件完成装载
- **THEN** 表头按声明顺序呈现十一列，各行各列与源记录一致，不呈现进程、线程与复合标签列

#### Scenario: DLT 行缺失字段留空

- **GIVEN** 用户查看一条不含扩展头的 DLT 记录
- **WHEN** 该行渲染
- **THEN** Type、Subtype、APID、CTID 与级别列留空，ECU、会话标识、消息计数、Noar 与正文正常呈现

#### Scenario: 非日志类消息级别留空

- **GIVEN** 用户查看一条应用跟踪或控制类 DLT 记录
- **WHEN** 该行渲染
- **THEN** 级别列留空，Type 与 Subtype 列照常呈现

#### Scenario: 列集切换不残留

- **WHEN** 用户查看完 DLT 文件后打开 logcat 格式文件
- **THEN** 表头恢复为 logcat 格式的完整列集（含进程、线程与标签），不残留 DLT 的十一列布局

#### Scenario: 既有交互在新列集下不变

- **GIVEN** 用户已打开 DLT 文件
- **WHEN** 用户拖拽列宽、选择行、复制或打开完整记录窗口
- **THEN** 各交互行为与 logcat 格式下的既有契约一致，仅列集不同
