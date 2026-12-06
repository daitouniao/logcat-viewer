# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施本 change：分支名 `wt/logcore-crash-context`，路径以 `git worktree list` 定位；确认主工作树干净、基线测试可跑。

## 2. core 上下文窗口原语

- [x] 2.1 在分页模块实现窗口区间计算与一次读取：边界收缩、负参数与单侧超限拒绝、总行数超上限拒绝、锚点越界与空文档返回空窗口；验证单测 `context_window_clips_head_and_tail`、`context_window_anchor_beyond_rows_empty`、`context_window_empty_document`、`context_window_negative_args_rejected_with_field`、`context_window_overflow_rejected` 全过。
- [x] 2.2 窗口行复用既有页行装配与文本批量读，保证与分页读取同行逐字节一致（含崩溃摘要、标记状态、GBK 归一）；验证单测 `context_window_rows_match_page_rows`、`context_window_crash_fields_match_page` 全过。
- [x] 2.3 在源句柄上增加窗口读取入口并复用分页状态门禁与错误口径：仅 `Loaded` 可读，采集三态（运行中、排空中、已停止）按非法状态拒绝；未装载、已关闭、作废、源文件读取失败均沿用既有错误且不返回部分窗口；验证单测 `context_window_not_loaded_rejected`、`context_window_capture_states_rejected`、`context_window_read_failure_no_partial` 全过。

## 3. C ABI 与能力标识

- [x] 3.1 新增 `logcore_context` 导出，返回既有页布局缓冲并沿用 `logcore_free_page` 释放；验证 cabi 用例 `logcore_context_returns_page_layout` 通过。
- [x] 3.2 ABI 能力集增加 `contextWindow`，保持 ABI 兼容版本不变；同步更新精确集合断言 `abi_info_capabilities_match_expected` 的期望列表（按合并后能力集合，含并行 change 的 `exportFormats`）；验证单测 `abi_info_reports_context_window_capability` 通过。

## 4. MCP 接入与兜底

- [x] 4.1 在引擎绑定层把上下文窗口导出作为可选符号绑定并暴露能力查询；新增 `engine-worker.ts` 的 op 路由与能力查询分支（`engine.ts` 经既有 `call` 通道分发），同步更新测试 fake；验证单测覆盖能力 `supported` / `unsupported` / `unknown`（含符号缺失）三种分支。
- [x] 4.2 `manager.window` 在 `contextWindow` 能力为 `supported` 时改为一次原语调用，`unsupported` / `unknown`（含符号缺失）保留现有分批拼接；验证 MCP 用例 `context_uses_primitive_when_available`、`context_falls_back_to_paged_window_without_symbol` 通过。
- [x] 4.3 回归 `context` 工具对外行为：入参、出参、默认值、单侧上限、错误码与窗口起止值不变；验证 `context` 既有 e2e 用例全过，并新增 `context_primitive_matches_paged_result` 对拍两条路径。

## 5. 验证与文档

- [x] 5.1 运行 Rust core 与 cabi 全量测试，记录通过数与已知跳过；受影响类全过且无新增失败（core 873 passed + 1 既有环境失败 + 2 ignored；cabi 60 passed）。
- [x] 5.2 运行 MCP 全量测试，记录通过数；`context` 相关用例全过且无新增失败。
- [x] 5.3 按实际用例数更新 `docs/TESTING.md` 计数；核查 `context` 工具描述与 README 不因本次改动产生漂移（本次预期不变）。

## 6. 部署与冒烟

- [x] 6.1 从 wt 构建 MCP `dist/` 与 Rust 引擎产物（注明 `logcore.dll` 来源 profile）；备份部署目标现有 `dist/`（`dist.bak-YYYYMMDD`，同名追加时间后缀）后同步，并同步 `logcore.dll` 到部署目标 `vendor/`。
- [x] 6.2 冒烟验证：ABI 能力集含 `contextWindow` 且既有能力标识未丢失；对含崩溃行的样本调用 `context`，一次调用返回的窗口起止与行内容正确；记录备份位置与同步清单。

## 7. 合入

- [x] 7.1 将 `wt/logcore-crash-context` 合入目标分支 `master`（`git merge`），确认合入后全量测试仍全绿；归档前本任务须勾选关闭。

## Workflow follow-up

- 验收通过后按仓库流程归档本 change，并同批归档关联探索笔记。
- 归档时确认 tasks 全部关闭、wt 已合入 `master`，再清除对应 worktree。
