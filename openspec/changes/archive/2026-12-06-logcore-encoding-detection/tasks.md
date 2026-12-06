# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施本 change：分支名 `wt/logcore-encoding-detection`，路径以 `git worktree list` 定位；确认主工作树干净、基线测试可跑。

## 2. core 多窗口采样与显式覆盖

- [x] 2.1 在编码模块实现头/尾/中三窗口采样与聚合：窗口起点按固定规则取 0 / 中点 / 末尾并去重、窗口首尾截断容忍（含首部 GBK 尾字节与前一个 GBK 前导字节的配对判断）、小文件去重、任一窗口 `Gbk` 即整体 `Gbk`；验证单测 `late_gbk_tail_judged_gbk`、`all_windows_utf8_judged_utf8`、`small_file_single_window_unchanged`、`small_file_windows_distinct`、`window_edge_truncation_tolerated`、`window_head_truncated_gbk_ignored` 全过。
- [x] 2.2 在 plan 请求 options 解析中增加可选编码覆盖，非法值返回参数错误且 `field` 指向 `options.encoding`；验证单测 `request_encoding_override_accepts_utf8_and_gbk`、`request_encoding_override_invalid_rejected_with_field`、`request_encoding_override_absent_stays_auto` 全过。
- [x] 2.3 把覆盖值接入 plan 判定、描述符骨架、暂存源与装载开始身份复核：有覆盖值时跳过自动判定且身份变化后保持，采集源与 DLT 不受影响；验证单测 `plan_encoding_override_skips_detection`、`load_keeps_override_after_identity_change`、`device_source_ignores_encoding_override`、`dlt_source_encoding_stays_utf8` 全过。

## 3. ABI 能力标识

- [x] 3.1 在 ABI 能力集增加 `encodingOverride`，保持 ABI 兼容版本不变；验证单测 `abi_info_reports_encoding_override_capability` 通过。
- [x] 3.2 验证 plan 请求携带编码覆盖时描述符编码轴取指定值：新增 cabi 集成用例 `plan_with_encoding_override_reports_descriptor_encoding` 并通过。

## 4. MCP 暴露与描述同步

- [x] 4.1 在引擎绑定层读取 `logcore_abi_info` 能力集并提供能力查询；验证单测覆盖「有能力」「无能力」「abiInfo 缺失」「调用失败/解析失败（能力未知）」四种分支。
- [x] 4.2 打开文档时把可选编码写入 plan 请求 `options.encoding` 并透传；验证 MCP 用例 `open_with_explicit_encoding_passes_plan_option` 通过。
- [x] 4.3 `list` 工具入参加可选编码枚举并更新标题与描述；引擎缺少 `encodingOverride` 能力时显式编码请求返回 `TOOL_ENGINE_UNAVAILABLE`；验证用例 `list_explicit_encoding_returns_gbk`、`list_explicit_encoding_unsupported_engine_rejected` 通过。
- [x] 4.4 同步描述断言：更新 `mcp/test/marks.test.ts` 中 `list` 描述断言，覆盖「可显式指定编码、省略时自动判定」关键句；验证该测试通过。

## 5. 验证与文档

- [x] 5.1 运行 Rust core 与 cabi 全量测试，记录通过数与已知跳过；受影响类全过且无新增失败。
- [x] 5.2 运行 MCP 全量测试，记录通过数；受影响用例全过且无新增失败。
- [x] 5.3 按实际用例数更新 `docs/TESTING.md` 计数；核查 README 与工具描述中受支持编码的表述与新行为一致，必要时同批修正。

## 6. 部署与冒烟

- [x] 6.1 从 wt 构建 MCP `dist/` 与 Rust 引擎产物；备份部署目标现有 `dist/`（`dist.bak-YYYYMMDD`，同名追加时间后缀）后同步，并同步 `logcore.dll` 到部署目标 `vendor/`。
- [x] 6.2 冒烟验证：`list` 工具描述含显式编码关键句、ABI 能力集含 `encodingOverride` 且既有能力标识未丢失、显式指定 `Gbk` 打开「前段 ASCII + 尾部 GBK」样本返回 `Gbk`；记录备份位置与同步清单。

## 7. 合入

- [x] 7.1 将 `wt/logcore-encoding-detection` 合入目标分支 `master`（`git merge`），确认合入后全量测试仍全绿；归档前本任务须勾选关闭。

## Workflow follow-up

- 验收通过后按仓库流程归档本 change，并同批归档关联探索笔记。
- 归档时确认 tasks 全部关闭、wt 已合入 `master`，再清除对应 worktree。
