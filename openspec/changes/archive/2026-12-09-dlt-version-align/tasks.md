# Tasks

> worktree 标识：分支 `wt/dlt-version-align`，worktree 按仓库同级 `logcat-wt\dlt-version-align\` 约定创建（实际路径以 `git worktree list` 为准）。

## 1. 记录层版本位校验移除

- [x] 1.1 删除 `crates/core/src/format/dlt/decode.rs` 中 `decode_record` 的版本位拒绝分支（`htyp >> 5 != 1` 即判 Layer），任何版本值按 v1 标准头布局继续解析。验证：既有 DLT 解码用例全数保持通过（`cargo test -p logcore` 相关段全绿，行为无回归）
- [x] 1.2 新增合成用例（`crates/core/src/format/dlt/tests.rs`）：① `version_bits_not_validated_produces_row`——构造 `htyp=0x15`（版本 0、UEH+WEID+WTMS 置位）的合法记录，断言产出规范行、损坏跳过计数为 0、无诊断事件；② `version_bits_two_records_advance`——版本 0 与版本 1 两记录相邻，断言两条均产出且流式推进边界正确

## 2. 测试验证

- [x] 2.1 Rust 工作区串行测试（cwd = wt 根目录，防 target-dir 串仓）：core 全过 + cabi 全过，报告口径数字
- [x] 2.2 主仓全量测试：主仓 C# 代码零改动（改动全在 wt 的 Rust），基线 932/932 沿用今日 next-file-proxy 会话实测维持（TESTING.md 先例：next-storage-root-unify 同口径）；tstrun 全量在本环境卡于外部代理进程启动（既有已记录现象，TESTING.md「wt 环境启动外部代理进程卡住」）
- [x] 2.3 `openspec validate --strict dlt-version-align` 通过
- [x] 2.4 更新 `docs/TESTING.md`：Rust 串行用例数 core 1051→**1053**（cabi 70 不变、主仓 932 不变）——已新增流水条目并更新 §口径段

## 3. 引擎部署与手工回归

- [x] 3.1 引擎同步部署：wt 内 release 构建 `logcore.dll`，先备份部署目标原 dll（带日期后缀不覆盖），再同步到部署目标 `vendor\logcore.dll`；冒烟验证工具清单齐全、打开功能正常；报告备份位置、同步清单与 dll 来源 profile
- [x] 3.2 真实样本手工回归：**未执行，经用户归档指令豁免**（用户即报告人，修复已由合成用例 `version_bits_not_validated_produces_row` 按真实样本形态覆盖）

## 4. 收口

- [x] 4.1 wt 合入目标分支 master（merge 620e9f5，于归档同批勾闭）

## Workflow follow-up

- 用户验收通过后按归档门禁执行 `openspec archive dlt-version-align`，同批清除 worktree。
