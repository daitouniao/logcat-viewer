# Spec Delta

## MODIFIED Requirements

### Requirement: 过滤条件与生效方式

新壳 SHALL 在列标题上方提供正文过滤输入，并按列对齐提供级别多选、PID、TID、Tag 与分钟条件控件。正文与 Tag 取值 SHALL 去除首尾空白后按 Unicode 空白切词，粘贴内容中的换行按空白处理，丢弃空词并按区域无关的大小写折叠去重；PID、TID 与分钟取值 SHALL 按同样规则切词后解析为整数集合。所有维度为空且「仅看标记」关闭时视为未设置过滤；正文输入为空而其他条件非空时，按回车 SHALL 应用其余条件，MUST NOT 视为清除。生效后 MUST 保留各输入原文，MUST NOT 回写归一化结果。正文 MUST 大小写不敏感、任一命中（`or`）、只作用于记录正文；Tag MUST 大小写不敏感、子串匹配、任一命中；不同维度之间 MUST 全部满足，同一维度内 MUST 任一命中。在任一条件输入框按回车 SHALL 应用当前全部输入；级别面板以点击外部、再次点击入口或窗口失焦方式关闭时 SHALL 应用当前全部输入（含尚未回车的文本），按 Esc 关闭 SHALL 放弃本次勾选。归一化后的条件与当前已生效条件相同时 MUST NOT 重建视图。正文关键词条数与单条长度 MUST 遵守 core 上限，长度按 Unicode 标量计数；PID、TID 与分钟 MUST 为合法整数，分钟 MUST 在 0–59；超出或非法时 MUST 按过滤失败提示，MUST NOT 静默截断或降级。

#### Scenario: 回车生效并显示命中行

- **GIVEN** 已装载一份包含若干记录的文件
- **WHEN** 用户在过滤输入框输入 `timeout` 并按回车
- **THEN** 列表只显示正文包含 `timeout` 的记录，并呈现命中数

#### Scenario: 多关键词任一命中

- **GIVEN** 一行正文含 `start`，另一行正文含 `timeout`，其余行两者都不含
- **WHEN** 用户输入 `start timeout` 并生效
- **THEN** 两行都命中，其余行不命中

#### Scenario: 大小写不敏感

- **GIVEN** 某行正文含 `TIMEOUT`
- **WHEN** 用户以 `timeout` 作为过滤条件生效
- **THEN** 该行命中

#### Scenario: 只匹配正文

- **GIVEN** 某行 tag 含 `timeout`，正文不含该词
- **WHEN** 用户以 `timeout` 作为过滤条件生效
- **THEN** 该行不命中

#### Scenario: 连续空白与全角空格都切词

- **GIVEN** 某行正文含 `start`，另一行正文含 `timeout`
- **WHEN** 用户输入 `start　 timeout`（含全角空格与连续空格）并生效
- **THEN** 与输入 `start timeout` 的结果一致，两行都命中

#### Scenario: 首尾空白不计入取值

- **GIVEN** 用户输入内容为前后带空白的 ` start `
- **WHEN** 按回车生效
- **THEN** 过滤取值按 `start` 处理，与直接输入 `start` 的结果一致

#### Scenario: 相同关键词集合不重建视图

- **GIVEN** 过滤已按 `start timeout` 生效，用户已滚动到命中结果中段
- **WHEN** 用户再次输入 `timeout  start`（顺序不同）并按回车
- **THEN** 列表内容、滚动位置与选择状态保持不变

#### Scenario: 仅空白输入视为未设置过滤

- **GIVEN** 过滤已生效且正文以外的条件均为空
- **WHEN** 用户把正文输入改为仅含空白并按回车
- **THEN** 恢复全量视图，效果与清除过滤一致

#### Scenario: 关键词规模超出上限

- **GIVEN** 用户输入的关键词条数或单条长度超过 core 的公开上限
- **WHEN** 按回车生效
- **THEN** 状态栏呈现可理解的过滤失败提示，原视图与输入保持不变，不呈现部分结果

#### Scenario: 大小写不同的重复关键词只算一个

- **GIVEN** 用户输入 `Error error`
- **WHEN** 按回车生效
- **THEN** 结果与只输入 `Error` 一致，不因重复词改变命中集

