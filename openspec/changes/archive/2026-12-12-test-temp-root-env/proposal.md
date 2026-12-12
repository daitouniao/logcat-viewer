# Proposal: test-temp-root-env

## Why

AI 工具链沙箱会拦截「删除工作区内目录」与「cargo 子进程删除工作区内文件」（取证见
[`openspec/notes/2026-12-12-SANDBOX-TEMP-DENY-PROBE.md`](../../notes/2026-12-12-SANDBOX-TEMP-DENY-PROBE.md)），
导致 AI 会话里跑全量测试时出现稳定规模的伪失败：C# 10 条（`TempRoot` 硬编码回溯仓库
根）、Next 9 条与 Rust 1 条（跟随 TMP/TEMP）。今日策略下工作区外全绿（rust 10/10、
C# 探针 2×2 矩阵），把测试临时根整体切到工作区外即可全绿复现；但 `TempRoot` 无环境
变量覆盖、`ci-check.sh` 现行把 TMP/TEMP 无条件指回工作区内（绕旧前提，该前提已失效），
AI 侧无法用配置方式达成全绿。普通终端与 CI 无沙箱，不受影响。

## What Changes

- **`TempRoot` 环境变量覆盖**：`tests/logcat.Tests/TestHelpers.cs` 的 `TempRoot`
  支持 `LOGCAT_TEST_TEMP_ROOT` 覆盖——置位时临时根取该目录（不存在则创建），未置位时
  走现逻辑（回溯仓库根 `tests/logcat.Tests/tmp`），默认行为完全不变。
- **`ci-check.sh` 临时根开关**：新增可选环境变量 `CI_CHECK_TEMP_ROOT`——置位时脚本的
  TMP/TEMP 指向该目录（不建工作区内 `.tmp-test-temp`）并透传 `LOGCAT_TEST_TEMP_ROOT`；
  未置位时保持现行为（工作区内 `.tmp-test-temp`）。mcp 面不受影响（其临时产物本就
  随 TMP 走）。
- **文档同步**：`docs/TESTING.md` 增补「AI 沙箱会话全绿复现配方」一小节（一行命令）
  与开关说明；沙箱伪失败相关描述（§3.5 / §10 注）指向新配方。

## Capabilities

### Removed

- 无。

### Added

- 无（无 spec delta：本 change 只触及测试基础设施与本地脚本，不改变任何产品行为，
  `skip_specs: true`，先例 `mutation-test-accel`、`mcp-e2e-speedup`）。

## Impact

- **代码**：`tests/logcat.Tests/TestHelpers.cs`（TempRoot 覆盖，约 +15 行）、
  `scripts/ci-check.sh`（开关分支）、`docs/TESTING.md`（文档）。**产品代码零改动**
  （探针已证伪 `SpoolPaths.DefaultRoot` 参与伪失败路径）。
- **测试**：新增 TempRoot 解析三分支单测。C# 全量在 AI 沙箱内的伪失败 10 → 2
  （`SourceAcquireStartupMaintainIT` 2 条测的是引擎删目录 syscall，沙箱区内区外都拦，
  环境变量救不了）；Next 9 条与 Rust 偶发删除失败维持伪失败类判定（受链接器与 TMP 根
  直写约束，换区净负收益），在无沙箱的 CI / 用户终端必然全绿。
- **兼容性**：不置位任何新环境变量时，本地、CI、普通终端行为与现状逐字节一致。
