# Proposal：next-filter-boundary-align

## 背景与问题

用户实测报告：过滤行各条件输入框与列「没对齐」。逐像素测量确认——过滤框左端按 spec 现行口径对齐「列文本起点」（列起点 + 8 内边距），而列头行的可见分隔线（log-view-rendering design D5）画在**列边界**上。两者横向错开约 8px：每个输入框左缘缩进本列、右缘越过列分隔线压进相邻列，视觉上与网格线断裂。

「文本起点对齐」的口径先于列分隔线特性存在；分隔线上线后该口径的视觉代价显形。实现与 spec 一致，属 spec 口径需随 UI 演进修订。

## 行为改动

- 结构化条件控件（分钟/PID/TID/级别/Tag 及 DLT 八维）左端由「对齐列文本起点」改为「对齐列列起点（列边界，与列头分隔线上下连续）」，宽度仍为该列宽。
- 正文过滤输入框左端同改「对齐 Message 列列起点」，宽度由「Message 列宽减正文左内边距」改为「与 Message 列宽一致」（右端仍到窗口右缘）。
- 输入框内部文字（边框 1 + 内边距 6）落点距列文本起点约 1px，与列头/数据文字的视觉对齐不劣于现状。
- 「仅看标记」复选框位置不变（过滤行左端，行号列上方）。

## 影响面

- 实现：`FilterRowLayout.PlaceFor` 去内边距参数；`MainWindow.LayoutFilterRow` 正文框改用 `ColumnLayout.MessageWidth`；`ComputeInputWidth` 随之失去生产调用方，删除并移除对应测试文件。
- 测试：`FilterRowColumnSetTests` 左端断言改列起点。
- spec：message-filter 两个 requirement 的对齐措辞（本 change specs delta）。
- 不涉及引擎、MCP、列布局本身与拖拽行为。
