# 待办卡：next 壳接入 core 已落地能力（B-NEXT-01 ~ B-NEXT-03）

- 状态：**待排期**（未立项；转 change 或结项后移入 `openspec/notes/archive/`）
- 日期：2026-12-01 登记
- 关联 change：B-NEXT-02 已由 `next-startup-maintain` 落地；采集相关依赖 `rust-core-capture-read`（core 读面，未实施）与 `next-adb-capture`（UI 侧提案，未实施）
- 验收结论：不适用（未实施）

## 盘点口径

- core 导出 35 个 C ABI 函数（`crates/cabi/src/lib.rs` 的 `#[no_mangle]` 导出）；`Next.Interop` 绑定 29 个（`LogcoreLibrary` 的 `Bind` 列表）。
- 未绑定的 5 个：`logcore_feed`、`logcore_stop`、`logcore_cancel`、`logcore_startup_maintain`、`logcore_shutdown`；另有 `logcore_test_panic` 仅测试构建使用。
- UI 已接入：`plan` / `commit` / `poll_events` / `get_progress` / `get_descriptor` / `row_count` / `page`；查询全系（`open_query` / `query_row_count` / `query_resolve` / `query_page` / `query_page_backward` / `free_query`）；标记全系（`mark` / `unmark` / `clear_marks` / `mark_count` / `next_mark` / `prev_mark` / `mark_bits`）；崩溃角标与详情（页字段解码）。
- core 侧 GBK 编码判定与全文归一已落地，对 UI 透明，无接入点。

## B-NEXT-01 导出过滤结果集（缺口：UI 无入口）

**事实（代码为据）**：

- core 导出契约已落地（`logcore_query_export` / `logcore_export_poll_events` / `logcore_export_cancel` / `logcore_export_free`），MCP 已在使用（`mcp-export` 已归档）。
- `Next.Interop` 的 `LogcoreExportJob` 已完整封装（事件轮询、终态读取、取消、释放），并有 `LogcoreExportTests` 覆盖。
- UI 无任何引用：文件菜单只有「打开 / 最近文件」（`MainWindow.axaml`），`Next.App` 目录内搜不到导出相关代码。
- 产物格式由 core 规定（`logcore/export` 规范）：按结果集升序逐条写记录原文，每条后加一个换行；无 BOM、无表头、无额外空行；续行合并记录的内部换行原样保留；空结果集产出零字节文件；原子写盘（同目录临时文件 + 替换），失败或取消不留产物。

**待补**：菜单项、保存路径选择、覆盖确认、进度与取消、成功/失败提示、本地化文案。

**范围**：仅 UI 与宿主层；core 与绑定层无需改动。

## B-NEXT-02 启动维护与退出收尾（已完成：change `next-startup-maintain`）

**结论（2026-12-02）**：已由 `next-startup-maintain` 落地——`Next.Interop` 绑定 `logcore_startup_maintain` 与 `logcore_shutdown`，新增维护门面与宿主生命周期服务；启动后台执行一次维护、退出以 `try/finally` 收尾，打开文件在源获取前等待维护结束；失败一律降级为诊断日志。

**事实（代码为据）**：

- core 已导出 `logcore_startup_maintain`：无句柄、不依赖活动源；请求字段 `{ cacheDir, tempDir, entryLimitBytes?, dirLimitBytes? }`；清理缓存损坏条目与写入残留、按容量回收、按锁标记识别并清理临时目录中的无主暂存与采集文件；幂等，任一侧失败返回 `Partial` 而不抛错（`crates/core/src/maintain.rs`）。
- core 已导出 `logcore_shutdown`：结束本进程拉起的代理并清空登记，不关闭源、不释放句柄，幂等（`crates/cabi/src/lib.rs`）。
- `Next.Interop` 未绑定这两个函数；`Next.App` 启动与退出路径均无调用。
- 后果：缓存损坏条目与异常退出残留不会被回收；由本进程拉起的代理进程可能残留（`logcore/source-acquire` 规范：退出收尾只结束自己拉起的代理，宿主不调用则不清）。

**待补**：两处绑定；启动后调用 `startup_maintain`（参数取自 `AppStorage.Roots` 的缓存/临时目录）；退出时调用 `shutdown`。收尾须兜底，不因失败阻断退出。

