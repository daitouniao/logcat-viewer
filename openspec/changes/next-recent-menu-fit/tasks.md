# Tasks

## 1. worktree 与基线

- [x] 1.1 实施位置：用户当轮明确指示不使用 worktree，故直接在主工作树实施本 change（覆盖默认 worktree 约定）；目标分支 `master`；验证：`git status` 中本 change 改动仅限主工作树，未创建 wt 分支
- [x] 1.2 核对测试基线：`docs/TESTING.md` §0 当前 next 基线为 **965**（2026-12-17，Release）；跑 `Next.Tests`（Release）确认与基线一致并作为「无新增失败」对照；验证：实测总计 965（956 过 + 9 条 §3.7 已知沙箱伪失败），与基线对齐

## 2. 展示规则纯函数与单测

- [x] 2.1 省略预算从字符数改为显示宽度单位：新增可注入的显示宽度计量（窄字符 1、中文/全角等宽字符 2）与预算入参，`Build` 与 `ElideMiddle` 按预算判定是否省略；验证：`RecentFilesMenuTests` 新增用例 `ElidesByDisplayWidthNotCharCount`、`WideCharsCountMoreThanAscii`、`ExactBudgetKeepsFullPath`、`ZeroAndTinyBudget` 全通过
- [x] 2.2 中部省略改为尾部优先：按「完整文件名（含扩展名）> 末级目录 > 头部盘符/共享根」分配预算，中段以单个 `…` 连接，预算不足以容纳完整文件名时保留文件名末段与扩展名；验证：`RecentFilesMenuTests` 新增用例 `PreservesTrailingFileName`、`KeepsFileNameAndParentDirectory`、`DistinguishesDeepPathsWithSamePrefix`、`FallsBackToFileNameTailAndExtensionWhenBudgetTiny` 全通过
- [x] 2.3 修订旧定长口径的单测断言：移除 `MaxDisplayLength = 120` 的硬编码预期，按新的宽度预算口径重写 `ElidesOnlyBeyondLimit` 与 `LongerDisplayLimit`；验证：`RecentFilesMenuTests` 全绿，无 80 / 120 字符上限断言残留

## 3. 主窗菜单接线与显示兜底

- [x] 3.1 宽度与预算同源推导：把「主窗剩余宽度 → 屏幕边距上限钳制 → 显示宽度预算与 `MaxWidth`」抽成可测纯函数（预算随可用宽度单调、带保守下限、不越出屏幕边距），按真实界面校准默认预算；验证：`RecentFilesMenuTests` 新增用例 `BudgetMonotonicWithAvailableWidth`、`BudgetHasConservativeFloor`、`WidthClampedByScreenMargin`、`BudgetAndMaxWidthShareSource` 全通过；界面实测校准并入 3.2 手工验收
- [x] 3.2 菜单接线与显示兜底：适度放宽子菜单宽度，`SubmenuOpened` 时按当前可用宽度重算预算与 `MaxWidth` 后重建条目；`Header` 加显式 `MaxWidth` 与 `TextTrimming=CharacterEllipsis`，`ToolTip.SetTip` 保持完整路径；验证：用户确认验收通过（含本机手工展开「最近打开」核对英文长路径、含中文目录、同前缀深层路径、缩放后展开与英文语言复查）
- [x] 3.3 对外描述面核查：检查 README、界面文案与测试断言中是否出现「80 / 120 字符」等与最近打开展示上限相关的口径；`docs/archive/design/2026-10-21-RECENT-FILES-DESIGN.md` 属归档设计文档，按 `openspec/config.yaml` 不维护、不更新，明确排除；验证：仅归档设计文档残留「80 字符」，非归档面无残留

## 4. 集成验证与合入

- [x] 4.1 全量测试与基线同步：跑 `Next.Tests`（Release），相对 965 基线无新增失败，并按新增用例数同步 `docs/TESTING.md` §0 当前基线表；验证：实测 977（968 过 + 9 条 §3.7 已知沙箱伪失败，无新增失败），基线表已更新为 977
- [x] 4.2 提交与分支收口：按用户当轮指示不使用 worktree，无 wt 合入动作，变更留在 `master` 主工作树并获授权提交；验证：`git log` 可见本 change 提交

## Workflow follow-up

- 用户已确认验收通过并指示归档：同批归档 `openspec/notes/2026-12-18-NOTE-RECENT-MENU-ELISION.md`；本 change 未建 worktree，无 worktree 需清除。
