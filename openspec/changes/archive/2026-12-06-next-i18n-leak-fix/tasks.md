# Tasks：next i18n 泄漏修正（A12）

- [x] 0. worktree 标识：分支 `wt/next-i18n-leak-fix`，路径 `D:/01.0.Code/C#/logcat-wt/next-i18n-leak-fix`（已建立，基于 master 9f443ef）
- [x] 1. 梳理泄漏点清单：按 design D1 分类逐处核对（主窗体状态机、设备采集服务、采集启动 catch-all、组件缺失路径、导出器、统计入口），把最终泄漏点清单写入本条备注，作为后续任务与验收核对表。**清单口径**：编程契约异常（页解码、源封装、列布局、存储根守卫等正常流程不可达的参数守卫）与诊断日志（启动维护、存储日志）不属泄漏面，不进清单；确认不透传的路径（标记控制层异常已被调用点捕获走本地化键）记一条即可。
  **最终清单（apply 复核）**：①硬编码中文参数 2 处（采集会话不可用、采集停止失败透传）；②导出固定原因 1 处（取数不完整）；③内部标识外露 3 处（装载失败 CodeName 拼模板、导出 result.Error 原文、未装载源 / 统计句柄内部异常消息）；④组件缺失 1 处（LogcoreUnavailableException 中文指引作参数）。**排除项**：AdbService 三处中文消息为遗留死代码不可达；MarkController 异常已被捕获走 Mark.Failed；编程契约异常正常流程不可达；AppLifecycle / StartupLog / NextSettingsStore 为诊断日志
- [x] 2. 硬编码中文参数键化：新增采集会话不可用等专属状态键（中英双语译文），替换以中文作模板参数的状态调用；补双语断言测试
- [x] 3. 导出失败原因键化：固定失败原因改为原因键集合，状态栏按键呈现、未知原因回退通用文案；补单测与双语断言
- [x] 4. 采集启动 / 停止失败 catch-all 收口：未知异常改通用文案 + 诊断日志（`Status.CaptureFailedGeneric` / `Status.CaptureStopFailed`）；**复核结论**：proposal 所列 AdbService 三处中文消息为 D7 精简后遗留死代码（`StartServerAsync`/`StreamShellAsync`/`FindDevice` 无调用方），不可达不属泄漏面，未改文案；补单测与双语断言
- [x] 5. 内部标识不呈现：装载失败已知码映射本地化键、未知码回退通用模板（码名进诊断日志）；查询句柄不可用（未装载源 / 统计句柄缺聚合）改专属本地化键；logcore 组件缺失异常结构化（路径作参数、指引进诊断日志）；补单测与双语断言
- [x] 6. 全量测试：**Next.Tests 545/545（Release dll，wt 内默认区域）**；**主宿主 logcat.Tests en-US 口径 932/932（Release，wt 内）**。无 Rust/MCP 改动，不涉及引擎与 mcp 部署
- [x] 7. 核对对外描述面：README 双语能力描述（Help → Language）与行为一致，本 change 只修泄漏不改功能面，无需随改；next 宿主未单独入 README 功能清单，无漂移
- [x] 8. wt 合入目标分支：`git merge wt/next-i18n-leak-fix` 已合入 `master`（零冲突）；合入后主树 Next.Tests 564 条，555 过 + 9 条为已知沙箱「删工作区目录」类（wt 内同码 545/545 全绿交叉印证，无回归）
