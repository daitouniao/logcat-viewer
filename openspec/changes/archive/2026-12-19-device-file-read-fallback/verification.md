# 验收记录：device-file-read-fallback

- 状态：实施完成，自动化验证全绿；GUI 人工验收（8 项）未执行，标注「未验证」
- 日期：2026-12-19
- 关联提交：待补（worktree 分支 `wt/device-file-read-fallback`，目标分支 `master`）
- 验收结论：待用户验收（6.2 未勾选 → 本 change 不进入归档）

## 1. 自动化验证（已完成）

| 项 | 结果 |
| --- | --- |
| `dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release` | **954 / 954 通过，0 失败，0 跳过**（master 基线 935 + 本 change 新增 19） |
| 新增单测文件 | `tests/logcat.Tests/TransferChannelPolicyTests.cs`：通道决策表（身份 × 方向 × 路径 × 流式可用性）、兜底候选顺序（第一个可用 / 跳过取第二个 / 全不可用）、失败分类与优先级、流式命令的逐参数形态、字节 → 百分比折算、失败文案、阶段编排 |
| 既有 `TransferStageTests` | 4 条保持通过（仍覆盖 Su 型 root 的设备端中转路径） |
| 本地化 | `LocTableTests` 30 / 30 通过（新增资源键中英齐备） |
| Rust 引擎 | 未改动；worktree 内 `cargo build` 产 debug dll 供 C# 集成测试加载（缺失时 57 条 IT 会因「缺少 logcore.dll」失败，非代码问题） |
| 用例数联动 | `docs/TESTING.md`（cs 面 935 → 954）与双 README 徽章 / 状态行 / 结构段同批更新 |

## 2. adb 通道层面（已由探针取证覆盖）

事实依据见 `openspec/notes/archive/2026-12-19-DEVICE-FILE-READ-FALLBACK-PROBE.md`：

| 能力 | 证据 |
| --- | --- |
| `exec-out` 流式读二进制保真 | E5 |
| `exec-in` 流式写字节一致（SHA256 相同） | E8 |
| exec 失败时退出码为 0、stderr 空、错误混进 stdout | E10 |
| shell 通道预检（`stat -c %s` / `test -w` / `mv`）可用 | E11 |
| Su 型与 Adbd 型 root 的 sync 身份分野 | E12 |
| `exec-out` / `exec-in` 必须逐参数传入 | E13 |

## 3. GUI 人工验收 8 项（未执行，标注「未验证」）

用户决定本轮不做 GUI 人工验收（2026-12-19），本 change 不进入归档；下表逐项标注状态与依据。

| # | 场景 | 状态 |
| --- | --- | --- |
| ① | 读——非 root + 可调试应用：run-as 下载受限路径文件成功且内容与设备端一致 | **未验证**（adb 通道层面已由探针 E5/E8 覆盖字节保真，GUI 接线未人工确认） |
| ② | 读——Su 型 root：受限路径下载仍走既有中转且成功 | **未验证**（既有中转链路已由 E4 取证为可用，改造后仍走该路径的断言由 `TransferStageTests` 覆盖） |
| ③ | 读——不可调试应用：提示「run-as 不可用、需要 root」 | **未验证**（失败分类文案由单测覆盖，GUI 展示未人工确认） |
| ④ | 读——大文件（≥ 100 MB）逐字节一致 | **未验证**（未准备 ≥100 MB 样本） |
| ⑤ | 写——非 root + 可调试应用：run-as 上传到应用私有目录成功且设备端大小与本机一致 | **未验证**（adb 通道层面已由探针 E8 覆盖 SHA256 一致，GUI 接线未人工确认） |
| ⑥ | 写——Su 型 root：受限路径上传仍走既有中转且成功 | **未验证**（既有中转链路已由 E4/E7 取证） |
| ⑦ | 写——目标不可写：分类报错且不留半成品 | **未验证**（失败分类与半成品清理由单测覆盖，GUI 展示未人工确认） |
| ⑧ | 读 / 写——Adbd 型 root（`adb root` 生效的模拟器或 userdebug 工程机）：受限路径直连同步通道成功且设备端无中转副本 | **未验证**：本机 4 台探针设备均为 production build（`adb root` 被拒 `adbd cannot run as root in production builds`），无 Adbd 型设备可实测（依据见探针笔记 E12 验证缺口）。需模拟器或 userdebug 工程机补验。 |

## 4. 不受影响的路径（结论）

- 截图（framebuffer 服务）与录屏（sync + `/sdcard` 直达）不经被改分支，行为不变。
- Su 型 root 的设备端中转编排与既有 `Pull` / `Push` 保持原样，仅新增 Adbd 型直连与非 root 流式两条分支。

## 5. README 核查结论（tasks 6.3 ①）

双 README 关于受限目录 / run-as 的条目（`/data/data` 等受限目录需 root 或 run-as、风险提示）与本 change 后行为一致，**无需修改**；本 change 仅联动测试用例数字（徽章 / 状态行 / 结构段）。