#### Scenario: 回车后焦点留在输入框

- **GIVEN** 任一条件输入框获得焦点且输入内容非空
- **WHEN** 按回车生效
- **THEN** 焦点仍停留在该输入框，可直接继续修改条件

#### Scenario: 空输入回车按清除处理

- **GIVEN** 过滤已生效且正文以外的条件均为空，用户清空正文输入后按回车
- **WHEN** 清除完成
- **THEN** 恢复全量视图，焦点交回日志区，与按 Esc 一致

#### Scenario: 正文为空但其他条件存在时只应用其余条件

- **GIVEN** 级别已选中 Error，正文输入为空，Tag 等其他条件为空
- **WHEN** 用户在正文输入框按回车
- **THEN** 列表只显示 Error 级别记录，过滤不被清除，焦点留在正文输入框

#### Scenario: 级别切换带上未回车的文本

- **GIVEN** 用户在 Tag 输入框输入 `Activity` 但尚未回车
- **WHEN** 用户勾选级别 Error
- **THEN** 级别与 Tag 条件同时生效，列表只显示 Error 级别且 Tag 含 `Activity` 的记录

#### Scenario: 生效后输入框原文不被回写

- **GIVEN** 用户输入 `  Error   error  `
- **WHEN** 按回车生效
- **THEN** 输入框仍显示 `  Error   error  `，不被改写为归一化结果

#### Scenario: 粘贴含换行的文本按空白切词

- **GIVEN** 用户粘贴 `start\ntimeout`
- **WHEN** 按回车生效
- **THEN** 按 `start` 与 `timeout` 两个关键词处理，与用空格分隔一致

#### Scenario: 输入法组合期间 Esc 只取消候选

- **GIVEN** 用户使用中文输入法在过滤输入框中输入，组合串尚未上屏
- **WHEN** 用户按 Esc
- **THEN** 本次 Esc 只取消候选，已生效的过滤条件与视图保持不变

#### Scenario: 输入法组合期间回车不触发过滤

- **GIVEN** 用户使用中文输入法在过滤输入框中输入，组合串尚未上屏
- **WHEN** 用户按回车确认候选
- **THEN** 本次回车只确认候选，不发起过滤查询，已生效的过滤条件保持不变

#### Scenario: 无文档时入口不可用

- **GIVEN** 应用尚未打开任何文件
- **WHEN** 用户查看过滤入口
- **THEN** 过滤输入框不可输入，界面其余部分保持可用

### Requirement: 清除过滤与恢复位置

清空全部条件输入并提交 SHALL 清除正文与全部结构化条件、关闭「仅看标记」并恢复全量视图，焦点 SHALL 交回日志区。按 Esc 时，焦点在非空条件输入框 SHALL 只清空该输入并按其余条件重新生效；焦点在该输入为空的条件框或日志区 SHALL 清除全部条件并恢复全量视图。单独关闭「仅看标记」MUST NOT 清除其他条件。恢复后宿主 SHALL 以过滤视图当前可见首行的源文件行号作为锚点，在全量视图中定位到该行；越界时取首行或末行。MUST NOT 跳回文件开头。若清除时过滤视图为空（无命中），SHALL 回到套用本次过滤时的锚点。

#### Scenario: Esc 恢复全量并保持位置

- **GIVEN** 过滤视图当前可见首行来自源文件第 5000 行，焦点在日志区
- **WHEN** 用户按 Esc
- **THEN** 全量视图定位到第 5000 行附近，不跳回文件开头，焦点交回日志区

#### Scenario: 清空输入恢复全量

- **GIVEN** 正文与结构化条件均已设置并生效
- **WHEN** 用户清空全部条件输入并回车
- **THEN** 列表恢复为全部记录，状态栏恢复为装载完成信息

#### Scenario: 仅看标记开启时 Esc 同时取消勾选

- **GIVEN** 「仅看标记」已勾选且全部条件输入为空
- **WHEN** 用户按 Esc
- **THEN** 复选框取消勾选，列表恢复全量视图

#### Scenario: 仅关闭仅看标记不清除其他条件

- **GIVEN** 级别已选中 Error 且「仅看标记」已勾选
- **WHEN** 用户取消勾选「仅看标记」
- **THEN** 级别 Error 条件仍生效，列表继续只显示 Error 级别记录

