# Tasks：next-filter-boundary-align

> §2.1 bug 修复随附 spec delta：实现走最短流程（修复 → 测试 → 用户验收），本 change 只承载行为改动留档。

- [x] 1.1 `FilterRowLayout.PlaceFor` 去内边距参数（左端 = 列起点），`MainWindow.LayoutFilterRow` 正文框左端改列起点、宽度改用 `ColumnLayout.MessageWidth`；删除失去调用方的 `ComputeInputWidth`
- [x] 1.2 测试同步：`FilterRowColumnSetTests` 左端断言改列起点；删除 `FilterRowLayoutTests`（ComputeInputWidth 专属）；Next.Tests 全量无新增失败
- [ ] 1.3 用户验收（重建宿主目测过滤框边缘与列分隔线上下连续）；验收后归档并合并主规范