**范围**：`Next.Interop` + 启动/退出宿主代码，预计 ≥3 文件。

## B-NEXT-03 实时采集（被 core 读面阻塞，不能直接接）

**事实（代码与提案为据）**：

- core 采集写入面已落地：`plan` / `commit` / `feed` / `stop` / `close`、`appended` 事件、采集文件落盘（cabi 已导出 `feed` / `stop`，绑定未补）。
- 采集源当前只写不读：采集运行中、排空中与已停止（未关闭）状态下行数与分页读取被拒绝（`rust-core-capture-read` proposal 的 Why）。
- `rust-core-capture-read` 的 20 项任务全未开工；`next-adb-capture` 的 25 项任务全未开工（提案已定稿待评审）。
- 结论：设备枚举、取流、批量推入、停止收尾、转文件视图等宿主侧部分可先行；「采集中实时查看」必须等 core 读面落地后再接。

## 已核实非缺口：装载取消

**事实（代码为据）**：

- `Next.Interop` 未绑定 `logcore_cancel`，但取消路径已经生效：`MainViewModel.LoadFileAsync` 对上一次装载的 `CancellationTokenSource` 调 `Cancel`；`LogFileLoader` 的轮询循环因 `Task.Delay(token)` 抛 `OperationCanceledException`，进入 `catch` 后调用 `source.Dispose()`；`LogcoreSource.Dispose` 调 `Close`；core 的 `close` 会置 `cancelled` / `discard` 并 join 装载线程，即中止后台装载。
- 因此「切换文件后旧装载仍在后台运行」的旧结论不成立（旧记忆待更正），无需为此接入 `logcore_cancel`。
- 残余差异（**猜测，待实测**）：`plan` 与 `commit` 为同步调用、不受 token 控制，取消需等其返回，实际影响预计很小。

## 可选增强：panic 错误码提示

**事实（代码为据）**：

- 错误码表已定义 `PANIC(19)` / `HANDLE_INVALID(20)`；UI 的 `LogcoreException` 分支统一显示 `Error.LoadFailed`，不区分句柄作废。
- `logcore/source-acquire` 规范只要求进程存活与句柄作废，未要求宿主特定文案；是否区分提示属产品决定，非能力缺口。

## 建议顺序

1. **B-NEXT-02**：成本最低，无 UI 交互设计。
2. **B-NEXT-01**：契约与绑定已就绪，纯 UI 增量，用户可感知强。
3. **B-NEXT-03**：先做 core 读面（`rust-core-capture-read`），再评审 UI 采集。

## 流程约束

- B-NEXT-01 改 UI 交互、B-NEXT-03 跨层，均须先建 OpenSpec change 评审。
- B-NEXT-02 涉及绑定 + 启动 + 退出，预计 ≥3 文件，同样按较大改动处理；可与 B-NEXT-01 合并为一个 change，也可独立。

## 澄清项

1. **导出的默认格式与扩展名**
   - 原因：core 只产出纯文本原文，UI 需定默认扩展名与是否提供其他格式。
   - 方案：A 纯文本 `.log`（与原文一致、零转换）；B `.txt`；C 另加 CSV（需 UI 侧自行拼列，超出 core 契约）。
   - 偏向：A。
2. **导出范围与入口位置**
   - 原因：需明确导出的是当前过滤结果还是全文。
   - 方案：A 有过滤时导出当前结果集、无过滤时导出全文；B 一律全文。
   - 偏向：A（与查询句柄语义一致）。
3. **启动维护的执行时机**
   - 原因：影响首屏速度。
   - 方案：A 主窗口显示后在后台执行；B 启动同步执行。
   - 偏向：A。
4. **退出收尾失败的处理**
   - 原因：`shutdown` 幂等，但可能因外部进程占用失败。
   - 方案：A 失败仅写启动日志；B 弹窗提示。
   - 偏向：A。

## 重启条件

- B-NEXT-02：随时可立项。
- B-NEXT-01：澄清项 1、2 拍板后立项。
- B-NEXT-03：`rust-core-capture-read` 实施完成后再评审。
