# 文件代理接入 next 与 MCP 的落点盘点（UI A13 / MCP C9）

- 状态：待评审（探索结论，不含实施）；按 master @ `f13eb28` 核实
- 日期：2026-12-07
- 关联：`2026-12-06-NEXT-ALIGNMENT-GAP.md`（Q3 拍板、A13 登记）、`2026-12-06-MCP-CAPABILITY-BACKLOG.md`（C9 登记）、spec `viewer/fileproxy`（旧壳行为契约，作需求书）、spec `logcore/source-acquire`（引擎路由语义）、`sample/fileproxy`（协议与配置指南）
- 验收结论：不适用（只做落点盘点与决策记录，不实施）

> 口径：以当前工作树 master 代码为事实来源，逐项核对旧壳、core 引擎、next、MCP 四处的文件代理实现面与输入/输出契约。本文不替代任何 change：实施按用户决策走**单一 change 覆盖 UI + MCP + core（如需）**。

## 0 决策记录（2026-12-07 用户拍板）

- **需要文件代理**（差距笔记 Q3 按乙落地并扩展）。
- **UI 入口**：next 新增设置菜单，文件代理作为其子菜单项。
- **MCP 复用 UI 的设置**：MCP 接入文件代理时，代理配置读取 UI 写入的设置存储，MCP 不自建设置面。
- **单 change 交付**：UI、MCP、core（若需修改）全部并入同一个 change，不拆分。

## 1 现状事实（四处实现面）

| 宿主 | 现状 | 依据 |
| --- | --- | --- |
| 旧壳 WinForms | 完整落地、已 spec 化（`viewer/fileproxy` 约 370 行 20+ 场景）：三态模式、协议客户端、spool 编排、设置对话框、进度映射、渠道状态区、错误分类 | `logcat-viewer/Services/FileProxy*`（约 1250 行）+ `Forms/FileProxyDialog.cs` |
| core 引擎（Rust） | 完整落地：`proxy.rs`（协议 v1 客户端 + 连接/拉起/单飞 + 错误分类）、`source.rs` `Route::ProxySpool`（租约、spool 目录、描述符语义、`Stage::Spooling` 带 total 逐块 `advance(n)`）；CLI 已消费；**C ABI/JSON 请求面已通** | `crates/core/src/proxy.rs`、`source.rs`、`route.rs` |
| next（Avalonia） | 未接。`LogFileLoader.BuildRequest` 已传 `mode:"Auto"` + proxy 节假值（满足必填形状）；`LogcorePlan(Route, EstimatedSize)`、`LogcoreProgress(Stage, Value, Total)`、descriptor 渠道轴、三个代理错误码映射均已封装 | `Next.App/Services/LogFileLoader.cs`、`Next.Interop/LogcoreModels.cs` |
| MCP（Node） | 未接。`manager.ts` plan 请求形状镜像 C# loader（`mode:'Auto'` + proxy 占位），同样存在假代理问题 | `mcp/src/docs/manager.ts` |

**结论：引擎零改动（除非实施中发现 ABI 缺口），接入是纯宿主件。**

## 2 现存问题（实施时顺带修，change 内显式声明为行为修正）

next 与 MCP 的 plan 请求均硬编码 `mode:"Auto"` + 假代理（不存在的 launchFile）：任何不可直读或判非文本的文件都会先试连 200ms、再拉起失败，报误导文案「文件代理不可用」；同时偏离旧壳 spec「模式默认 SHALL 为关闭」。接入真实设置后（默认 Off）自然消掉。

## 3 next 实施清单（A13）

| # | 内容 | 说明 | 成本 |
| --- | --- | --- | --- |
| 1 | 设置存储 + `BuildRequest` 接线 | `NextSettingsService` 加键（mode / pipeName / launchFile / launchArgs / launchTimeoutMs），`BuildRequest` 改读设置，**默认 Off**；Off 时仍传 proxy 必填形状（值不生效） | 小 |
| 2 | 设置菜单 → 文件代理子菜单 → 设置对话框 | 三态模式 + 手动代理（管道名）+ 自动拉起（exe + `{pipe}` 参数模板 + 超时）+ 命令行预览；管道名校验（非空、无路径分隔符、≤256）与命令构造判据照 `viewer/fileproxy` spec | 中 |
| 3 | 渠道状态区 | 状态栏渠道段：直接读 / 文件代理读 / 采集 三态互斥、空态占位不隐藏、随语言切换；输入 = descriptor 渠道轴（与既有编码段同构） | 小 |
| 4 | 拉取进度映射 | Spooling 占总进度 0–50%、Indexing 50–100%；追逐态（实收超预计）驻留 50% 改显已接收字节数；文案「正在经文件代理读取」 | 小-中 |
| 5 | 超大文件确认 | plan 后 `EstimatedSize ≥ 1GB` → commit 前确认（沿旧壳阈值，写死不进设置） | 小 |
| 6 | 错误文案拆分 | 现三码统一「文件代理不可用」；按 `viewer/fileproxy`「失败分类与错误消息」拆：未连接（引导配置/手动启动）、拉起失败、超时、断连、协议不符；Off 模式直读失败报直读错误 | 小 |
| 7 | 诊断留痕 | 转代理决策与拉取结果写 StartupLog | 小 |
| 8 | 测试 | 单测：请求注入三态 × 配置、管道名校验、命令构造、进度映射、确认门控、错误映射；IT：`logcore-test-proxy` 或移植 C# `FakeProxyServer` | 小-中 |

## 4 MCP 实施清单（C9）

- `list` 打开请求透传用户设置（mode + proxy 节真实值），不可直读/非文本文件按引擎判定走 ProxySpool；行为契约不变（descriptor 渠道轴已由引擎给出）。
- **设置文件发现机制待 design**：next 设置在持久化根下 `next-settings.json`（应用目录优先 → 用户应用数据目录 `logcat-next` 兜底，`StorageRootResolver` 决定）。MCP 进程不在 next 安装目录内，需约定发现方式——候选：env/config 指定设置文件路径；或设置共享固定位置（如用户应用数据目录）。design.md 拍板。
- 顺带修 `manager.ts` 假代理问题（与 C# 同源）。
- MCP 不做代理设置 UI；错误文案按 MCP 既有错误映射口径。
- 部署沿 AGENTS §2.7：wt 合入后同步 `D:\06.install\LogcatUse\logcat-mcp` 并冒烟。

## 5 待 design 拍板问题（进 change design.md，不在笔记层裁决）

1. MCP 设置文件发现方式（env/config 指定 vs 共享固定位置 vs 两者兜底）。
2. next 设置对话框交互细节（子菜单项命名、对话框布局、双语）。
3. 引擎侧若有缺口（如进度事件粒度、plan 大小在追逐态的更新语义），在 same change 内补 spec delta 与实现。

## 6 交叉引用

- 差距与登记：`2026-12-06-NEXT-ALIGNMENT-GAP.md`（A13、Q3）、`2026-12-06-MCP-CAPABILITY-BACKLOG.md`（C9）
- 行为契约（需求书）：`openspec/specs/viewer/fileproxy/spec.md`
- 引擎语义：`openspec/specs/logcore/source-acquire/spec.md`
