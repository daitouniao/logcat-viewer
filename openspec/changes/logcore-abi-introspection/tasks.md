# Tasks

## 1. 实施准备

- [ ] 1.1 在 change 专属 worktree 中实施：分支 `wt/logcore-abi-introspection`，路径以 `git worktree list` 定位（本机路径不入库）；记录标识后开始编码

## 2. 引擎自省导出（core）

- [ ] 2.1 在 `crates/cabi/src/lib.rs` 增加 ABI 版本常量（首版 1）与能力标识常量（首版固定 5 项：`crashKinds`、`queryAggregate`、`queryCrashes`、`startupMaintain`、`timeRange`，字典序、无重复），导出 `logcore_abi_info`（JSON 出参、缓冲经 `logcore_free_string` 释放）；验证用例 `abi_info_reports_version_and_capabilities`、`abi_info_rejects_null_out`、`abi_info_capabilities_match_expected`、`abi_info_does_not_change_state_or_events`
- [ ] 2.2 运行 `cargo test --workspace -- --test-threads=1`（必须串行，口径见 `docs/TESTING.md`），确认新增 cabi 用例与既有用例全过；按实际用例数更新 `docs/TESTING.md` 的 Rust/cabi 计数，并补一条带 change 名与新增用例名的测试记录

## 3. MCP 可选接入与诊断

- [ ] 3.1 `mcp/src/logcore/binding.ts` 把自省导出加入 `optionalFns`，新增 `AbiInfo` 类型与 `abiInfo()`（缺失返回 `null`；非 0 返回码、畸形 JSON、字段类型不符均按不可用降级且不抛错）；保留并暴露解析到的 dll 路径与来源供诊断；同步更新文件头注释的可选符号清单；验证用例 `abi_info_absent_degrades_to_legacy`、`abi_info_malformed_payload_degrades`、`abi_info_nonzero_rc_degrades`
- [ ] 3.2 `mcp/src/logcore/engine-worker.ts` 在 `load` 后调用一次自省并通过 `reportDiagnostic` 记录 dll 路径与来源、ABI 版本、引擎版本与能力列表；缺失时记录旧引擎降级说明；自省调用或诊断输出异常不得使 `load` 失败；验证用例 `abi_info_diagnostic_on_stderr`（真实 dll 门控端到端）与 `abi_info_legacy_diagnostic`（可注入 fake binding 覆盖缺失分支）
- [ ] 3.3 不改任何工具的 schema、标题与描述；运行 MCP 构建与测试（`npm run build`、`npm test`）确认无新增失败，并按实际用例数更新 `docs/TESTING.md` 的 MCP 计数，补一条带 change 名与新增用例名的测试记录

## 4. 部署、集成验证与合入

- [ ] 4.1 从 wt 以 release profile 构建并部署：在 wt 内运行 `cargo build --release -p logcore` 与 `npm run build`；备份现有 `<部署目标>/dist/` 为带日期的 `dist.bak-*`（同名追加时间后缀，不覆盖）；同步 wt 的 `dist/` 到 `<部署目标>/dist/`；同步本次 release 构建的 `logcore.dll` 到 `<部署目标>/vendor/logcore.dll`；记录 dll 来源 profile、备份位置与同步清单
- [ ] 4.2 部署冒烟：工具清单齐全、既有工具描述关键句在位、标准错误必须含引擎自省诊断（不得以旧构建降级说明替代，出现降级说明即视为部署未生效），确认标准输出无诊断泄漏；向用户汇报备份位置、同步文件清单与冒烟结果
- [ ] 4.3 运行 Rust 串行全量测试（`cargo test --workspace -- --test-threads=1`）与 MCP 全量测试，确认相对基线无新增失败，并记录口径数字
- [ ] 4.4 将 `wt/logcore-abi-introspection` 合入目标分支 `master`，确认合入后工作树干净

## Workflow follow-up

- 验收通过且用户明确指示后归档该 change；归档时同步清除本 change 的 worktree。
