# Proposal

## Why

旧查看器设备文件面板在**非 root 设备**上能列出 `/data/data/<包名>/` 里的文件（run-as 模式），但一按"下载到本机"就必失败；同一场景下**上传到受限目录也必失败**。探针取证（`openspec/notes/2026-12-19-DEVICE-FILE-READ-FALLBACK-PROBE.md`）确认根因**不在本机临时目录权限**，而在设备端中转机制对非 root 设备不成立：

- `adb pull` 的 sync 服务恒以 shell 身份运行，设备是否有 root 都无法直读 `/data/data/**`（实测四台设备一致）；
- 现有读写通道把受限路径先 `cp` 到设备端中转目录再经 sync 搬运。root 模式的中转目录 `/data/local/tmp` 实测可用；但 **run-as 模式的中转目录 `/sdcard/Download` 在 Android 10+ 对应用身份直接 `Permission denied`（分区存储）**，同一操作在 Android 8.1 上成功 → 该方案在非 root 设备上是版本相关的系统性失效；
- 更关键的是：即使中转文件由 shell 写成功，**收尾步骤需要应用身份去读它**（`cp <中转文件> <目标>`），而 run-as 身份在 Android 10+ 上连读 `/sdcard` 都被拒 → 上传方向同样 100% 失败。

结果是：非 root 设备上的应用私有数据"看得到、进不去也拿不走"，且失败只有一句笼统的"无法读取 xxx"。

## What Changes

- **按身份分流的传输策略**（本刀的核心）：
  - **Adbd 型 root**（`adb root` 生效：模拟器 / userdebug 工程机）：adbd 本身 uid=0，sync 也是 root → 受限路径**直接走同步 pull/push，不做设备端中转**（现状在 Adbd 型上多做的中转属冗余，顺带省掉一次设备端写入、一次 chmod 与一次清理）；直连写入的落点属主仍按目标目录属主改回，保持与既有中转路径一致的落点结果。
  - **Su 型 root**（Magisk 等绝大多数 root 手机）：`su` 只提升 shell 命令权限，adb 的 sync 服务恒以 adbd 的 shell 身份运行 → 受限路径**维持现状**——「设备端中转（`/data/local/tmp`）+ sync pull/push」。该链路已实测稳定可用。
  - **非 root 设备（run-as 模式）**：受限路径的读写**以流式通道为首选**——读为 `adb exec-out` + 应用身份取字节，写为 `adb exec-in` + 应用身份灌字节，均**不经任何设备端中转目录**（实测：读 8.7 MB APK 字节无损；写 5000 字节进应用私有目录 SHA-256 一致）。
  - **无任何提权模式**：不盲试直连，直接按失败类别给出明确说明与引导（需 root 或 run-as）。
- **极端环境的代码级兜底**：当设备环境不支持流式通道时，非 root 路径依次尝试以 `/data/local/tmp`、`/sdcard/Download` 作为中转目录完成传输。**兜底目录由代码固定，不提供任何用户配置项**（现有「中转目录」输入项随本刀移除）。
- **流式通道的失败判定改为「预检 + 校验」**：`exec-out` / `exec-in` 的设备端错误文本会混入数据流、且退出码不传递（实测：读失败时退出码为 0、stdout 里是 `cat: ... No such file or directory`），因此改为——先用 shell 通道做一次**预检**（取文件大小 / 判定可写性，并把失败原因分类），再走流式通道搬字节，收/写完后**按字节数校验**，不一致即判失败并清理半成品。
- 失败分类为四类并分别给用户可行动的说明：设备权限不足（需 root 或 run-as）、应用不可调试（run-as 不可用）、文件不存在、设备端读写失败；分类依据来自预检阶段的设备端输出文本（该命令的输出即待解析文本，stderr 是否合并无妨）。**适用范围为流式路径**；Su 型 root 走既有中转，其失败文案维持现状不变。文案走资源键、随界面语言切换。
- 流式通道**只上报字节数**，不自行折算百分比；整体百分比沿用既有传输折算模型，分母统一取**列表已知的文件大小**，列表大小不可知时该文件按不确定态处理。
- 传输中止（异常发生或窗口关闭）时结束底层传输进程；**本刀不新增用户可见的传输取消入口**。
- 流式通道的能力做**功能探测**（不解析 `adb help`——本机 help 并未列出 `exec-in` / `exec-out`）：不支持即进入代码级兜底中转；兜底亦不可行时明确失败。
- run-as 对话框的「中转目录」输入项与设置键**移除**（兜底目录由代码固定，不再需要用户配置）；相关说明文案同步改写。
- 规范：在 `uicore/device-file-transfer` 修改"非字节阶段以不确定态呈现"，追加"受限路径读写的通道选择按身份分流""流式不可用时的固定候选目录兜底""流式传输的字节保真与失败判定""流式传输失败的分类与引导"四组需求。

