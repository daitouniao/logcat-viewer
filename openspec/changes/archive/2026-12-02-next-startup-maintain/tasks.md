# Tasks

## 1. 准备

- [x] 1.1 建 change 专属 worktree：标识 `next-startup-maintain`，分支 `wt/next-startup-maintain`（路径以 `git worktree list` 定位；合入目标分支为 `master`）；验证：`git worktree list` 可见该分支与目录

## 2. 互操作绑定与维护门面

- [x] 2.1 导出表新增启动维护与进程收尾两个必需导出（请求入参、JSON 出参与无参两种签名），扩展 `LogcoreBindingTests.LoadsWhenLibraryPresent` 断言两个委托均非空；验证：该类全部用例通过
- [x] 2.2 维护请求组装：缓存目录与临时目录按本次运行解析结果写入，可选容量上限缺省不写；验证：`MaintenanceRequestTests.BuildsRequestWithAbsoluteDirs`、`MaintenanceRequestTests.OmitsOptionalLimits`
- [x] 2.3 维护结果解析：状态（成功 / 部分失败）与七项统计（清理残留数、清理损坏数、跳过在用数、回收数、释放字节数、保留条目数）；验证：`MaintainResultTests.ParsesOkStats`、`MaintainResultTests.ParsesPartial`、`MaintainResultTests.ParsesSkippedInUse`
- [x] 2.4 维护门面暴露「执行维护」与「执行收尾」，失败统一映射为既有错误类型；验证：`MaintenanceIntegrationTests.RejectsRelativeCacheDir`（相对缓存目录被拒且不触发生效目录操作）

## 3. 宿主生命周期服务

- [x] 3.1 启动维护进程内至多一次，提供可等待的完成任务；从未启动时等待立即完成；结果以单行摘要写诊断日志（含全部统计项与耗时）；验证：`AppLifecycleTests.StartRunsOnce`、`AppLifecycleTests.WaitCompletesWhenNeverStarted`、`AppLifecycleTests.SummaryContainsAllCountersAndDuration`
- [x] 3.2 失败降级：原生库缺失、维护返回错误、未预期异常三种情况均只写日志、不向调用方抛出，且完成任务仍可等待；验证：`AppLifecycleTests.MissingLibraryIsSkippedAndLogged`、`AppLifecycleTests.FailureIsSwallowedAndLogged`、`AppLifecycleTests.WaitCompletesAfterFailure`
- [x] 3.3 退出收尾进程内至多一次且幂等；本次运行从未成功装载原生库时跳过收尾且不触发装载；验证：`AppLifecycleTests.ShutdownIsIdempotent`、`AppLifecycleTests.ShutdownSkipsWhenCoreNeverLoaded`

## 4. 接入启动、打开与退出

- [x] 4.1 启动入口在装配完成后调度一次后台维护，并以 `try/finally` 在消息循环返回后调用收尾；验证：`ProgramLifecycleWiringTests.MainSchedulesMaintenanceAndShutsDownInFinally`（先断言源码扫描命中目标片段）
- [x] 4.2 打开文件流程在进入源获取前等待维护完成；等待能力经 `MainViewModel` 构造注入（缺省接生命周期服务），测试用独立服务实例控制完成时点；维护已完成时不产生额外等待；验证：`MainViewModelLifecycleTests.LoadWaitsForMaintenanceBeforePlan`、`MainViewModelLifecycleTests.LoadNotDelayedAfterMaintenance`
- [x] 4.3 手工验证并记录：启动诊断日志出现维护摘要（含耗时）；首次打开文件在维护未完成时排队而不冻结界面；关窗后任务管理器中无 core 拉起的代理残留；原生库缺失时启动、打开文件与退出均正常且仅有日志；维护返回失败时应用照常运行

## 5. 集成验证

- [x] 5.1 真实原生库维护集成：在临时目录造无主暂存产物与损坏缓存条目，执行维护后产物被清理且统计非零；重复执行不重复删除；验证：`MaintenanceIntegrationTests.CleansOrphanArtifactsAndIsIdempotent`
- [x] 5.2 真实原生库收尾集成：无代理运行时收尾返回成功，重复调用仍成功；验证：`MaintenanceIntegrationTests.ShutdownIsIdempotent`
- [x] 5.3 全量回归：`Next.Tests` 与主仓测试全过、无新增失败；`docs/TESTING.md` 的 `Next.Tests` 用例数字与实测联动更新；验证：测试输出数字与文档一致

## 6. 合入

- [x] 6.1 `git merge wt/next-startup-maintain` 合入 `master`（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`）；验证：`master` 上测试全绿、合入提交在位

## Workflow follow-up

- 用户明确指示归档后执行 `openspec archive next-startup-maintain`，并同批清除该 change 的 worktree；归档前把 `openspec/notes/BACKLOG-NEXT-CORE-ADOPTION.md` 中的 B-NEXT-02 标为已完成并注明对应 change，笔记保持常驻（仍承载 B-NEXT-01/03），待其余两项落定后再归档。
