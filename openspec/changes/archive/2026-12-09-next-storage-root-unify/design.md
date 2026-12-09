# Design

## Context

现状与动机见 proposal.md。关键实现事实（探索已核实）：

- 目录决策点唯一：`Next.App/Storage/StorageRootResolver.cs`——候选 = 应用所在目录（`AppContext.BaseDirectory`）→ `%LOCALAPPDATA%\<应用子目录>` → 仅会话内（`%TEMP%\<应用子目录>`）。
- 可写探测：`Next.App/Storage/StorageProbe.cs` 的 `IDirectoryProbe.CanWrite` 返回纯布尔，「建目录 + 写探针文件 + 删，任何异常视为不可写」，失败原因丢失。
- 仅会话内语义已存在：`StorageRoots` 根为 null 时设置/日志路径为 null（`StartupLog` 静默丢弃），缓存退 `<临时目录>/sidecar`，临时产物退传入临时目录。
- Rust core 无自选目录，全部临时产物在宿主传入的 temp 下，本 change 不涉及 core 改动。
- 明示可复用的既有模式：主窗口状态栏（message-filter 已有状态栏计数区先例）、本地化文案（`Next.App/Assets/Strings.zh-CN.json` / `Strings.en.json` + `LocalizationService`）、诊断日志（`StartupLog` 追加写）。

## Goals / Non-Goals

**Goals:**

- 持久化根唯一候选 = 应用所在目录；不可写直接降级仅会话内，不再经过用户应用数据目录。
- 降级明示：界面提示 + 探测失败原因摘要；可写时诊断日志记录根路径。
- 探测接口能带出失败原因，供明示使用。

**Non-Goals:**

- 不迁移 `%LOCALAPPDATA%` 存量数据（理由见 D5）。
- 不改 core 侧临时产物命名、回收、dtdiag 诊断文件行为。
- 不改设置 schema、缓存布局、维护回收。
- 不改主仓 WinForms 与 MCP 宿主。

## Decisions

**D1 候选列表删减（删用户应用数据目录候选）**
`StorageRootResolver.DefaultCandidates` 只返回应用所在目录一个候选；解析流程变为「探测应用目录 → 可写即根；不可写即仅会话内」。`DefaultTempDirectory`（`%TEMP%\<应用子目录>`）不变，作为仅会话内的临时落点。
备选：保留用户目录候选但调整顺序——否决：保留即意味着继续静默散落，违背本 change 的目的。

**D2 探测接口带出失败原因**
`IDirectoryProbe` 的 `CanWrite(string): bool` 改为返回携带原因的结果（如 `Probe(string): DirectoryProbeResult`，含 `Writable` 布尔与 `Reason` 摘要）。原因口径：捕获异常的**异常类型 + 消息摘要**（如 `UnauthorizedAccessException` 呈现为权限拒绝、`IOException` 等呈现为写入失败及消息），不承诺识别杀软等具体拦截者，只如实呈现异常信息。
理由：明示契约要求「原因摘要可辨识」，纯布尔接口无法满足；一次探测同时取回结果与原因，避免二次探测的竞争。测试桩（现有 `IDirectoryProbe` 实现）同步改签名。
备选：`CanWrite` 不动、失败后单独跑诊断——否决：两次探测结果可能不一致。

**D3 明示通道 = 主窗口状态栏提示**
启动装配完成根解析后：可写 → 正常启动，诊断日志记录根路径；不可写 → 状态栏显示本地化文案「应用所在目录不可写，本次运行为会话内模式：<原因摘要>」。
文案进 `Strings.zh-CN.json` / `Strings.en.json` 双语资源，随语言切换刷新（沿用现有 `Loc`/`LocalizationService` 通知模式）。仅会话内时诊断日志不落盘（`LogPath` 为 null），故该情形明示只走界面，与 delta 契约一致。
备选：启动弹窗——否决：打断且与「MUST NOT 阻断启动」冲突；标题栏常驻后缀——否决：侵入标题语义、窗口标题已有版本等既有内容。

**D4 根路径日志记录的位置与形态**
根解析完成后、启动装配内写一条诊断日志（级别 INFO），内容含解析出的根路径与会话内与否。可写时用户报障可直接从 `next-startup.log` 首部拿到根路径；这是本次排障痛点的直接对账。仅会话内时该记录自然不落盘，靠 D3 界面通道兜底。

**D5 不迁移存量 `%LOCALAPPDATA%` 数据**
曾回退的用户不再读旧位置：设置回默认值（与「无设置」既有语义一致）、缓存按契约本就可失效重建、旧目录内容保留不动（不删不搬）。
理由：迁移是一次性复杂度（路径拼接、版本校验、失败回退）换低频收益（仅「曾部署在不可写目录」的用户受影响）；且旧缓存按契约本就允许随时删除。旧目录保留不删，用户可手动找回设置文件。

**D6 探测时机与频率**
维持现状：启动时解析一次、本次运行不变（既有契约保留，delta 已含「解析结果运行期不变」场景）。不做运行期重探测。

## Risks / Trade-offs

- [部署在 Program Files 等受保护目录的用户：设置从「落用户目录」退化为「仅会话内不保留」] → 有意取舍（绿色部署为主场景，proposal 已声明）；界面明示让用户当场知道原因，可自行换到可写目录。
- [杀软/策略拦截探针文件导致误判不可写] → D2 的原因摘要如实呈现异常信息，用户可辨识「exe 目录其实可写但被拦截」的情形；比现状（静默回退、原因丢失）可诊断性更好。
- [状态栏明示与既有状态栏消息（过滤计数等）挤占同一区域] → 降级提示为启动期一次性设置，使用独立提示槽位或最低优先级，具体落位在 tasks 实施时对齐主窗口状态栏结构；不覆盖过滤计数等高频信息。
- [测试桩签名变更波及既有用例] → D2 同步改全部 `IDirectoryProbe` 测试实现；属机械替换，无行为风险。

## Migration Plan

无数据迁移（D5）。回滚 = revert 提交，恢复三候选行为；旧 `%LOCALAPPDATA%` 数据未被删除或改写，回滚后可继续使用。

## Open Questions

（无）