#### Scenario: 空命中时清除回到套用前锚点

- **GIVEN** 用户在文档行 800 处套用了一个无命中的过滤
- **WHEN** 用户清空过滤
- **THEN** 全量视图回到文档行 800 附近

#### Scenario: 清除后过滤输入为空

- **GIVEN** 过滤已生效
- **WHEN** 用户按 Esc 或清空输入
- **THEN** 过滤输入框内容为空，可直接输入下一个条件

#### Scenario: 清除后全部条件控件为空

- **GIVEN** 正文、级别、PID、TID、Tag 与分钟条件均已设置
- **WHEN** 用户清空全部条件输入并回车
- **THEN** 全部条件控件为空、级别选择为空，可直接输入下一个条件

#### Scenario: 非空条件框 Esc 只清当前框

- **GIVEN** Tag 条件已输入 `Activity` 并生效，PID 条件输入 `100` 并生效
- **WHEN** 焦点在 Tag 输入框时按 Esc
- **THEN** Tag 输入清空，PID 100 条件仍生效，列表按 PID 100 重新筛选

## ADDED Requirements

### Requirement: 结构化条件组合

过滤 SHALL 支持级别、PID、TID、Tag 与分钟五类结构化条件，并与正文条件、「仅看标记」共同组成一份过滤条件。不同维度之间 MUST 全部满足；同一维度内 MUST 任一命中。级别条件为空集合或包含全部七个有效级别时 MUST 视为未启用；PID、TID、Tag 与分钟为空集合时 MUST 视为该项未启用。启用 PID、TID、分钟或 Tag 条件时，不具备对应元数据的记录 MUST 不命中。

#### Scenario: 级别子集只保留所选级别

- **GIVEN** 文档含 Info、Warn 与 Error 各一行
- **WHEN** 用户只勾选 Warn 与 Error
- **THEN** 列表只显示 Warn 与 Error 两行，Info 不命中

#### Scenario: 级别全选等同未启用

- **GIVEN** 文档含全部有效级别各一行，另有一行级别未知
- **WHEN** 用户选中全部七个级别
- **THEN** 结果与未设置级别条件一致，级别未知的行同样命中

#### Scenario: 级别子集不命中未知级别

- **GIVEN** 文档含一行 Error 级别与一行级别未知的记录
- **WHEN** 用户只勾选 Error
- **THEN** 只有 Error 行命中，级别未知的行不命中

#### Scenario: 仅看标记与结构化条件同时满足

- **GIVEN** 一行 Error 级别已标记，另一行 Error 级别未标记
- **WHEN** 用户勾选 Error 并开启「仅看标记」
- **THEN** 只有已标记的 Error 行命中

#### Scenario: PID 多值任一命中

- **GIVEN** 文档含 PID 100 与 PID 200 的行
- **WHEN** 用户在 PID 条件输入 `100 200`
- **THEN** 两个 PID 的行都命中

#### Scenario: 维度之间同时满足

- **GIVEN** 一行级别为 Error、Tag 为 `ActivityManager`，另一行级别为 Error、Tag 为 `WindowManager`
- **WHEN** 用户选择级别 Error 并在 Tag 条件输入 `Activity`
- **THEN** 只有第一行命中

#### Scenario: Tag 子串且忽略大小写

- **GIVEN** 某行 Tag 为 `ActivityManager`
- **WHEN** 用户在 Tag 条件输入 `manager`
- **THEN** 该行命中

#### Scenario: 分钟条件按分钟字段匹配

- **GIVEN** 一行时间戳分钟为 30，另一行分钟为 45
- **WHEN** 用户在分钟条件输入 `30`
- **THEN** 只有分钟为 30 的行命中

#### Scenario: 仅结构化条件也生效

- **GIVEN** 正文条件为空
- **WHEN** 用户只选择级别 Error
- **THEN** 列表只显示 Error 级别记录，并呈现命中数

#### Scenario: 无对应元数据的记录不命中

- **GIVEN** 文档含一行 PID 100 的记录与一行 PID 未知的记录
- **WHEN** 用户以 PID `100` 过滤
- **THEN** 只有 PID 100 的记录命中，PID 未知的记录不命中

### Requirement: 结构化条件控件的布局

