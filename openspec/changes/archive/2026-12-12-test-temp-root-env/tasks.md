# Tasks: test-temp-root-env

## 1. worktree

- [x] 1.1 ~~建立本 change 专属 worktree~~ → **经用户当轮指令豁免（2026-12-12）**：不使用 worktree，主工作树直改；git 写操作（commit）仍需当轮授权，归档走常规流程。

## 2. TempRoot 环境变量覆盖（D2）

- [x] 2.1 `tests/logcat.Tests/TestHelpers.cs`：解析逻辑抽为 `internal static string ResolveRoot(string? envOverride)` 纯函数（未置位/空串 = 现逻辑回溯仓库根；置位 = 该目录，不存在则 `Directory.CreateDirectory`，失败直接抛不静默回退），`TempRoot.Dir` 以 `ResolveRoot(Environment.GetEnvironmentVariable("LOGCAT_TEST_TEMP_ROOT"))` 静态初始化一次，语义不变。单测以参数喂 ResolveRoot 三分支（未置位 = 现路径、置位 = 自定义路径且自动建目录、置位非法路径 = 抛），不碰进程环境变量、无静态污染（D2）。验证：`TempRootResolveTests` 3/3 过（Release）+ C# 全量无新增失败（见 2.2）。
- [x] 2.2 沙箱内实跑 C# 全量（`LOGCAT_TEST_TEMP_ROOT` 指区外自建新路径，TMP/TEMP 维持区内）：实测 **933/935**——原 10 条伪失败清 8 条，余 2 条 `SourceAcquireStartupMaintainIT`（引擎删目录 syscall，区内区外都被拦，环境变量救不了，见 design D3 修复边界）；对照组不设变量为 922/932（10 条伪失败）确认默认行为不变。

## 3. ci-check.sh 开关（D3/D4）

- [x] 3.1 `scripts/ci-check.sh`：新增 `CI_CHECK_TEMP_ROOT` 可选开关——置位时只为 C# 面透传 `LOGCAT_TEST_TEMP_ROOT=<base>\cs-<运行戳>`（路径故意不存在，测试进程自建，D2）；**TMP/TEMP 维持工作区内不动**（MSVC 链接器直写 TMP 根被拦 + Next 直接写 TMP 根用例，换区净负收益，D3）；未置位走现行分支一字不改。验证：`bash -n` 通过；头注释同步。

## 4. 文档与验证

- [x] 4.1 `docs/TESTING.md`：新增「AI 沙箱会话降噪配方」小节——一行命令（`CI_CHECK_TEMP_ROOT` 指系统临时目录下固定专用目录，如 `%TEMP%\logcat-test-tmp`），如实写明修复边界：cs 伪失败 10→2（引擎删目录 2 条不可修）、Next 9 条与 rust 偶发不可经环境修复及原因（链接器 TMP 约束 / TMP 根直写用例）；§3.5 / §10 沙箱注指向新配方，历史伪失败记录行保持原样。验证：与脚本实际行为一致，无旧口径冲突；另补「后台跑不接管道」附注（tee + 子进程泄漏 → tail 挂死，实测 13 分钟）。
- [x] 4.2 全量口径：开关置位实跑 `bash scripts/ci-check.sh` 四面（沙箱内，21:16 实测，日志 ci-check-20261212-211636.log）：cs 933/935（余 2 条已知）、next 896/905（9 条已知）、rust cabi lib 1 条偶发删除失败（descriptor_readable_after_failure）、mcp **340+63 全 PASS**（186s）——失败集全部属于已知类，符合 design 修复边界；普通终端/CI 口径由用户在 push 前自行验证（§一.7）。

## 5. 收口

- [x] 5.1 ~~wt 合入目标分支 `master`~~ → 主树直改无合入步骤；完成后改动待 commit（等用户当轮授权），随后按用户指示归档。
