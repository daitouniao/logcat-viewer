# Tasks

- [x] 0.1 建立独立 git worktree：分支 `wt/next-export-rows`，worktree 标识以 `git worktree list` 输出为准（存放遵循仓库同级 wt 目录约定）；本条仅登记标识，建 wt 的 git 写操作需当轮授权——已建 `logcat-wt/next-export-rows`，基于 master ff42435

## 1. 导出服务脚手架（写盘 / 终态 / 探针）

- [x] 1.1 导出服务核心：输入为升序行区间集合 + 逐段取数委托 + 目标路径；流式写出（逐条原文 UTF-8 + 换行符），同目录临时文件 + 原子替换；定义终态结果类型（完成含行数 / 取消 / 失败含原因）；取数源与文件系统探针接口化（沿用剪贴板探针模式）。验证：新增导出服务测试——多段区间按行序写出、内容与取数原文逐字节一致、续行内部换行原样保留、无页头列名 BOM（RowSetExportContentTests 4 例通过）
- [x] 1.2 失败与取消口径：任一段取数失败即整体失败（宁缺勿假）；取消在写出检查点生效；失败 / 取消后目标不出现部分内容（原本不存在则无目标文件，已存在且覆盖则保留原内容），临时文件被清理；「替换完成后到达的取消不回退产物」（完成判据 = 目标完成替换）。验证：单测覆盖取消中途 / 失败中途 / 替换后取消三路径（RowSetExportOutcomeTests 5 例通过）
- [x] 1.3 进度上报：已写行数 / 总行数回调，节流策略可注入；空区间集合产出零字节文件（防御口径，UI 门控正常不会触达）。验证：单测进度回调次数受节流约束、终值等于总行数（RowExportProgressTests 3 例通过）

## 2. 两种范围取数源接入

- [x] 2.1 标记行取数源：以 markedOnly 顶层条件开启导出专属查询，从结果集起点顺序翻页适配导出服务委托；查询开启即固化快照。验证：假查询源单测——顺序取页拼接与逐行原文一致、页边界（跨页区间）不断行；探针验证装载渐进期间开启导出查询可用（若 core 拒绝，按 design 风险条目回报用户回退「装载中置灰」）——**取数源完成（MarkedRowExportSourceTests 4 例）；「装载中开查询」项以规范为证：logcore/query「未装载时拒绝」明确返回非法状态，探针不再需要，回退决策已上报用户（见 3.1）**
- [x] 2.2 选择行取数源：触发时刻取选择区间快照，逐区间经视图取行适配导出服务委托；任一行取不到即整体失败。验证：单测——导出期间改动选择不影响本次内容（快照语义）、取数失败上报失败终态（ViewRowExportSourceTests 2 例；区间快照由 ViewModel 于触发时刻固定后传入，快照语义单测随 3.1 状态机覆盖）

## 3. UI 接入（门控 / 菜单 / 对话框 / 状态反馈）

- [x] 3.1 ViewModel 导出状态机：ExportActive 状态（发起 → 终态复位）、门控属性 CanExportMarked（有标记 && 非采集 && 非装载中 && 非导出中）、CanExportSelection（有选中 && 非采集 && 非装载中 && 非导出中）、导出中 OpenEnabled 置灰且过滤输入与「仅看标记」开关置灰（装载中两入口置灰——回退决策，core 查询规范拒绝装载中开查询）；状态栏进度文案（导出中 x/y）与终态反馈（完成含行数与路径 / 已取消 / 失败）。验证：门控矩阵单测（标记数 × 采集态 × 装载态 × 导出态组合）——MainViewModelExportGateTests + ExportFlowTests 12 例通过；全量 Next.Tests 381/381 无回归（wt 内补建 logcore 原生库后）
- [x] 3.2 菜单与保存对话框：文件菜单加「导出标记行…」「导出选择行…」，绑定门控属性与命令；Avalonia 保存选择器——默认文件名 {源文件名}_marked / _selected、.log/.txt 类型过滤、用户确认覆盖后直接覆盖写、取消对话框静默返回。验证：界面构建通过 + 本地化键 zh/en 双语断言（运行时切换即时生效）——LocalizationTests.ExportKeysExistInBothLanguages 通过，构建 0 警告 0 错误
- [x] 3.3 取消交互：导出中状态栏提供取消手段，取消后终态反馈并恢复门控入口。验证：单测取消路径经 ViewModel 状态机复位（MainViewModelExportGateTests.CancelDuringRun）；界面构建通过（状态栏取消按钮 IsVisible 绑 ExportActive）

## 4. 收尾验证

- [x] 4.1 全量测试：完整解决方案构建 0 警告 0 错误；Next.Tests 与主仓测试全过无新增失败；docs/TESTING.md 用例数联动更新。验证：构建与测试命令输出——logcat-next.slnx 0 警告 0 错误；Next.Tests 382/382；主仓 logcat.Tests 932/932 无新增失败；TESTING.md 已加 2026-12-04 next-export-rows 条目
- [x] 4.2 `openspec validate next-export-rows --strict` 通过
- [x] 4.3 手工验收：两种导出内容核对（含多段选择、过滤态标记行）、覆盖确认、取消无残留、失败路径、双语切换、导出中浏览不受阻、装载中导出入口置灰核对——**2026-12-04 用户确认通过**
- [x] 4.4 wt 合入目标分支：`git merge wt/next-export-rows` 合入 `master`（归档前置条件，归档前勾选关闭）——e49639d 合入
