# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施本 change：分支名 `wt/next-export-result-set`，路径以 `git worktree list` 定位；确认主工作树干净、`Next.Tests` 基线可跑。

## 2. Interop 绑定

- [x] 2.1 在 `LogcoreLibrary.cs` 以可选方式解析 `logcore_query_export_with_options`，暴露 `SupportsExportFormats`；缺失时不影响旧导出。
- [x] 2.2 增加导出选项模型与 `LogcoreQuery.ExportWithOptions(path, overwrite, format, columns, gzip)`，返回 `LogcoreExportJob`；请求 JSON 字段与 core 契约一致。
- [x] 2.3 新增绑定层单测：默认文本、CSV/JSON 选项、列选择、gzip、旧符号缺失时的能力标记。

## 3. 结果集导出服务

- [x] 3.1 新增结果集导出服务：有过滤复用当前查询，无过滤开空条件查询；受理后释放临时查询，终态释放作业。
- [x] 3.2 接线 `LogcoreExportJob` 事件轮询：进度到状态栏、警示汇总、完成/取消/失败终态与取消按钮；验证取消不留产物、失败保留原目标。
- [x] 3.3 默认文件名与扩展名规则：源文件名 + `_result` / `_filtered` + 格式扩展名，gzip 追加 `.gz`；相同目标覆盖沿用保存对话框确认。

## 4. 选项界面与门控

- [x] 4.1 新增导出选项对话框：格式下拉、gzip 勾选、结构化格式下的列多选（来源为当前描述符，默认全选）；`Text` 下禁用列选择。
- [x] 4.2 在菜单加入「导出当前结果集」，接入既有保存对话框；取消任一对话框不产生文件。
- [x] 4.3 扩展导出门控：未打开/装载/采集/导出中三入口均置灰；导出中禁用打开、过滤输入与「仅看标记」；终态恢复。
- [x] 4.4 旧引擎只呈现 `Text` 且隐藏 gzip 与列选择；文本导出仍完成。
- [x] 4.5 补齐中英文文案并向 `Loc` 资源登记，语言切换后对话框与门控文案即时刷新。

## 5. 验证与文档

- [x] 5.1 新增/更新 `Next.Tests`：结果集范围、快照、选项透传、格式/列/gzip、门控、取消/失败、旧引擎降级；记录通过数。
- [x] 5.2 在 wt 内运行全量测试，确认无新增失败；按实际用例数更新 `docs/TESTING.md`。
- [x] 5.3 核查 README 与界面导出说明的入口数量/选项描述与实现一致。

## 6. 合入

- [x] 6.1 将 `wt/next-export-result-set` 合入目标分支 `master`（`git merge`），确认合入后全量测试仍全绿；归档前本任务须勾选关闭。

## Workflow follow-up

- 验收通过后按仓库流程归档本 change，并同批归档关联探索笔记。
- 归档前确认 tasks 全部关闭、wt 已合入 `master`，再清除对应 worktree。
