# Design：next i18n 泄漏修正（A12）

## D1 泄漏点分类与改法

逐处核对代码（2026-12-06 工作树事实），泄漏分三类，改法不同：

| 类别 | 证据位置 | 改法 |
| --- | --- | --- |
| 硬编码中文作模板参数 | 主窗体状态机：采集会话不可用占位（`AttachCaptureView` 会话缺失分支，`SetStatus("Status.CaptureFailed", "采集会话不可用")`）；采集停止失败兜底（`FinishStopFailedAsync` 把 `outcome.Error.Message` 作参数） | 新增专属键，异常消息进诊断日志 |
| 服务层中文异常消息 | `AdbService`：「无法启动 adb（请确认 adb 在 PATH 中）」「adb start-server 退出码 N」「设备未连接：{serial}」。**apply 复核事实**：这三处位于 D7 精简后的遗留方法（`StartServerAsync`/`StreamShellAsync`/`FindDevice`），当前接口面（`ListOnlineDevicesAsync`/`StreamLogAsync`/`ClearLogAsync`）无调用方——**不可达，不属泄漏面**；本 change 不改其文案（避免夹带），如实记录 | 不处理；若后续复活取流路径，须走结构化类别（见 D2 备注） |
| 服务层失败直达状态栏 | 采集启动 catch-all：`StartCaptureAsync` 失败把 `error.Message` 原文作 `Status.CaptureFailed` 参数；导出器「取数失败：行区间取行不完整」固定原因 | catch-all 见 D2 收口规则；导出固定原因见 D2 键化 |
| 内部标识外露 | 装载失败把引擎 `CodeName` 原样拼入 `Error.LoadFailed` 模板；导出失败把 `RowExportResult.Error` 原文呈现；「未装载日志源」「统计功能需要支持聚合的查询句柄」内部异常消息经 `Export.OpenQueryFailed` / 统计失败路径直达状态栏 | 见 D4（映射 + 回退） |
| 异常消息透传通道 | 采集启动失败 catch-all：`StartCaptureAsync` 失败把 `error.Message` 原文作 `Status.CaptureFailed` 参数（含采集控制器守卫「采集已在进行中」与设备库异常） | 已知类别按 D2 结构化映射；未知异常回退通用失败文案，消息进诊断日志 |
| 开发者指引文案作参数 | `LogcoreUnavailableException`（找不到 logcore 原生库、依赖缺失、版本不匹配）的中文指引经 `Error.LogcoreMissing` 模板作参数呈现 | 异常结构化：路径与缺失原因作参数，指引文字进诊断日志；本地化模板只呈现「组件缺失」含义 |

## D2 服务层失败结构化

**apply 复核修正**：proposal 所列 `AdbService` 三处中文消息位于 D7 精简后的遗留方法（`StartServerAsync`/`StreamShellAsync`/`FindDevice`），当前接口面（`ListOnlineDevicesAsync`/`StreamLogAsync`/`ClearLogAsync`）对其无调用方——**不可达，不属泄漏面**，本 change 不改其文案（不夹带死代码清理）。真实的活通道是采集启动 catch-all，规则如下。

**catch-all 通道规则**：采集启动失败与采集停止失败的兜底 catch 不再把 `error.Message` 直接作状态栏参数——未知异常呈现通用失败文案，原始消息进诊断日志；已知类别走专用结构化异常类型按键映射（如后续复活取流路径须按此接入，序列号、退出码等环境事实作模板参数允许原样呈现）。理由：把「用户含义」与「技术细节」分层，宿主不需要解析异常句子。

`RowSetExporter` 的固定失败原因（取数失败：行区间取行不完整）改为固定原因键常量集合，结果结构携带键而非中文串；状态栏经 `Export.Failed` 模板按键呈现。非常规异常（I/O 等）的 `ex.Message` 保持原样作为参数——环境类消息不做翻译映射（proposal 非目标）。

**组件缺失通道**：`LogcoreUnavailableException` 的三类消息（找不到库 / 依赖缺失 / 导出缺失版本不匹配）改为携带路径与稳定原因类别，状态栏经 `Error.LogcoreMissing` 本地化模板呈现「组件缺失 + 路径」，cargo build 指引等开发者内容进诊断日志。

## D3 内部码映射与回退

- 引擎装载失败：维护已知码 → 本地化键的映射（沿既有 `Error.Load.*` 惯例，如 DLT 解码失败已有专键）；未登记码回退 `Error.LoadFailed` 通用模板，码名与参数写诊断日志。现 `CodeName` 直接拼模板的路径废除。
- 查询句柄不可用（未装载源、统计句柄缺聚合能力）：这两处内部异常是宿主自身状态问题，直接给专属本地化键（如 `Export.NoSourceLoaded`），不再把异常消息当参数透传。
- 未知解码警告码既有「记日志并忽略」路径不变。

## D4 键组织与双语断言

- 新键沿用既有前缀惯例：`Status.*`（采集/设备）、`Export.*`（导出）、`Error.*`（装载/查询失败）。
- 每个新键按 AGENTS §一.4 口径补双语断言：`LangScope.InZh` / `InEn` 各生成 + 断言一遍，防止「本地全绿 CI 必红」。
- 现有 `LocalizationService` 缺译回退机制不动。

## D5 测试口径

- 纯逻辑层（原因键常量、映射函数）直接单测；状态栏文案断言走 ViewModel + 假本地化表双语各一遍。
- 全量：`dotnet test`（Next.Tests + 主宿主受影响类），最终按 en-US 脚本口径跑一遍（无 Rust/MCP 改动，CI 同口径只涉 C#）。
