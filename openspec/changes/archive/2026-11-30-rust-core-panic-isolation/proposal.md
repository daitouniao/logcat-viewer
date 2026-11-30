# Proposal

## Why

C4「panic 隔离下沉到线程」在 2026-11-17 已拍板，但至今未落地：C ABI 的同步包装只覆盖 `extern "C"` 调用边界（panic 转 `INTERNAL`），装载线程与采集消化线程裸跑；`crates/core` 内唯一的后台 `catch_unwind` 是导出作业（`logcore-export` 自带终态）。dll 运行在宿主进程内，后台线程一旦 panic：线程静默退出，句柄永久停在装载中/采集中——没有终态事件、行数与进度停滞，宿主无法区分「仍在运行」与「已经死掉」，只能一直等待。这是当前唯一「已定案、缺口在可靠性而非功能」的 core 项；越晚上游宿主越多，补齐成本越高。

## What Changes

- 新增两个错误码：`PANIC`(19) 作后台线程 panic 的终态错误事件码；`HANDLE_INVALID`(20) 作废句柄上除事件轮询与关闭外一切操作的返回码。
- 新增句柄状态「已作废」：装载线程或采集消化线程捕获到 panic 时，句柄转入已作废、发布恰一条 panic 终态错误事件、唤醒等待者；此后事件轮询仍可读走该事件、关闭仍可释放资源，其余操作一律返回 20；释放仍以已关闭为前提。
- 两条关键后台线程各自包 `catch_unwind`；panic 发生与 join 结果都参与作废判定（收尾 join 不再 `let _` 丢弃）。
- 作废与收尾路径自身不因「互斥量已中毒」再 panic：事件队列与关闭/释放路径改用中毒容忍取锁。
- 非关键后台写线程（sidecar 落盘、标记写线程）同样捕获 panic 以保证进程存活，但只终止该线程、不作废句柄——沿用「缓存写入失败不得使获取失败」「标记持久化失败只告警」的现行契约。
- 两处 C# 镜像码表与 MCP 码表同步新增 19/20；MCP 将两者映射到既有 `TOOL_ENGINE_HANDLE_INVALID`（`mcp/log-access` 已定义该语义，当前引擎没有产生它的码）。
- 同步 FFI 边界的 panic 语义不变（仍 `INTERNAL` 7）。

## 范围与非目标

**范围**

- core：装载线程与采集消化线程的 panic 捕获、作废状态、panic 终态事件、作废后的操作口径、停止/关闭/释放的协作、恢复路径的中毒容忍取锁。
- 非关键后台写线程（sidecar 落盘、标记写线程）的 panic 捕获（fail-soft，不作废句柄）。
- 错误码 19/20 与 C# 两处码表、MCP 码表及对应映射测试。
- 主规范：`logcore/source-acquire`（状态矩阵 + 新需求）、`logcore/paging`、`logcore/query`、`logcore/marks` 的作废口径。

**非目标（out of scope）**

- 同步 FFI 包装的 panic 码（保持 `INTERNAL` 7，已发布语义不改）。
- 导出作业线程（已自带 `catch_unwind` 与单一终态）。
- 代理命名管道服务线程（按连接隔离；其 panic 不来自源句柄）。
- 自动恢复、自动重开或数据修复；sidecar payload 校验等既有缺口。
- 宿主 UI 的重开提示文案与自动交互（宿主按码名渲染，后续自行跟进）。
- MCP 行为语义变化（只补码表映射）。
- 旧 WinForms 壳切流、next 采集读面等无关工作。

## Capabilities

### New Capabilities

无。panic 隔离与句柄作废是源获取生命周期的一部分，不是新的行为域。

### Modified Capabilities

- `logcore/source-acquire`：
  - MODIFIED「句柄状态与操作合法性」——状态集新增「已作废」，定义作废列的操作口径。
  - ADDED「后台线程 panic 隔离与句柄作废」——关键线程捕获、单一 panic 终态事件、作废后可用面、等待者不被永久阻塞、非关键写线程的 fail-soft。
- `logcore/paging`：MODIFIED「读取状态与错误」——作废句柄的行数与页读取返回句柄作废码。
- `logcore/query`：MODIFIED「查询开启与结果集」——作废句柄开启查询返回句柄作废码。
- `logcore/marks`：MODIFIED「标记操作的状态与越界」——作废句柄的标记操作返回句柄作废码。

## Impact

- **代码**：`crates/core/src/error.rs`（19/20 与 `param_keys`）、`crates/core/src/state.rs`（作废态与矩阵）、`crates/core/src/source.rs`（线程包装、作废处理、停止/关闭/释放协作、join 兜底）、`crates/core/src/events.rs`（事件队列中毒容忍取锁）。`crates/cabi` 无导出变化：矩阵经既有 `state::check` 生效，cabi 的六处前置检查自动继承新码。
- **码表**：`logcat-viewer/Services/Logcore/LogcoreContracts.cs`、`logcat-next/Next.Interop/LogcoreErrorCodes.cs`、`mcp/src/logcore/codes.ts`；对应测试 `tests/logcat.Tests/LogcoreBindingTests.cs`、`mcp/test/logcore-error-map.test.ts`。
- **测试**：`crates/core/src/source_tests.rs` 新增 panic 注入用例；`error.rs` / `state.rs` 的既有表断言必红更新；`events.rs` 新增中毒容忍用例。
- **文档**：`docs/TESTING.md` 按联动更新用例数；README×2 只挂 C# 口径，本卡 C# 用例数不变故不动。
- **与在途 change 的关系**：`next-adb-capture`（未 apply）的 delta 也修改 `logcore/paging`「读取状态与错误」。若本卡先归档，该 change 的 delta 在 apply 前必须补上一句作废口径，否则其归档会用旧文本覆盖本卡条款；详见 design 的风险项与建议顺序。
- **验收依据**：本卡无 UI 面，以「Rust 全量（基线 650）与 C#/Next/MCP 全量无新增失败」为验收材料，不做 GUI 手工验收。
