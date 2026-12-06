# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施本 change：分支名 `wt/mcp-core-alignment`，路径以 `git worktree list` 定位；确认主工作树干净、MCP 基线测试可跑。

## 2. 时间区间条件

- [x] 2.1 抽出共享条件判空模块，`search` / `rows` / `summarize` 共用；新增 `timeRange` 至少一端非空即有效、两端为空仍按空条件拒绝的判定。
- [x] 2.2 更新 `search` / `rows` / `summarize` / `export` 的过滤 schema 描述：补充 `timeRange` 端点格式 `MM-DD HH:MM:SS`、闭区间与至少一端口径，并明确 `crashKinds` 0–3。
- [x] 2.3 新增用例：仅时间区间计数/分页/聚合放行、时间区间与列条件相交、非法端点/倒序映射 `TOOL_FAILED`、空对象仍拒绝。

## 3. 显式编码扩展

- [x] 3.1 `list` 的 `encoding` 枚举与类型扩展为 `Utf8` / `Gbk` / `Utf16Le` / `Utf16Be`，透传 `options.encoding`。
- [x] 3.2 保持 `encodingOverrideCapability` 三态守卫：有能力放行，明确无能力或未知返回 `TOOL_ENGINE_UNAVAILABLE`。
- [x] 3.3 新增用例：UTF-16LE/BE 显式打开返回对应编码；能力缺失/未知拒绝；`Utf8` / `Gbk` 回归。

## 4. 源描述元信息

- [x] 4.1 扩展 `ResidentDoc` / `DocMeta` 保存 `format` / `columns` / `loadMode` / `sourcePath`，取自打开时的描述符；缺失按空字符串、空数组或 `null` 回退。
- [x] 4.2 扩展 `listOutputSchema` 与 `toDocEntry` 输出四个字段；更新 `list` 描述说明编码四值、列结构与源路径用途。
- [x] 4.3 新增用例：logcat 六列、DLT 十一列、`loadMode` 为 `OneShot` / `Progressive`、`sourcePath`、字段缺失回退。

## 5. 验证与文档

- [x] 5.1 运行 MCP 全量测试，记录通过数；受影响用例全过且无新增失败。
- [x] 5.2 按实际用例数更新 `docs/TESTING.md` 计数；核查 README / 工具描述中编码取值与过滤维度表述无漂移。

## 6. 部署与冒烟

- [x] 6.1 从 wt 构建 `dist/`，先备份部署目标原 `dist/` 为 `dist.bak-YYYYMMDD`（同名时追加时间后缀），再同步；本次 core 无改动，不替换 `vendor/logcore.dll`。
- [x] 6.2 冒烟验证：`list` 接受 `Utf16Le` 并返回对应编码与十一列/DLT 元信息；仅时间区间 `search` 不被判为空条件；工具描述含 `timeRange` 与四编码值。

## 7. 合入

- [x] 7.1 将 `wt/mcp-core-alignment` 合入目标分支 `master`（`git merge`），确认合入后全量测试仍全绿；归档前本任务须勾选关闭。

## Workflow follow-up

- 验收通过后按仓库流程归档本 change，并同批归档关联探索笔记。
- 归档前确认 tasks 全部关闭、wt 已合入 `master`，再清除对应 worktree。
