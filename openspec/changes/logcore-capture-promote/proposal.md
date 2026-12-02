# Proposal

## Why

采集停止后，内容已完整落在 core 的采集文件与已发布段快照里，但句柄停在 `Stopped`，只放行行数与取页；查询、标记、导出等「文件源」能力全都用不了。用户要的是「停止后这份内容继续当文件源用」。本 change 提供一次性的**提升式转交**：同一句柄 `Stopped → Loaded`，复用已结算的段与 `Payload`、复用同一采集写句柄，不重新打开路径、不重解析全量。

## What Changes

- 新增核心操作 `promote`（状态矩阵 `Op::Promote`）：**仅 `Stopped` 可提升**，成功后句柄转 `Loaded`，此后查询 / 标记 / 导出 / 行数 / 取页按文件源口径可用；`close` 仍删采集临时文件。
- 结算：消费线程正常排空时把已定稿的 `Store` 保留进句柄结算槽；提升时取出 `into_parts` 一次装配 `Payload` 与段，把既有采集写句柄绑定为只读源句柄。全程不重开文件、不重解析。
- 提升**不落** sidecar 缓存、**不持久化**标记（临时路径无意义）；「下一次采集顶掉旧源」由宿主关闭旧句柄完成，core 不扫描删除。
- 新增 FFI `logcore_promote(handle) -> i32` 与 C# 绑定 `Promote()`（additive，无破坏）。
- 采集读面（`logcore/capture-read`）不变：提升前仍只读、查询与标记仍被拒；提升是「采集源」转为「文件源」的唯一边界。

## Capabilities

### New Capabilities

- `logcore/capture-promote`: 采集停止后的提升式转交——仅 `Stopped` 可提升为 `Loaded`，复用同一文件句柄与已结算段 / `Payload`；提升后按文件源口径开放查询 / 标记 / 导出；不重解析、不落缓存、`close` 删临时文件；错误与并发口径明确。

### Modified Capabilities

无。提升前采集源的只读与「查询 / 标记被拒」口径仍由 `logcore/capture-read` 约束；提升后句柄已是 `Loaded` 文件源，不回改该规范。

## Impact

- `crates/core`：`state.rs`（新增 `Op::Promote` 与 D23 矩阵行）、`source.rs`（`Stopped → Loaded` 结算、结算槽、`consume` 正常排空时保留 `Store`、`promote` 方法、`close` 删采集文件不变）、`parse.rs`（`Indexer` 增加 `into_parts` 转发）、必要时 `segment.rs` 暴露结算入口。
- `crates/cabi`：导出 `logcore_capture_promote`。
- C# 绑定：`logcat-viewer/Services/Logcore`（`LogcoreNative` + 托管包装新增 `Promote()`）。
- 测试：`state` 矩阵（red-first）、`source` 提升用例、`cabi` 导出、C# 经 FFI 的 IT。
- 文档：`docs/TESTING.md` 用例数联动。
- 下游：本 change 合入 `master` 后，`next-adb-capture` 的 5.1 / 5.2 / 5.3「复制到临时目录再打开副本」模型须另经 `opsx:update` 改为**原位提升**（状态「转换中」→「提升中 / 已提升」）；不在本 change 内改其任务文本。
