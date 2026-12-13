# Tasks: next-dlt-timestamp-header-level-entry

## 0. 实施环境

- [x] 0.1 apply 在主工作树实施（用户当轮授权豁免 worktree，沿用 dlt-columns-redefine 先例）：不建 `wt/next-dlt-timestamp-header-level-entry`，直接在仓库根改；随之取消「wt 合入目标分支」任务（替代口径见 5.1）

## 1. 时间戳表头补齐

- [x] 1.1 `logcat-next/Next.App/Views/MainWindow.axaml` 增加时间戳表头元素，`MainWindow.axaml.cs` 的表头登记表补 `timestamp` 映射；验证：装载 DLT 文件后表头按列池顺序出现「时间、时间戳、ECU、类型、子类型、APID、CTID、Payload」，切换中英文后该表头文案随动，拖动相邻列宽时位置跟随
- [x] 1.2 新增回归：断言列池中每个数据列（序号列除外）在 XAML 里都有对应表头元素，缺项即失败。用例：`DltColumnHeaderCoverageTests`（读 `MainWindow.axaml` 与 `MainWindow.axaml.cs` 文本断言，覆盖 `timestamp`；正文列由独立正文表头承载，不在这张登记表内）
- [x] 1.3 表头文案走既有列声明文案键的路径不变；验证：`DltColumnRenderTests` 既有的双语列文案断言仍全过，不新增第二套取文案逻辑

## 2. 级别多选入口退场

- [x] 2.1 `MainWindow.axaml.cs` 的级别入口定位改为「级别列存在 → 放在该列上方；不存在 → 不呈现」，删掉落点枚举、行首区预留宽度里的级别项与相关常量；隐藏时不再给该控件设置坐标，若级别面板处于展开状态按 Esc 口径放弃并收起（避免面板挂在隐藏控件上又借「关闭即应用」提交待生效选择）；验证：DLT 缺省列下过滤行行首区只剩标记勾选框与其计数、以及高级条件入口，计数 `[N]` 完整呈现不被截断（宽度计算由既有 `FilterRowInputWidthTests` 覆盖，截断与否留作实机验收项）
- [x] 2.2 `Services/ColumnMenuModel.cs` 删除级别入口落点判定类型；验证：`DltColumnMenuTests` 的落点用例改写为「级别列存在/不存在」两种布局的入口可见性断言，全过
- [x] 2.3 同批改写相关注释（入口落点、级别恒在说明）与用例注释。用例：`ColumnVisibilityAndFilterTests` 的入口落点用例改写后全过

## 3. 级别维度随列隐藏剔除

- [x] 3.1 `Services/FilterConditions.cs` 的隐藏维度剔除纳入级别掩码；验证用例：`FilterDimensionAvailabilityTests` 新增「级别列隐藏时级别掩码被清空，其余维度不受影响」
- [x] 3.2 `ViewModels/MainViewModel.cs` 在隐藏级别列时复位级别选择状态（未启用，复位落在列显隐落定之后、重查之前）；该复位位于 `ColumnVisibilitySupported` 保护内的 DLT 路径，无文档时无法构造 VM 用例（实测空 VM 走早退分支），改由实机验收「重新勾选级别列后面板无残留勾选」覆盖
- [x] 3.3 复核 `Services/FilterController.cs` 中「全选级别恢复」分支：它读的是复位前的 VM 掩码，级别被剔除后掩码已为 0，`keepAllLevels` 不再命中，不会把全选态写回；`FilterController` 相关既有用例全过

## 4. 测试与文档收口

- [x] 4.1 跑 `Next.Tests` 全量（Release，`TMP/TEMP` 指到仓库内 `.tmp-test/tmp` 规避沙箱写 `%TEMP%` 被拒）：956 通过 / 0 失败 / 0 跳过；本地化断言随 `DltColumnRenderTests` 等双语用例一并覆盖
- [x] 4.2 `docs/TESTING.md` 更新用例数（953 → 956，两处：概览表与 Next.Tests 基线）与沙箱 TMP 口径
- [x] 4.3 描述面核查：本 change 无 MCP 工具描述与 README 变化；受影响注释（入口落点、级别恒在）已按新规范改写，无残留旧口径

## 5. 合入

- [x] 5.1 主工作树实施、无独立分支：已在 `main` 工作区跑 `Next.Tests` 全量确认无新增失败；本 change 未触碰 Rust 与 MCP 两个作业面的源码与断言

## Workflow follow-up

- 验收通过后按用户明确指示归档该 change（本 change 无 worktree 需清除）。
- 归档同批把探索笔记 `openspec/notes/2026-12-13-NEXT-DLT-HEADER-LEVEL-ENTRY.md` 移入 `openspec/notes/archive/`（加归档日期前缀）。
- 实机验收项（自动化覆盖不到）：① DLT 缺省视图下「时间戳」表头出现且中英文正确；② 行首区标记计数 `[N]` 完整不被截断；③ 重新勾选级别列后级别面板无残留勾选。
