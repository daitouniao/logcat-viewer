# Tasks

> 实施标识：分支 `wt/next-adb-capture`，worktree 路径以 `git worktree list` 定位（禁止写入本机绝对路径）。合入目标分支：`master`。
>
> 依赖状态：core 采集实时读面（`3d859ea`）、停止后原地提升（`7863b6a`）与采集期实时过滤（`cb01853`）均已落地。
> 本轮按用户确认范围只实现采集闭环的未阻塞部分：实时查看、停止后提升、提升后过滤、ADB 服务、界面；采集期实时过滤的宿主接入顺延至后续 change，
> 本 change 在采集期间禁用过滤入口，不宣称该能力已交付。
>
> 当前状态：全部任务已完成并验证（Next **351/351**、主仓 **932/932**、`openspec validate --strict` 通过）；8.1 已合入 `master`。

## 1. 准备

- [x] 1.1 创建 worktree 与分支 `wt/next-adb-capture`（`git worktree add` 需当轮授权），验证 `git worktree list` 可见该分支与目录
- [x] 1.2 在 Next.App 增加 `AdvancedSharpAdbClient` 包引用并构建通过，验证 `dotnet build logcat-next.slnx` 无新增警告

## 2. Next.Interop 采集绑定

- [x] 2.1 绑定 `logcore_feed` / `logcore_stop` / `logcore_promote` 并封装 feed 行数组封送，验证 `Next.Tests` 中 feed 批次、停止与提升封装用例通过
- [x] 2.2 增加采集请求组装（设备源、设备序列号、临时目录），验证请求形状单测通过
- [x] 2.3 用预推批次跑通集成：行数增长、分页内容与推入一致；停止后提升成功且查询可用，验证 `CaptureFeedThenPageIT`、`CaptureStopPromoteIT` 通过

## 3. 精简 ADB 服务

- [x] 3.1 实现设备枚举与 adb server 确保逻辑（接口 + 生产实现），只返回在线设备并携带型号与序列号，用假设备源验证 `AdbServiceListsOnlineDevices`、`AdbServiceStartsServerWhenDown` 通过
- [x] 3.2 实现按设备逐行取流（`logcat -v threadtime`，支持取消），用假流验证 `AdbStreamYieldsLines`、`AdbStreamStopsOnCancel` 通过
- [x] 3.3 探针验证 `AdvancedSharpAdbClient` 在 `net10.0` Avalonia 工程可用（列设备 + 取流）；若不可用按 design D7 改成 adb.exe 进程实现并记录结论
  - 结论：3.6.16 在 `net10.0` 工程编译与引用通过（设备枚举、shell 取流、清空命令均经该包实现）；真机取流纳入 7.4。

## 4. 实时视图

- [x] 4.1 实现可变总行数的页供给与 512 页缓存上限，验证 `LivePageProvider_GrowsTotal`、`LivePageProvider_EvictsDistantPages` 通过
- [x] 4.2 实现跟随滚动判定（开始贴底、上滚暂停、回底恢复，采集视图共用），并提供「跟随」复选框作为显式恢复入口，验证 `FollowScroll_StartsAtBottom`、`FollowScroll_PausesOnUpScroll`、`FollowScroll_ResumesAtBottom`、`FollowScroll_PausesOnWheelUp` 通过
- [x] 4.3 采集期间可用性：过滤输入、标记与「仅看标记」及另存为禁用、选择/复制/详情可用，验证 `CaptureDisablesFilter`、`CaptureDisablesMarksAndSaveAs`、`PromotedRestoresFilter` 通过

> 4.4「采集期实时过滤」宿主接入已随用户确认顺延至后续 change，本 change 不实施；采集期间过滤入口保持禁用。

## 5. 采集生命周期

- [x] 5.1 实现采集控制器状态机（空闲 / 启动中 / 采集中 / 停止中 / 已提升），统一串行化 `feed` / `stop` / `promote` / `close`，验证 `CaptureController_StartCreatesDeviceSource`、`CaptureController_SerializesLifecycle` 通过
- [x] 5.2 停止收尾按「停取流 → 推残余 → 排空 → 原地提升」执行，不复制、不重解析；页供给切到装载态，验证 `StopPromotesSameHandle`、`StopKeepsRowsAndNumbers` 通过
- [x] 5.3 失败态（落盘失败）走复制兜底：从源描述取采集文件路径复制到系统临时目录，按文件源打开，并在关闭或退出时删除副本；复制失败提示并允许重试，验证 `CaptureDiskErrorFallsBackToCopy`、`FallbackCopyCleanedOnClose` 通过
- [x] 5.4 零行停止：提升后立即关闭并回到未打开状态，提示「未采集到日志」，验证 `ZeroRowStopReturnsToIdle` 通过
- [x] 5.5 实现清空设备缓冲区命令与可用性状态机，验证 `ClearLog_DisabledWhileCapturing` 与成功/失败提示用例通过

## 6. 界面集成

- [x] 6.1 工具栏加入设备下拉、刷新、开始、停止、清空与另存为，验证按钮可用性随设备与采集状态同步（采集期间设备选择与刷新禁用）
- [x] 6.2 采集视图标题与状态栏展示设备、采集状态与行数；列表为空时提示原因，验证切换语言后文案更新
- [x] 6.3 实现另存为：采集与停止中禁用、提升后可用、保存先于关闭采集源、默认名含序列号与时间、覆盖前确认，验证 `SaveAs_DisabledWhileCapturing`、`SaveAs_BeforeClose`、`SaveAs_CancelKeepsTarget` 通过
- [x] 6.4 补齐采集相关中英文案并保持键集合一致，验证 `LocalizationTests` 通过
- [x] 6.5 采集期间禁用打开文件且不写入最近文件（含提升后的临时源），验证 `OpenDisabledWhileCapturing`、`CaptureNotInRecentFiles` 通过

## 7. 集成验证与文档

- [x] 7.1 全量构建 `logcat-next.slnx` 零警告零错误
- [x] 7.2 `Next.Tests` 与主仓全量测试通过（口径见 `docs/TESTING.md`），`openspec validate next-adb-capture --strict` 通过
  - 实测 Next **351/351**、主仓 `logcat.slnx` **932/932**，均无跳过；validate 通过。
- [x] 7.3 按测试数字联动更新 `docs/TESTING.md` 与两份 README 徽章
  - 已补 Next 316 → 351 记录；主仓用例数不变（932），两份 README 徽章无需改动。
- [x] 7.4 真机手测：开始采集、跟随与上滚暂停、停止后原地提升、提升后过滤/标记/导出、另存为、清空缓冲区、拔线收尾、零行停止
  - 2026-12-03 用户确认通过（采集取流、跟随与滚动、停止提升、闪屏修复后复测）。

## 8. 合入

- [x] 8.1 将 `wt/next-adb-capture` 合入 `master`，合入后主仓全量测试无新增失败
  - 已合入（快进，d67ddf0）；主仓 `logcat.slnx` 全量 **932/932** 通过。

## Workflow follow-up

- 由用户完成真机手工验收，验收通过后再指示归档。
- 归档时同步清除该 change 的 worktree。
