# Proposal

## Why

日志抓取的常态产物是压缩文件：`logcat -d | gzip` 的 `.gz`、内核日志压缩包、整目录打包的 `.tar.gz`、bugreport 的 `.zip`。当前打开链路只认裸文件——压缩魔数命不中 DLT 判定，文本嗅探必判非文本，一律按二进制拒收，用户只能先手动解压再打开。导出侧已支持 gzip 输出，「能写压缩不能读压缩」是不对称的能力缺口。

## What Changes

- core 获取链新增压缩源识别：按魔数（先于 DLT 判定与文本嗅探）识别 gzip / zip / tar.gz / 7z 四类压缩源，未命中魔数时原判定链不变。
- 压缩流源（gzip、单 entry 场景）以流式解压 Reader 接入既有装载管线，解析、索引、sidecar、标记、导出零改动复用；内层内容按既有文本嗅探与 DLT 判定走（压缩的 DLT 文件免费获得支持）。
- 容器源（zip / tar.gz / 7z）新增 entry 列举与选择，按列举形态分两类：目录列举型（zip、7z）在 plan 返回完整清单；流式列举型（tar.gz，无容器目录）由后台列举任务渐进上报清单，plan 即时返回不阻塞。entry 选择作为 open 请求的可选字段下发。
- 新增 entry 列举与时间范围扫描：各 entry 的清单项（流式列举型）与时间段由后台任务渐进上报（可取消），供宿主在选择列表中展示；无时间戳的 entry 如实标注不可用；commit 受理后扫描任务自动终止。
- entry 相关拒收（多 entry 未选择、entry 不存在、加密、不支持压缩方法、嵌套压缩 entry）以独立错误码族拒绝，不复用格式不支持码；经代理暂存副本获取的压缩源与直读行为一致；容器内嵌套压缩文件（如 bugreport 内的 .gz entry）明确拒收不递归展开。
- 压缩源身份按压缩文件字节 + 所选 entry 计算，sidecar 缓存、标记持久化、外部变更整份重载（F5）语义随之兼容。
- 新增 ABI 能力位（三态守卫，沿 encodingOverride / exportFormats 先例）；旧引擎 dll 对压缩文件维持「按二进制拒收」的自洽行为。
- 新增依赖：zip、tar、sevenz-rust，均为纯 Rust 实现，不引入 C 编译链。

## Capabilities

### New Capabilities

- `logcore/compressed-open`：压缩源与容器源的行为契约——魔数识别优先级、流式解压装载、容器 entry 列举与选择、entry 时间范围扫描的渐进上报与取消、压缩源身份与缓存口径、各类拒收形态（加密 entry、损坏压缩流、多 entry 未选择、不支持的成员格式）。
- `next/compressed-entry-select`：next 宿主对压缩源的表现契约——打开入口的扩展名放行、容器 entry 选择对话框（清单即时显示、时间范围渐进填充）、能力缺失时的降级行为。

### Modified Capabilities

- `logcore/source-acquire`：「不支持的格式拒绝」的格式判定链扩展——压缩/容器魔数判定置于 DLT 魔数与文本嗅探之前，命中压缩魔数的源不再按二进制拒收，转入压缩源行为；未命中时原判定链与 UNSUPPORTED_FORMAT 行为不变。

## Impact

- **Rust core**：`crates/core`（源获取、格式判定、装载管线入口）、`crates/cabi`（open 请求字段、能力位表、扫描事件导出）。
- **公开 API**：open 请求新增可选 entry 字段；plan 结果新增容器类别、entry 清单与扫描句柄；新增扫描事件轮询入口。未知字段拒绝先例不变。
- **next 宿主**：打开对话框与拖拽入口的扩展名、entry 选择对话框、能力守卫。
- **依赖**：core 新增 zip / tar / sevenz-rust（纯 Rust）；零 C 依赖。
- **MCP**：本 change 不改 MCP 工具面；多 entry 容器在 commit 未带 entry 时按 entry 专属错误码明确拒收，MCP 宿主行为自洽（新错误码按通用错误透出），entry 透传留后续。
- **对外描述面同步核查**：两 README 的功能/格式说明、next 打开对话框文案、能力位相关测试断言须同步更新，防描述漂移。
- **非目标（out of scope）**：zstd / xz / bz2 / 裸 `.tar`；压缩嵌套（如 gz 内再套 zip）；加密 entry 解密；扫描结果跨会话缓存；MCP entry 透传；老 WinForms 查看器（viewer）的压缩入口。
