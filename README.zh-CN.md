# logcat

[![Version: V0.2.0](https://img.shields.io/badge/version-V0.2.0-green)](Directory.Build.props)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows-lightgrey)](#环境要求)
[![CI](https://github.com/daitouniao/logcat-viewer/actions/workflows/ci.yml/badge.svg)](https://github.com/daitouniao/logcat-viewer/actions/workflows/ci.yml)
[![Tests: 3,868 passing](https://img.shields.io/badge/tests-3%2C868%20passing-green)](docs/TESTING.md)
[![Coverage: core 94.66%](https://img.shields.io/badge/coverage-core%2094.66%25%20lines-blue)](docs/TESTING.md)
[![Coverage: legacy C# 94.26%](https://img.shields.io/badge/coverage-legacy%20C%23%2094.26%25%20lines-blue)](docs/TESTING.md)

Windows 上的 Android 日志（logcat）工具集。**一个仓库、一条 Rust 引擎、两个主推交付面**：

| 交付面 | 是什么 | 形态 |
| --- | --- | --- |
| **`logcat-next/`** | 桌面客户端（**主推**） | Avalonia + Rust 引擎，`Next.App.exe` |
| **`mcp/`** | MCP 服务端（**主推**） | Node / TypeScript，stdio 传输，供 AI 编码助手直接查日志 |
| `crates/` | 两者共用的引擎 | Rust workspace，产出 `logcore.dll`（C ABI + JSON） |
| `logcat-viewer/` + `logcat-uicore/` + `logcat-android-tools/` | 旧版 WinForms 双 exe（`logcat.exe` + `logcat-andtools.exe`） | **已停止维护**，代码与发行版保留，不再接新功能 |

界面**中英双语**，next 里 `语言 → 简体中文 / English` 运行时即时切换。

[English](README.md) | **简体中文**

项目地址：

- Gitee（主仓库）：<https://gitee.com/dyugao/logcat-viewer>
- GitHub（镜像）：<https://github.com/daitouniao/logcat-viewer>
- GitCode（镜像）：<https://gitcode.com/gcw_WDXl5paK/logcat-viewer>

> 镜像仓库（GitHub / GitCode）的更新会稍慢于主仓库——提交与 Release 同步到镜像有延迟，最新内容以 Gitee 为准。

> 当前版本 **V0.2.0**。.NET 侧版本号以 [Directory.Build.props](Directory.Build.props) 的 `<Version>` 为唯一来源（next 客户端与旧版工程一并继承）；MCP 服务端在自己的 `package.json` 里独立记版本。

## 交付线与现状

| 交付线 | 状态 | 说明 |
| --- | --- | --- |
| `logcat-next/` 桌面客户端 | **主推，活跃开发** | 接 Rust 引擎，新功能只进这里 |
| `mcp/` MCP 服务端 | **主推，活跃开发** | 与桌面端共用引擎，工具面按日志排查闭环推进 |
| `crates/` 引擎（logcore） | 活跃开发 | 解析 / 索引 / 过滤 / 崩溃 / 导出 / 目录扫描 / 压缩容器 / 代理编排 |
| 旧版 WinForms 双 exe | **冻结** | 不再新增功能，不再做常规维护；仅保留可运行的发行版与源码 |

新功能、行为修正与规范（`openspec/specs/`）的落点都是 **next 与 mcp**。旧版双 exe 的能力清单在本文件末尾单列一节，仅供查阅，不再作为项目介绍的主体。

## logcat-next：桌面客户端

基于 Avalonia（.NET 10）+ Rust 引擎。日志正文留在磁盘、引擎侧放列式索引与派生缓存，宿主按页取数——千万行级文件也能稳定滚动，不必等整份索引建完才上屏。

### 打开与浏览

- **打开**：`文件 → 打开文件…`（也可指定编码：自动 / UTF-8 / GBK / UTF-16 LE / UTF-16 BE）
- **渐进加载**：分块扫描建索引，边扫边上屏；进度可取消，状态栏显示进度与阶段
- **重新加载**：`F5` 或菜单「重新加载当前文件」，外部追加后可刷新视图
- **最近打开**：菜单按显示宽度省略长路径，可直接跳回
- **完整记录**：行右键「查看完整记录」，多行记录（堆栈等）合并展示，崩溃记录带崩溃段落
- **虚拟行号 + 按页取数**：滚动只取可见区，帧率与文件大小解耦

### 格式与容器

| 类别 | 覆盖 |
| --- | --- |
| 文本格式 | `threadtime` / `time` / `long` / `brief` / `tag` / `ymd`，自动识别 |
| DLT | 二进制 DLT 按文件头魔数识别，列按 descriptor 动态声明（ECU / Session / MCnt / Noar / Type / Subtype / APID / CTID 等）；也能读 DLT 导出的文本 |
| 压缩容器 | gzip（含多成员拼接）、zip、7z、tar.gz；多 entry 容器先选 entry 再打开 |
| 级别配色 | V/D/I/W/E/F/A 分色 |

### 过滤

- **级别**：V/D/I/W/E/F/A 自由勾选
- **Tag / Message / 其它列**：空格分隔多关键词，`or` / `and` 组合、区分大小写、排除模式；多个列条件可同时生效（跨列联合）
- **PID / TID / 分钟**：多值输入，PID/TID 可排除
- **DLT 列**：ECU / Session / MCnt / Noar / Type / Subtype / APID / CTID 各自可筛
- **时间区间**：按 `MM-DD HH:MM:SS` 起止时刻过滤；**崩溃类别**：按崩溃种类筛（含采集期禁用口径）
- **仅看标记**：只看被标记的行
- **自动生效**：输入停顿后自动刷新；命中计数与耗时显示在状态栏
- **过滤收藏**：Tag 与 Message 分别收藏，一键复用
- **按格式记忆**：切换格式（Logcat / DLT）各自保留一套过滤状态

### 标记、选择与导出

- `M` 标记/取消标记当前行，`F2` / `Shift+F2` 在标记间跳转，「清除全部标记」一次清空
- 多段选择；`Ctrl+C` 与右键「复制」同一入口——Logcat 源原样复制源文本，DLT 源按可见列拼装
- 行右键直接「按此 tag / PID / TID 过滤」、标记、查看完整记录
- **三种导出**：标记行、选择行、当前过滤结果集；结果集导出可再选**格式（文本 / CSV / JSON）、导出列与 gzip 压缩**；都带进度与取消，写盘走临时文件原子替换

### 采集（ADB）

工具栏：开始采集 / 停止 / 清空日志 / 跟随 / 重试恢复，另可「另存为…」把本次采集落盘。

- 设备下拉与刷新；采集流式写入本地临时文件并增量同步到视图
- 采集期过滤实时生效；停止后原位提升为普通文档；掉线可重试
- 清空为「丢弃本次内容 + 清空设备日志缓冲 + 重新采集」（有确认框）

### 目录时间轴与目录工作区

非模态「目录时间轴」窗口（`文件 → 目录时间轴…`）：选一个目录，递归扫描其中全部日志文件——纯文本、DLT、gzip 与 zip / 7z / tar.gz 容器——**不装载文件**就给出各自的时间覆盖范围。文件平铺呈现（相对路径区分子目录），按起始时间排序，容器可展开到 entry 级。

- 每个文件可「直接打开」或「按起始 / 末尾时刻打开并跳转」（跳到首个不早于该时刻的行，越界钳制首末行）
- 每个文件的过滤条件与滚动位置按目录即时落盘；`Ctrl+Tab` / `Ctrl+Shift+Tab` 在目录内按最近使用循环切换，跨会话恢复
- 标记由引擎按文件保留

### 统计与崩溃

`文件 → 统计与崩溃…`：对**全量文档**或**当前过滤结果**做统计。

- 分布：按级别 / Tag / PID / 分钟聚合并列出计数（超限截断并提示）
- 崩溃事件：按类别列出，可筛类别、点击跳转定位；不在当前结果集内的行会明确提示

### 界面与体验

- **主题**：浅色 / 深色 / 跟随系统
- **字号**：9–14 可选，日志区即时生效
- **双语**：中英运行时切换，无需重启；译文按目录随程序分发
- **列宽**：按格式分别记忆；DLT 源可在表头右键勾选隐藏列（同样按格式记忆）
- **窗口几何**：关窗记录位置 / 大小 / 最大化，下次启动校验后恢复（屏幕不在则回退默认布局）
- **文件代理**：设置里可配置代理模式（关闭 / 自动 / 开启）、管道名与启动命令，用于读取被独占锁住或直读失败的文件
- **状态栏**：装载渠道（本地直读 / 文件代理 / ADB 采集）、命中计数与耗时
- **可移植落位**：设置、缓存、临时产物都留在应用所在目录（见「数据存储」）

## logcat-mcp：给 AI 助手的日志接口

独立的 MCP 服务端（Node ≥ 22.6，TypeScript），走 **stdio** 传输，标准输出只写协议消息、诊断走标准错误。数据面经 koffi 调真实引擎 `logcore.dll`——和桌面端同一套解析与索引，不是另写一份 grep。

### 工具清单

| 工具 | 作用 |
| --- | --- |
| `info` | 自述：服务端 / 协议 / 契约版本、能力集、引擎运行时（可用性、ABI、版本、库路径）与缓存占用；调用不触发引擎加载 |
| `list` | 打开日志文件并列出会话内驻留的文档（带 `active` 标记） |
| `search` | 按列条件检索（级别 / tag / message / PID / TID / 时间等），文本可用子串或正则，支持区分大小写与排除；返回命中数等摘要 |
| `rows` | 按行号区间取行；带过滤条件时只对命中行集分页，并给出 `hitCount` |
| `context` | 取某条命中前后的上下文 |
| `export` | 起一个导出作业（进度可查、可取消） |
| `marks` | 读 / 写标记与标记间导航；写入返回**实际变更行数** |
| `crashes` | 崩溃 / ANR / native fault 事件列表与类别口径 |
| `summarize` | 统计汇总（级别、tag、进程、时间分布等） |
| `close` | 释放驻留文档（幂等） |
| `rgsearch` | 通用文件检索（ripgrep 内核），**目录白名单内**才可用，默认禁用 |
| `dirscan` | 只读扫描一个目录，回答「这批日志覆盖什么时间、哪个文件在哪个时间段」 |

### 会话文档模型（多档驻留）

- **打开即驻留**：`list` 打开后的文档不释放；文档标识 `doc-N` 会话内单调递增、不复用
- **活跃文档**：最近一次成功打开的文档，各访问工具的 `doc` 参数缺省即作用于它
- **容量与淘汰**：同时驻留默认 4 份（`config.json` 的 `maxResidentDocs` 可改），超限淘汰最久未用的，被淘汰标识随后返回 `TOOL_DOC_NOT_FOUND`
- **新鲜度**：查询前检查源文件变化，只重建目标文档的索引

### 配置与落位

| 项 | 落位 |
| --- | --- |
| 缓存 | `<部署目录>/cache`（部署目录不可写时回退 `%LOCALAPPDATA%\logcat-mcp\cache`） |
| 配置 | `<部署目录>/config.json`（可选：`cacheDir` / `entryLimitBytes` / `dirLimitBytes` / `maxResidentDocs` / `settingsPath`） |
| 检索白名单 | `<部署目录>/search.json`（`allowRoots` / `defaultExcludes` / `timeoutMs`，每次调用热加载） |
| 临时产物 | `%TEMP%\logcat-mcp` |

`rgsearch` 是**有意的安全默认**：`allowRoots` 为空即整体禁用（调用返回 `TOOL_PATH_FORBIDDEN`，错误描述带自纠说明）。首次装载策略时服务端会写出一份缺省配置供你填；升级按目录拷贝不会覆盖已填内容。

引擎库发现顺序：显式路径 → 环境变量 `LOGCAT_LOGCORE_DLL` → 部署目录 `vendor/logcore.dll` → 开发树回退（`logcore/target/{debug,release}/`）。

**工具集**：同一份 `dist` 可按 `LOGCAT_MCP_TOOLSET=search` 起「仅检索」实例——只注册 `info` 与 `rgsearch`，日志工具调用返回 `TOOL_NOT_FOUND`，该实例不建文档管理器、不解析存储根、不写缓存；缺省（`all`）注册全部工具。非法取值回落 `all` 并在标准错误输出诊断，启动诊断行写明生效工具集。两种实例都仍需要 `vendor/logcore.dll`。

### 接入示例

把部署目录里的入口脚本配给任意 MCP 客户端（路径按实际部署目录替换）。并列注册两条即可同时拿到全量与仅检索两套工具面：

```json
{
  "mcpServers": {
    "logcat": {
      "command": "node",
      "args": ["<部署目录>/dist/src/index.js"]
    },
    "logcat-search": {
      "command": "node",
      "args": ["<部署目录>/dist/src/index.js"],
      "env": { "LOGCAT_MCP_TOOLSET": "search" }
    }
  }
}
```

构建与部署步骤（含「JS 产物与引擎 dll 必须同一次构建」的硬约束、部署冒烟清单）见 [docs/BUILDING.md](docs/BUILDING.md) 的「MCP 服务端部署」一节。

## Rust 引擎 logcore

仓库根是 Cargo workspace，引擎被两个主推交付面共用：

| crate | 内容 |
| --- | --- |
| `crates/core` | 解析 / 索引 / 页布局 / 过滤（子串与正则）/ 崩溃检测与聚合 / 导出 / 目录扫描 / 压缩容器 / sidecar 缓存 / 文件代理编排 / 启动维护 |
| `crates/cabi` | C ABI 薄面，产出 `logcore.dll`（包名与产物名仍为 `logcore`），JSON 字符串封帧 |
| `crates/cli` | 调试壳（`plan` 对拍 oracle） |

- 通信契约：C ABI + JSON 封帧；宿主侧分别是 C#（`Next.Interop`）与 TypeScript（`mcp/src/logcore`）
- **构建前置**：`crates/core` 以相对路径 path 依赖**仓库同级的 ripgrep clone**（固定 rev 见 [docs/BUILDING.md](docs/BUILDING.md)）
- 工具链由 `rust-toolchain.toml` 钉住；target 目录固定为 `logcore/target`

```powershell
cargo build            # 调试：logcore/target/debug/logcore.dll
cargo build --release  # 发布：logcore/target/release/logcore.dll
cargo build -p logcore # 只建引擎 cdylib（MCP 作业用）
```

## 快速开始

### 环境要求

- **运行 next 客户端**：Windows x64（10 及以上）+ `adb` 在 `PATH` 中（仅设备相关功能需要；只打开、过滤日志文件不需要）
- **从源码构建**：.NET 10 SDK、Rust 工具链、Node ≥ 22.6（MCP）
- **旧版双 exe**：Windows x64；框架依赖包需 .NET 10 Desktop Runtime

> **预编译发行版**：Release 页面目前仍是**旧版双 exe** 的包（`logcat-V<版本>-win-x64.zip` 自包含 / `-win-x64-fd.zip` 框架依赖；当前工程版本 V0.2.0，实际以 Release 页为准）。next 客户端与 MCP 服务端目前按 [docs/BUILDING.md](docs/BUILDING.md) 从源码构建 / 部署到本机。

### 构建

```powershell
# ① 引擎（前置：同级 ripgrep clone，见 docs/BUILDING.md）
cargo build

# ② next 客户端
dotnet build logcat-next\logcat-next.slnx -c Release
# 发布到指定目录（框架依赖，需手工带 logcore.dll）：
dotnet publish logcat-next\Next.App\Next.App.csproj -c Release -r win-x64 `
  --self-contained false -p:PublishDir=<仓库根>\publish\Release\next\ -p:DebugType=none

# ③ MCP 服务端
npm --prefix mcp ci
npm --prefix mcp run build      # 产出 mcp/dist/
node mcp/dist/src/index.js      # 手动跑一次（stdio，等客户端接入）

# ④ 旧版双 exe（仅存档用途）
dotnet build logcat.slnx -c Release
```

next 与 MCP 的完整产物结构、冒烟清单与踩坑表见 [docs/BUILDING.md](docs/BUILDING.md)。

## 测试与覆盖率

四套件各跑各的，**用例数互不相加**；总数 3,868 只是四套件之和，便于一眼看规模。

| 套件 | 命令 | 用例数 |
| --- | --- | --- |
| Rust 引擎 | `cargo test --workspace -- --test-threads=1` | 1,247 过（另 2 条 `#[ignore]`） |
| next 客户端 | `dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release` | 1,125 |
| MCP 服务端 | `npm --prefix mcp test` | 541（主 run）+ 1（发现链回退定点） |
| 旧版 C# | `dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release` | 954 |

- **前置**：C# 侧（next / 旧版）的引擎集成用例要真实 `logcore.dll`，先 `cargo build`；MCP 的引擎 e2e 同样需要，`LOGCAT_LOGCORE_DLL` 指向 dll 即零跳过
- **Rust 必须串行**：代理注册表与 shutdown 是进程全局状态，并行会互踩
- **覆盖率**（独立采样口径）：引擎行 **94.66%**（2026-12-02）；旧版 C# 行 **94.26%** / 分支 88.64%（2026-11-08）
- 受限沙箱里 testhost 可能写不了 `%TEMP%`，把 `TMP` / `TEMP` 指到工作区内再跑

操作细节、已知环境性偶发与「通过」口径见 [docs/TESTING.md](docs/TESTING.md)（唯一权威源）。

## 快捷键（next）

| 快捷键 | 功能 |
| --- | --- |
| `F5` | 重新加载当前文件 |
| `M` | 标记 / 取消标记当前行 |
| `F2` / `Shift+F2` | 下一个 / 上一个标记 |
| `Ctrl+C` | 复制选中行 |
| `Ctrl+End` | 跳到文件末尾 |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | 目录内按最近使用循环切换文件 |

其余操作走菜单与行右键菜单。

## 目录结构

```
logcat-next/            桌面客户端（主推）
  logcat-next.slnx      独立解决方案（Next.App + Next.Interop + Next.Tests）
  Next.App/             Avalonia 应用：Views / ViewModels / Services / Storage / Localization
  Next.Interop/         引擎绑定层（P/Invoke + JSON 契约、页解码、导出作业、标记存储）
  Next.Tests/           xUnit 测试（1,125 条）
mcp/                    MCP 服务端（主推，Node + TypeScript）
  src/                  壳层本体；FFI 全部收敛在 src/logcore/
    tools/              12 个工具：info / list / search / rows / context / export / marks / crashes / summarize / close / rgsearch / dirscan
  test/                 node:test 用例；dev/ 是验证探针与手工验收台（不入发布面）
crates/                 Rust 引擎（Cargo workspace）
  core/                 解析 / 索引 / 过滤 / 崩溃 / 导出 / 目录扫描 / 压缩 / sidecar / 代理
  cabi/                 C ABI 薄面 → logcore.dll
  cli/                  调试壳
logcat-viewer/          旧版查看器 exe（已停止维护）
logcat-uicore/          旧版共享库（已停止维护）
logcat-android-tools/   旧版安卓工具箱 exe（已停止维护）
tests/logcat.Tests/     旧版 xUnit 测试（954 条，同时覆盖引擎 FFI 集成）
openspec/               规范与流程：specs（按模块分 capability）/ changes / notes
docs/                   BUILDING / TESTING / UT-AUDIT / images / memory / archive
Cargo.toml              Cargo workspace（crates/core、crates/cabi、crates/cli）
Directory.Build.props   .NET 侧版本号唯一来源
logcat.slnx             旧版解决方案（viewer + uicore + andtools + 旧版测试）
```

## 文档

| 文档 | 什么时候看它 |
| --- | --- |
| [docs/BUILDING.md](docs/BUILDING.md) | 要编译、发布或部署——引擎前置、next 发布、MCP 部署冒烟、旧版双 exe 打包与踩坑 |
| [docs/TESTING.md](docs/TESTING.md) | 要跑测试或出覆盖率——四套件口径、沙箱绕法、已知偶发 |
| [docs/UT-AUDIT.md](docs/UT-AUDIT.md) | 想知道测试到底咬不咬得住——变异测试审计结论 |
| [docs/REPO-METADATA.md](docs/REPO-METADATA.md) | 要填仓库简介、About 或话题标签——中英文案与关键词可直接复制 |
| [openspec/specs/](openspec/specs/) | 想知道某个能力的行为契约——按 `next` / `mcp` / `logcore` / `viewer` / `uicore` / `android-tools` 分模块 |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | 关心依赖与许可——包名、版本、许可、版权行与分发检查项 |
| [DISCLAIMER.md](DISCLAIMER.md) | 使用前必读的完整免责条款 |

## 数据存储

**next 客户端**（便携式：设置、缓存、临时产物都在应用所在目录）

| 项 | 落位 |
| --- | --- |
| 设置 / 收藏 / 列宽 / 过滤快照 / 窗口几何 | `next-settings.json` |
| 目录工作区（每目录的过滤与滚动位置） | `dir-workspace.json` |
| 派生缓存（sidecar） | `cache/core/` |
| 临时产物 | `temp/` |
| 启动诊断日志 | `next-startup.log` |

应用目录不可写时降级为「仅会话内」：设置不落盘、日志不写，缓存与临时产物退回系统临时目录，界面会明示。

**MCP 服务端**：`<部署目录>/cache`（不可写回退 `%LOCALAPPDATA%\logcat-mcp\cache`）、`config.json`、`search.json`、`%TEMP%\logcat-mcp`。

**旧版双 exe**：`settings.json` / `andtools.json` / `language.json` / `favorites.json` / `commands.json`，均在 exe 同级目录。

## 旧版：WinForms 双 exe（已停止维护）

旧版由 `logcat.exe`（日志查看器）与 `logcat-andtools.exe`（安卓工具箱）两个 exe 组成，基于 WinForms；查看器的「设备操作」入口可拉起工具箱，两者也能各开各的。

**状态：冻结。** 不再新增功能、不再做常规维护；新能力只进 next 与 mcp。源码与发行版保留，供仍在使用旧包的人查阅与下载。

保留下来的能力（细节以源码为准）：

- **查看器**：mmap + 列式索引、分块渐进加载、虚拟列表、六种文本格式、级别配色、加载期过滤、独立非模态过滤窗、过滤收藏、`F3` 查找、`F5` 增量重载、崩溃汇总窗、结果集 / 标记行导出、复制原文或 TSV、拖放打开、右键按 tag/PID/TID/分钟过滤、MRU、字号、多屏窗口几何、单实例、文件代理、sidecar 缓存
- **工具箱**：截图 / 录屏 / 双栏文件互传（拖拽、目录收藏、run-as、上传后 `sync`）/ APK 安装与卸载（`adb install` 与 `pm install` 双通道、已装应用列表、收藏）/ 命令窗口（内置 5 类 112 条命令、分类收藏、历史、`{占位符}`、流式输出）
- **中英双语**：全部界面文案中英两版，运行时切换

![旧版查看器界面（已停止维护）](docs/images/main.gif)

发行版（仍是旧版双 exe 的两个包，按目标机选一个）：

- Gitee（主仓库）：<https://gitee.com/dyugao/logcat-viewer/releases>
- GitHub（镜像）：<https://github.com/daitouniao/logcat-viewer/releases>
- GitCode（镜像）：<https://gitcode.com/gcw_WDXl5paK/logcat-viewer/releases>

> 镜像同步有延迟，若某个版本在镜像上还没有，请到 Gitee 下载。

| 包 | 目标机要求 | 体积 |
| --- | --- | --- |
| `logcat-V<版本>-win-x64.zip` | 只需 Windows，解压双击即用 | 约 120 MB |
| `logcat-V<版本>-win-x64-fd.zip` | 须先装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | 约 1.8 MB |

## 许可

本项目采用 [Apache License 2.0](LICENSE)（全文见 `LICENSE`）。依赖树由 Apache-2.0、MIT（另有个别 BSD-3-Clause / Unlicense OR MIT 的 Rust crate）组成，Apache-2.0 可无冲突地覆盖，并额外提供专利授权。可按 Apache-2.0 条款自由使用、修改、分发（含商用）。

> 源码由 AI 辅助生成，不指定自然人作者，版权以 `logcat viewer contributors` 集体名义声明。若需换成自己的署名，改两处即可：`LICENSE` 附录的 `Copyright` 行、`logcat-viewer/logcat.csproj` 的 `<Copyright>`。

### 许可相容性

| 使用的第三方 | 许可 | 与本项目的关系 |
| --- | --- | --- |
| AdvancedSharpAdbClient 3.6.16 | Apache-2.0 | ADB 客户端库，DLL 随产物分发 |
| Avalonia 11.3.23 | MIT | next 客户端 UI 框架 |
| Microsoft.Extensions.*（共 13 个包） | MIT | 日志抽象与配置，随产物分发 |
| @modelcontextprotocol/server 2.4.0 / koffi 3.3.8 / zod 4.6.7 | MIT | MCP 服务端运行时依赖 |
| .NET SDK / 运行时 / WinForms | 源码 MIT，安装的二进制受《Microsoft 软件许可条款 — .NET 库》约束 | 构建工具链与运行框架 |
| Rust crate（ripgrep 系 / sevenz-rust / encoding_rs / flate2 等） | Unlicense OR MIT / Apache-2.0 / BSD-3-Clause / MIT OR Apache-2.0 | 静态链接进 `logcore.dll`，随程序分发 |
| adb.exe（Android platform-tools） | Apache-2.0 | 只调用用户环境中的外部程序，不打包、不修改 |

### 明细与合规

- 包名、版本、许可标识、版权行、传递依赖与分发检查项的完整清单见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- `dotnet build` / `dotnet publish` 会把 `README.md`（英文）、`README.zh-CN.md`（中文）、`LICENSE`、`THIRD-PARTY-NOTICES.md` 与 `DISCLAIMER.md` 复制到输出目录，保证二进制发布包自带说明与声明。
- 程序集版权信息已写入 exe 的「属性 → 详细信息」。

### 贡献即授权

遵循 Apache-2.0 第 5 条：向本仓库提交的贡献默认按 Apache-2.0 授权，无需另附声明。修改源文件时请按第 4(b) 条在改动处注明已修改。

## 免责声明

完整条款见 [DISCLAIMER.md](DISCLAIMER.md)。使用本软件即表示您已阅读、理解并同意其中的全部条款；**若不同意任何条款，请立即停止使用并删除本软件。**

要点摘要：

- **设备操作风险自担**：截图、录屏、文件推拉、APK 安装/卸载、`adb shell` / root 命令等操作直接作用于你的设备，请自行确认命令含义；因误操作导致的数据丢失、系统异常或设备损坏由使用者本人承担。
- **root 与受限目录**：访问 `/data/data` 等受限目录需设备已 root 或可 run-as，此类操作可能破坏应用数据或影响保修，请谨慎评估。
- **MCP 会读取本地文件**：`rgsearch` 只在你显式配置的白名单目录内检索；`list` / `dirscan` 可按你给的路径只读打开日志。请只对自己拥有授权的文件与目录使用。
- **日志含敏感信息**：logcat 日志常包含账号、token、位置等隐私数据，导出、分享或交给 AI 之前请自行脱敏。
- **合法合规使用**：仅限用于自己拥有授权的设备与数据，不得用于未授权访问、采集他人隐私或任何违反当地法律法规的用途。
- **非官方工具**：本项目与 Google、Android 及 ADB 官方团队无关联。
