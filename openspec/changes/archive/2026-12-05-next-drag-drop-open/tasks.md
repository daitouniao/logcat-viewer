# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施：分支名 `wt/next-drag-drop-open`，路径以 `git worktree list` 定位（本 tasks 只记标识，禁写本机绝对路径）；确认 worktree 内 `logcat-next.slnx` 可构建即完成。

## 2. 拖放路径判定纯逻辑

- [x] 2.1 新增 `Next.App/Services/FileDropResolver.cs`：接收候选本地路径字符串集合，跳过空白、无本地路径与目录，返回首个可用文件路径，无可用项返回空；依据 design D3。验证：新增 `Next.Tests/FileDropResolverTests.cs`，至少覆盖单文件路径、多文件取首个、首个无路径取次个、目录跳过、空集合、空白路径六个用例，全部通过。
- [x] 2.2 跑一次 `Next.Tests` 中 `FileDropResolverTests` 全量，确认相对基线无新增失败并记录通过条数。

## 3. 主窗口拖放接线与门控

- [x] 3.1 在 `MainWindow` 构造器接 `DragEnter` / `DragOver` / `Drop`：设 `AllowDrop`，用 `AddHandler(..., handledEventsToo: true)` 保证子控件上也能触发；`DragEnter` / `DragOver` 仅按文件数据给 Copy 光标；依据 design D1/D2（采集/导出态下光标仍为 Copy、松手被门控拒绝，为 design 已定取舍，不另查 `OpenEnabled`）。验证：构建通过；真实窗口拖放场景（日志区、工具栏、菜单三区域拖入）并入 4.1 用户冒烟。
- [x] 3.2 实现 `Drop` 处理：从 `DataTransfer` 取文件条目并逐个读取本地路径，交 `FileDropResolver` 得首个路径；无可用路径时静默返回并置 `e.Handled = true`；依据 design D3 与 spec「拖入内容的接受范围 / 多文件拖入的取舍」。验证：`FileDropResolverTests` 判定分支全绿；文本拖入、远程/虚拟文件条目、目录、多文件等真实窗口场景并入 4.1 用户冒烟。
- [x] 3.3 在调装载前按 `OpenEnabled` 门控：不可用则调 `ShowOpenDisabledWhileCapturing()` 并结束，可用才 `LoadFileAsync(path)`；依据 design D4/D5。验证：构建通过且既有 VM 门控测试（`CaptureAvailabilityTests` 等）全绿；采集态与导出态真实拖入场景并入 4.1 用户冒烟。
- [x] 3.4 跑 `Next.Tests` 全量（含 en-US 口径），确认相对基线无新增失败并记录通过条数；确认 `LocalizationTests` 键集合一致性未受影响（本 change 不新增文案键）。

## 4. 集成验收与合入

- [x] 4.1 用户 UI 冒烟（汇总 3.1~3.3 的全部手工场景，由用户在真实窗口验收，AI 不自行判定通过）：
  - ① 从日志区、工具栏、菜单区域各拖入一次本地文件，光标均为 Copy 且都能触发 Drop；
  - ② 对同一日志文件分别用拖放与菜单打开，比对行数、状态提示与最近文件记录一致；
  - ③ 拖入文本、目录、远程/虚拟文件条目均不报错且当前视图不变；一次拖入多文件只打开第一个且无提示；
  - ④ 采集态与导出态各拖入一次文件，作业不中断且状态栏出现既有打开不可用提示；非门控态拖入后走既有装载与最近文件记录。
- [x] 4.2 将 `wt/next-drag-drop-open` 合入目标分支 `master`，确认合入后主分支可构建且 `Next.Tests` 无新增失败；归档前本项须勾选关闭。

## Workflow follow-up

- 验收通过后按用户指示归档本 change（归档时如存在本 change 关联的探索笔记则同批归档，并清除 worktree；当前 `openspec/notes/` 下无本 change 独立笔记）。