结构化条件控件 SHALL 与正文过滤输入位于同一行并位于列标题上方：分钟输入覆盖 Time 列、PID 输入覆盖 PID 列、TID 输入覆盖 TID 列、级别多选入口覆盖 Lv 列、Tag 输入覆盖 Tag 列。过滤行高度 SHALL 保持 24 DIP，不因新增控件增高。每个控件的左端 SHALL 对齐对应列的文本起点，宽度 SHALL 与该列宽一致。窗口宽度变化或拖拽列宽时，各控件 SHALL 同步跟随；窗口窄于内容时 SHALL 从右侧裁剪，MUST NOT 崩溃或改写已保存列宽。未打开文档或过滤查询进行中时，全部条件控件 MUST 不可编辑、不可展开；语言或主题切换后 SHALL 按当前选择与文案重绘。

#### Scenario: 各控件与对应列对齐

- **GIVEN** 已打开一个文件
- **WHEN** 用户查看过滤行与列标题
- **THEN** 分钟、PID、TID、级别与 Tag 控件分别位于 Time、PID、TID、Lv、Tag 列上方，左端与宽度同对应列一致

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

#### Scenario: 查询进行中全部条件控件禁用

- **GIVEN** 一次过滤查询尚未完成
- **WHEN** 用户查看过滤行
- **THEN** 五个文本输入与级别按钮均不可编辑或展开，界面保持进行中反馈

#### Scenario: 语言切换刷新条件文案

- **GIVEN** 过滤行可见且部分条件已设置
- **WHEN** 用户切换界面语言
- **THEN** 各条件占位提示、级别按钮与已设置的输入内容保持可用，文案按新语言刷新

### Requirement: 数值条件校验

PID、TID 与分钟条件 SHALL 接受以 Unicode 空白分隔的十进制整数：仅 ASCII 数字 0–9，不接受正负号、小数与全角数字；前导零 SHALL 按数值处理，重复值 SHALL 去重。取值 MUST 落在有符号 32 位非负整数范围内，分钟额外 MUST 在 0–59 范围内。任一取值非法或超出范围时，宿主 MUST 按过滤失败提示，失败原因 MUST 指明具体字段与规则，并以可感知的视觉状态标记出错输入（如红色边框）；MUST NOT 发起查询，并 MUST 保持原视图与全部输入内容不变。用户修改任一条件输入后，先前的校验错误与字段标记 SHALL 立即消失，直到下次提交再次校验。

#### Scenario: 非数字输入被拒绝

- **GIVEN** 过滤尚未生效
- **WHEN** 用户在 PID 条件输入 `abc` 并按回车
- **THEN** 状态栏显示过滤失败提示，列表保持原视图，PID 输入保留 `abc`

#### Scenario: 分钟超出范围被拒绝

- **GIVEN** 过滤尚未生效
- **WHEN** 用户在分钟条件输入 `60` 并按回车
- **THEN** 状态栏显示过滤失败提示，不发起查询，视图保持不变

#### Scenario: 负数被拒绝

- **GIVEN** 过滤尚未生效
- **WHEN** 用户在 TID 条件输入 `-1` 并按回车
- **THEN** 状态栏显示过滤失败提示，不发起查询，视图保持不变

#### Scenario: 多个合法数值正常生效

- **GIVEN** 文档含分钟为 5 与 15 的记录
- **WHEN** 用户在分钟条件输入 `5 15` 并按回车
- **THEN** 两个分钟值的记录都命中

#### Scenario: 前导零按数值处理

- **GIVEN** 文档含 PID 100 的记录
- **WHEN** 用户在 PID 条件输入 `0100` 并按回车
- **THEN** 该记录命中

#### Scenario: 超出整数范围被拒绝

- **GIVEN** 过滤尚未生效
- **WHEN** 用户在 TID 条件输入 `2147483648` 并按回车
- **THEN** 状态栏显示过滤失败提示，不发起查询，视图保持不变

#### Scenario: 全角数字被拒绝

- **GIVEN** 过滤尚未生效
- **WHEN** 用户在分钟条件输入 `３０` 并按回车
- **THEN** 状态栏显示过滤失败提示，不发起查询，视图保持不变

#### Scenario: 非法数值存在时切换级别

