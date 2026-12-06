# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施本 change：分支名 `wt/mcp-export-formats`，路径以 `git worktree list` 定位；确认主工作树干净、MCP 基线测试可跑。

## 2. 引擎绑定与能力守卫

- [x] 2.1 在 `mcp/src/logcore/binding.ts` 增加 `logcore_query_export_with_options` 绑定与作业句柄路径，保留旧 `queryExport`；验证绑定层单测通过。
- [x] 2.2 在 `engine-worker.ts` / `engine.ts` 增加新导出操作分发，请求 JSON 透传 `path` / `overwrite` / `format` / `columns` / `gzip`；验证默认参数与显式参数两条路径均能完成。
- [x] 2.3 经 `abiInfo` 读取 `exportFormats` 能力：有能力 / 明确无能力 / 能力未知三态；非默认选项在无能力或未知时返回 `TOOL_ENGINE_UNAVAILABLE`，默认文本路径不受影响；验证三类单测。

## 3. 导出编排与工具面

- [x] 3.1 扩展 `docs/manager.ts` 的导出选项与入口选择：无选项走旧入口，有选项走新入口；成功结果回显 `format` 与 `gzip`；验证用例 `export_default_text_unchanged`、`export_csv_columns_gzip`、`export_jsonl` 通过。
- [x] 3.2 扩展 `tools/export.ts` 的 schema 与描述：`format` 枚举、`columns` 数组（描述写明取值即 `list` 元信息返回的声明列标识）、`gzip` 缺省 false；写明 `Text` 不接受列选择、非默认选项需要 `exportFormats` 能力；同步描述断言。
- [x] 3.3 映射引擎参数错误：非法格式、未知/重复/空列、`Text` 携带列选择统一为 `TOOL_FAILED` 并保留字段；验证错误用例并确认不产生作业与文件。

## 4. 验证与文档

- [x] 4.1 运行 MCP 全量测试，记录通过数；受影响用例全过且无新增失败。
- [x] 4.2 按实际用例数更新 `docs/TESTING.md` 计数；核查 `export` 工具描述与 README 中导出说明无漂移。

## 5. 部署与冒烟

- [x] 5.1 从 wt 构建 `dist/`，先备份部署目标原 `dist/` 为 `dist.bak-YYYYMMDD`（同名时追加时间后缀），再同步；本次 core 无改动，不替换 `vendor/logcore.dll`。
- [x] 5.2 冒烟验证：`export` schema 含 `format` / `columns` / `gzip`；默认导出仍为文本；CSV + gzip 导出解压后内容正确；能力不足时非默认选项返回 `TOOL_ENGINE_UNAVAILABLE`。

## 6. 合入

- [x] 6.1 将 `wt/mcp-export-formats` 合入目标分支 `master`（`git merge`），确认合入后全量测试仍全绿；归档前本任务须勾选关闭。

## Workflow follow-up

- 验收通过后按仓库流程归档本 change，并同批归档关联探索笔记。
- 归档前确认 tasks 全部关闭、wt 已合入 `master`，再清除对应 worktree。