**范围外（out of scope）：**

- Su 型 root 的受限路径传输行为：维持现状（sync 中转），其通道选择与失败文案不变。
- 用户主动取消传输的入口：产品当前没有传输取消入口（`CancelLoading` 属目录列举），新增入口属独立 UI 交互改动，另立。
- 目录打包下载：现状已按 `find -type f` 展开为文件逐个下载（探针确认 `cp` 目录失败并非产品路径），本刀不改此形态。
- 目录列举阶段的失败文案：列举失败仍沿用现有「无法访问 xxx，权限不足或目录不存在」。
- root 检测逻辑、run-as 包名收藏：本刀不改动这两处。
- 新壳 `logcat-next`：无设备文件面板，不涉及。
- 设备侧代理（file proxy）通道：与本刀无关。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `uicore/device-file-transfer`: 修改"非字节阶段以不确定态呈现"（纳入流式通道的分母不可得情形），追加"受限路径读写的通道选择按身份分流""流式不可用时的固定候选目录兜底""流式传输的字节保真与失败判定""流式传输失败的分类与引导"四组需求；既有进度、互斥、文案与刷新契约不变。

## Impact

- **代码**：
  - `logcat-uicore/Services/AdbManager.cs`：新增流式读入口（`exec-out` → stdout 的 `BaseStream` 直写目标流、上报已写字节数、中止时结束进程树）与流式写入口（`exec-in` → stdin 喂入本机字节）；新增流式通道能力探测（按设备缓存）。既有 `Pull` / `Push`（sync 通道）保持不变，root 路径继续使用。
  - `logcat-uicore/Controls/DeviceFilePane.cs`：**非 root（run-as）路径**改为流式优先 + 代码级兜底中转；**Adbd 型 root 路径**改为直连同步通道（去掉设备端中转，写入仍保留属主改回）；**Su 型 root 路径**的既有中转逻辑不动；预检（取大小 / 判定可写性）、失败分类、字节数校验与半成品清理接线。
  - `logcat-uicore/Forms/FileBrowserDialog.cs`：既有 `TransferReporter` 折算接线（分母取列表已知大小，列表不可知时该文件走不确定态）。
  - `logcat-uicore/Forms/RunAsDialog.cs`：**移除**中转目录输入项与相关说明文案（中英双语）。
  - `logcat-uicore/Services/AndToolsSettings.cs`：不再读取 `LastRunAsRelayDir`（设置文件格式不变，旧键留在文件里不影响）。
  - `logcat-uicore/Services/LocTable*.cs`：新增四类失败说明与引导文案。
- **依赖**：无新增依赖，不触碰 `crates/` 与 `mcp/`。
- **测试**：`tests/logcat.Tests` 新增通道决策表纯逻辑、预检与分类、字节校验与半成品清理、兜底顺序等用例；`docs/TESTING.md` 用例数随之联动。真机链路需人工验收（CI 无设备）。
- **规范**：修改 `uicore/device-file-transfer`。
- **对外描述面核查**：README 中英两版含受限目录与 run-as 模式的条目，需与本 change 后的行为核对；README 属活文档，功能性文案随打 tag 更新，本 change 不改，核查结论记入验收记录。
- **不影响**：Su 型 root 的既有传输行为、采集链路、截图与录屏（走 framebuffer 服务与 sync 直达路径）、引擎调用面、设置文件既有键的格式、引擎与 MCP 行为。