- **GIVEN** 用户在 PID 条件输入 `abc` 且尚未回车
- **WHEN** 用户勾选级别 Error
- **THEN** 级别选择保留，状态栏显示指明 PID 字段的过滤失败提示，不发起查询，原视图保持不变；修正 PID 后再次切换或回车才生效

#### Scenario: 错误提示指明字段

- **GIVEN** 用户在分钟条件输入 `60` 并按回车
- **WHEN** 宿主呈现校验失败
- **THEN** 状态栏提示指明分钟字段与 0–59 规则，而不是笼统的格式错误

#### Scenario: 修改输入后错误立即消失

- **GIVEN** 状态栏正在显示 PID 输入非法导致的过滤失败，PID 输入框带红色边框
- **WHEN** 用户修改 PID 输入内容
- **THEN** 错误提示与红色边框立即消失，列表保持原视图，直到用户再次提交

#### Scenario: 窗口失焦收起面板时应用选择

- **GIVEN** 级别多选面板已展开并新勾选了 Error
- **WHEN** 用户切换到其他应用导致窗口失去焦点、面板收起
- **THEN** Error 级别选择生效，列表按新条件更新

### Requirement: 级别多选的交互

级别多选入口 SHALL 位于 Lv 列，按钮固定显示 `Lv` 并呈现当前选择状态；点击 SHALL 展开包含七个有效级别的多选面板，每项 SHALL 显示级别字母与英文全称（如 `V Verbose`、`W Warn`），全称 MUST NOT 随界面语言变化；再次点击入口或点击面板外部 SHALL 收起，勾选或取消 MUST NOT 收起面板。勾选或取消只更新面板内的选择状态，MUST NOT 立即发起查询；面板关闭时 SHALL 按最终选择生效。再次点击入口或点击面板外部关闭 SHALL 应用本次选择；按 Esc 关闭 SHALL 放弃本次选择并保持已生效条件；因窗口失去焦点而收起 SHALL 视同点击外部，应用本次选择。入口 MUST 可通过 Tab 获得焦点，Enter 或 Space SHALL 展开面板；面板内方向键 SHALL 移动焦点，Space SHALL 切换勾选，Esc SHALL 收起。过滤查询进行中时入口 MUST NOT 响应切换，MUST NOT 展开；未打开文档时 MUST NOT 展开。

#### Scenario: 展开并选择级别

- **GIVEN** 已打开一个文件且未设置级别条件
- **WHEN** 用户点击 Lv 列的多选入口并依次勾选 `W` 与 `E`
- **THEN** 面板保持打开，列表保持原视图；面板收起后列表只显示 Warn 与 Error 级别记录，入口呈现已选状态

#### Scenario: 点击外部收起并应用选择

- **GIVEN** 级别多选面板已展开且已选定若干级别
- **WHEN** 用户点击面板外部区域
- **THEN** 面板收起，所选级别生效并更新列表

#### Scenario: 面板打开时 Esc 放弃本次选择

- **GIVEN** 级别多选面板已展开，用户新勾选了 Error，当前已生效条件为 Warn
- **WHEN** 用户按 Esc
- **THEN** 面板收起，Error 勾选被放弃，已生效的 Warn 条件与视图保持不变；再次按 Esc 才清除过滤

#### Scenario: 面板每项显示字母与全称

- **GIVEN** 级别多选面板已展开
- **WHEN** 用户查看面板选项
- **THEN** 每个有效级别同时显示级别字母与英文全称，如 `V Verbose`、`W Warn`

#### Scenario: 键盘展开并勾选级别

- **GIVEN** 级别多选入口已通过 Tab 获得焦点
- **WHEN** 用户按 Space 展开面板，用方向键移动到 `E Error` 并按 Space
- **THEN** Error 被选中，面板保持打开；按 Esc 收起时放弃，点击面板外部收起时生效

#### Scenario: 取消全部级别恢复未启用

- **GIVEN** 级别条件已选中 Warn 与 Error
- **WHEN** 用户取消这两个级别
- **THEN** 级别条件视为未启用，列表结果不再受级别限制

#### Scenario: 查询进行中不响应切换

- **GIVEN** 一次过滤查询尚未完成
- **WHEN** 用户点击级别多选入口
- **THEN** 入口不改变选择，不发起新的查询，界面保持进行中反馈
