# Tasks: storage-tmp-residue-cleanup

## 1. 实施位置

- [x] 1.1 ~~建立独立 worktree~~ **偏差**：用户当轮明确指示「不使用 worktree」，按效力顺序在主工作树（master）直接实施；遗留分支 `wt/storage-tmp-residue-cleanup` 待清理（属 git 写操作，另行授权）

## 2. 实现

- [x] 2.1 存储层新增共享的残骸清理助手：按「同目录 + 目标文件名前缀 + `.tmp.` 中缀」匹配残骸文件，仅删除最后写入时间早于阈值（10 分钟）的条目，返回删除数量；单文件删除失败跳过不抛
- [x] 2.2 设置存储在初始化时以设置文件路径调用清理助手
- [x] 2.3 目录工作区状态存储在初始化时以状态文件路径调用清理助手（路径为空即仅会话内模式时跳过）
- [x] 2.4 清理异常记入诊断日志（仅异常记 ERROR，成功清理不留日志；目录工作区存储异常路径新增诊断日志引用），清理失败不抛出、不阻断初始化

## 3. 测试

- [x] 3.1 设置面清理用例：残骸存在时初始化后被删除，设置文件本身与其余文件不受影响（`SettingsStoreResidueCleanupTests`）
- [x] 3.2 时效过滤用例：最后写入时间在阈值内的临时文件不被删除，超过阈值的被删除（`SettingsStoreResidueCleanupTests`）
- [x] 3.3 失败降级用例：残骸被占用无法删除时初始化不抛、后续 Load/Save 正常（`SettingsStoreResidueCleanupTests`）
- [x] 3.4 工作区面清理用例：状态残骸启动后被清理、活跃临时文件保留、仅会话内模式跳过清理（`DirWorkspaceStoreResidueCleanupTests`）
- [x] 3.6 助手直测用例（update 复查补，design D3 契约）：删除计数返回值、空/缺失目录短路（`AtomicWriteResidueTests`）
- [x] 3.5 全量回归：Next.Tests 全量无新增失败，报告口径数字（Release + 默认区域；本地化断言面按 docs/TESTING.md 双语口径各跑生成+断言）

## 4. 收口

- [x] 4.1 按规范校验：`openspec validate storage-tmp-residue-cleanup` 通过
- [ ] 4.2 ~~wt 合入目标分支 `master`~~ **不适用**：未使用 worktree（见 1.1），工作直接落在 master 工作树，无合入动作
