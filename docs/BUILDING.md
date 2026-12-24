# 编译与发布

本文只列操作步骤。

## 环境

本文按作者本人的开发环境写成：**.NET 10 SDK** + Windows PowerShell。
项目内带 `NuGet.config`，已排除不可用的镜像源，无需改全局配置。

> 你的环境如果不同，按自己的情况调整即可：
> 用 PowerShell 7 或 cmd 的话命令语法要微调；SDK 版本不同需确认能编译
> `net10.0-windows` 目标框架。

## 一、改版本号

仓库根 `Directory.Build.props` 的 `<Version>` 是唯一来源（显示约定 `V<Version>`；
`logcat.exe`、`logcat-andtools.exe` 与共享库 `logcat.UiCore.dll` 一并继承）。改完同步这几处：

| 位置 | 改什么 |
|---|---|
| `Directory.Build.props` | `<Version>` 的值 |
| `README.md` | 顶部 badge 里的版本文字 |
| `README.md` | "Current version **V<版本>**" |
| `README.zh-CN.md` | 顶部 badge 里的版本文字 |
| `README.zh-CN.md` | "当前版本 **V<版本>**" |

标题栏、关于对话框、exe 文件属性都从 `<Version>` 自动取，不用改。

## 二、编译

```powershell
dotnet build logcat.slnx -c Release
```

### Rust core（`crates/`，Cargo workspace）

**构建前置**：`crates/core` 以相对路径 path 依赖**仓库同级的 ripgrep clone**
（change `rg-kernel-search` design D1/D2）。先取得它，再编译：

```powershell
git clone https://github.com/BurntSushi/ripgrep.git <仓库根的上一级>/ripgrep
git -C <仓库根的上一级>/ripgrep checkout 3e85c6c148fdce38a99ceeb9d2780dc7b03b4a4f
```

即 `ripgrep/` 与 `logcat/` 同级（`crates/core` 的 `../../../ripgrep` 指向它）。
CI 的 rust 与 mcp 作业各有一致的固定 rev checkout 步骤。clone 不入本仓 git；
跟随上游变更时 pull 后跑全量 rust 回归并刷新 `Cargo.lock`（design D2，手动触发）。

`logcore` 是 cdylib + rlib，走 C ABI + JSON 字符串与宿主通信；它**不在 `logcat.slnx` 里**，
`dotnet build` 不会构建它，需单独编译。仓库根是 Cargo workspace：`crates/core`（解析 / 索引 /
sidecar / 编排内核）、`crates/cabi`（C ABI 薄面，包名与产物名仍为 `logcore`）、`crates/cli`
（调试壳，plan 对拍 oracle）。

```powershell
cargo build            # 调试：logcore/target/debug/logcore.dll
cargo build --release  # 发布：logcore/target/release/logcore.dll
```

target 目录由仓库根 `.cargo/config.toml` 的 `build.target-dir` 固定为 `logcore/target`，
在根或任一 crate 子目录执行 `cargo` 都落在同一处，产物路径与旧单箱布局一致。

`cargo build` 同时产出测试对端 `logcore-test-proxy.exe`（同一 `target/debug` 目录），
C# 集成测试要用它模拟文件代理。

C# 绑定层按下列顺序探测 `logcore.dll`，取第一个存在的：

1. 环境变量 `LOGCORE_DLL` 指定的路径；
2. 应用目录（`AppContext.BaseDirectory`）下的 `logcore.dll`；
3. 应用目录的 `logcore/` 子目录；
4. 应用目录的 `runtimes/win-x64/native/`；
5. 从应用目录逐级向上最多 8 层，查 `<仓库根>/logcore/target/debug/logcore.dll` 或 `release/`（仅开发树）。

全部不存在时，`Logcore.UseLibrary` 抛 `LogcoreUnavailableException`，消息同时给出
`cargo build` 与 `LOGCORE_DLL` 两条出路；已成功加载的库不受后续探测失败影响。

### MCP 服务端（`mcp/`，Node）

MCP 服务端是独立的 Node 工程，不在 `logcat.slnx` 里，需单独安装与编译。
要求 Node ≥ 20（SDK 的引擎要求）。锁文件 `mcp/package-lock.json` 已入库。

```powershell
npm --prefix mcp ci         # 按锁文件安装依赖
npm --prefix mcp run build  # 编译：产出 mcp/dist/（已忽略，不入库）
```

编译产物入口为 `mcp/dist/src/index.js`（ESM）。本地手动跑一次：

```powershell
node mcp/dist/src/index.js
```

该进程以标准输入输出承载 MCP 协议消息，标准输出只写协议消息、诊断信息走标准错误；
标准输入到达文件末尾（客户端断开）时进程随之退出。

## 三、跑测试

```powershell
dotnet test tests\logcat.Tests\logcat.Tests.csproj
```

C# 集成测试套件会经 FFI 调真实 core，跑之前必须先 `cargo build`（见上）。

Rust core 自身的测试必须**串行**执行——代理实例注册表与 `shutdown` 是进程全局状态，
并行跑会出现互踩的伪失败：

```powershell
cargo test -- --test-threads=1
```

`dotnet test` 在本机（受限沙箱）跑不起来时，编译测试工程改用：

```powershell
dotnet build tests\logcat.Tests\logcat.Tests.csproj -c Release
```

完整测试与覆盖率办法见 [`TESTING.md`](TESTING.md)。

MCP 服务端工程的测试用 Node 内置测试运行器，无第三方 runner：

```powershell
npm --prefix mcp test
```

该命令先编译再跑 `node --test "mcp/dist/test/*.test.js"`；覆盖率用 `npm --prefix mcp run test:coverage`。
测试参数用 glob 而非目录——Node 22 的 `--test` 不接受目录参数，glob 支持自 Node 22.6.0 起才有。

手工验收台（开发期工具，把 stdio 服务端桥成网页，不属发布产物）：

```powershell
npm --prefix mcp run harness
```

启动后浏览器打开 `http://127.0.0.1:8787`，可查看工具清单、调用工具、看原始 JSON-RPC 流量。

## 四、发布

> 工程目录自 2026-11 重组：主 exe 在 `logcat-viewer/`，共享库在 `logcat-uicore/`，工具 exe 在 `logcat-android-tools/`。旧笔记或 issue 里写的 `logcat.csproj` / `logcat.UiCore` / `logcat.AndTools` 一并按此替换。

以 V0.1.4 为例，**先把版本号换掉**再执行。

每个版本发**两个包**：自包含 + 框架依赖。

| 包 | 目标机要求 | 体积 |
|---|---|---|
| **自包含** `logcat-V<版本>-win-x64.zip` | 只需 Windows | 约 120 MB |
| **框架依赖** `logcat-V<版本>-win-x64-fd.zip` | 须预装 .NET 10 Desktop Runtime | 约 2 MB |

### 1. 先删干净目标目录

⚠️ `dotnet publish` **不清空目标目录**，旧文件会被一起打进 zip。

```powershell
Remove-Item -Recurse -Force publish\Release\V0.1.4-selfcontained
Remove-Item -Recurse -Force publish\Release\V0.1.4-fdd
```

### 2. 发布自包含包

两个 exe 工程**先后 publish 到同一目标目录**（SDK 原生合并；单工程 publish 不会带出
另一个 exe，第二条命令必须执行）。zip 名沿用 `logcat-V<版本>-win-x64.zip`：

> ⚠️ **`-p:PublishDir` 必须写绝对路径**（`<仓库根>` 换成你的仓库根目录）。
> 相对路径会被 SDK 按**各工程目录**解析：第二条命令的产物会落进
> `logcat-android-tools\publish\Release\...` 而不是仓库根，`logcat-andtools.exe`
> 就此从包里消失。`-p:DebugType=none` 用于剔除本仓库工程的 pdb。
>
> ⚠️ **不要加 `-p:PublishSingleFile=true`**，单文件 exe 实测启动失败。
> ⚠️ 不要改用 `dotnet publish logcat.slnx -o`：会把测试工程一并 publish 进包。

```powershell
dotnet publish logcat-viewer\logcat.csproj -c Release `
  -p:SelfContained=true -p:RuntimeIdentifier=win-x64 `
  -p:DebugType=none -p:DebugSymbols=false `
  -p:PublishDir=<仓库根>\publish\Release\V0.1.4-selfcontained\

dotnet publish logcat-android-tools\logcat.AndTools.csproj -c Release `
  -p:SelfContained=true -p:RuntimeIdentifier=win-x64 `
  -p:DebugType=none -p:DebugSymbols=false `
  -p:PublishDir=<仓库根>\publish\Release\V0.1.4-selfcontained\

Compress-Archive -Path publish\Release\V0.1.4-selfcontained\* `
  -DestinationPath publish\Release\logcat-V0.1.4-win-x64.zip -Force
```

### 3. 发布框架依赖包

两个工程都不带 `-p:SelfContained`（csproj 默认 `false`），
`-p:PublishDir` 同样**必须绝对路径**、`-p:DebugType=none` 同样必带：

```powershell
dotnet publish logcat-viewer\logcat.csproj -c Release `
  -p:RuntimeIdentifier=win-x64 `
  -p:DebugType=none -p:DebugSymbols=false `
  -p:PublishDir=<仓库根>\publish\Release\V0.1.4-fdd\

dotnet publish logcat-android-tools\logcat.AndTools.csproj -c Release `
  -p:RuntimeIdentifier=win-x64 `
  -p:DebugType=none -p:DebugSymbols=false `
  -p:PublishDir=<仓库根>\publish\Release\V0.1.4-fdd\

Compress-Archive -Path publish\Release\V0.1.4-fdd\* `
  -DestinationPath publish\Release\logcat-V0.1.4-win-x64-fd.zip -Force
```

### 4. 验证产物

```powershell
# 自包含：runtimeconfig 无外部框架声明 + coreclr.dll 在包内
Select-String -Path publish\Release\V0.1.4-selfcontained\logcat.runtimeconfig.json -Pattern '"frameworks"'
Test-Path publish\Release\V0.1.4-selfcontained\coreclr.dll

# 框架依赖：runtimeconfig 应声明依赖，且包内【无】coreclr.dll
Select-String -Path publish\Release\V0.1.4-fdd\logcat.runtimeconfig.json -Pattern 'Microsoft.WindowsDesktop.App'
Test-Path publish\Release\V0.1.4-fdd\coreclr.dll   # 应为 False

# 两个包都要查有没有混进测试产物和 pdb（当前目录一级排除即可，工程 pdb 已由 -p:DebugType=none 剔除）
Get-ChildItem publish\Release\V0.1.4-selfcontained, publish\Release\V0.1.4-fdd `
  -Include *.pdb, *test*, *xunit*, *coverlet* -Recurse

# 文件代理示例必须随包分发（由 csproj 里指向 sample/ 的 <None Include> 项（..\sample\** + Link="sample\…"）负责，别删该项）
Test-Path publish\Release\V0.1.4-selfcontained\sample\fileproxy\fileproxy.py   # 应为 True
Test-Path publish\Release\V0.1.4-fdd\sample\fileproxy\fileproxy.py               # 应为 True

# README 演示图必须随包分发（..\docs\images\main.gif + Link="docs\images\main.gif"，路径须与 README 内相对链接一致）
Test-Path publish\Release\V0.1.4-selfcontained\docs\images\main.gif              # 应为 True
Test-Path publish\Release\V0.1.4-fdd\docs\images\main.gif                        # 应为 True

# 双 exe 与共享库必须齐全（第二条 publish 命令漏了就只有 logcat.exe）
Test-Path publish\Release\V0.1.4-selfcontained\logcat.exe                        # 应为 True
Test-Path publish\Release\V0.1.4-selfcontained\logcat-andtools.exe               # 应为 True
Test-Path publish\Release\V0.1.4-selfcontained\logcat.UiCore.dll                 # 应为 True
Test-Path publish\Release\V0.1.4-fdd\logcat-andtools.exe                         # 应为 True
# 两个 exe 的内嵌应用图标必须不同（工具箱用自有图标；相同则任务栏固定按钮不可区分）
Add-Type -AssemblyName System.Drawing
foreach ($f in 'logcat.exe', 'logcat-andtools.exe') {
  $i = [System.Drawing.Icon]::ExtractAssociatedIcon((Resolve-Path "publish\Release\V0.1.4-selfcontained\$f").Path)
  $ms = New-Object System.IO.MemoryStream
  $i.ToBitmap().Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  "{0}  {1}" -f $f, [BitConverter]::ToString([System.Security.Cryptography.SHA256]::Create().ComputeHash($ms.ToArray()))
}
# 两行哈希必须不同；报错（图标缺失）或哈希相同均不通过

# icon/app-tools.ico 须与 app.ico 同规格：6 条目（16/32/48/64/128/256）、32bpp、PNG 帧
$b = [IO.File]::ReadAllBytes('icon\app-tools.ico'); [BitConverter]::ToUInt16($b, 4)   # 应为 6
```

预期：自包含约 120 MB、`frameworks` 匹配不到（字段为空）、`coreclr.dll` 存在；
框架依赖约 2 MB、`coreclr.dll` 不存在；两者都无测试产物匹配项，
且都带 `sample/fileproxy/`（4 个文件：README 双语 + Python/Node 代理示例）
与 `docs/images/main.gif`（README 演示图，按原相对路径存放）。

验证**能否启动**必须在另一台没装 .NET 的机器上做（验证框架依赖包则反过来，
在一台**没装** .NET 的机器上双击应报错）。本机不适合做这个验证。

### 5. 发布冒烟清单（双 exe 人工过一遍）

解压任一包到干净目录后逐项确认：

- [ ] `logcat.exe` 与 `logcat-andtools.exe` 都能双击启动，各自出主窗体
- [ ] 首次启动后目录里出现三份配置：`settings.json`、`andtools.json`、`language.json`
- [ ] 工具箱内改语言退出，再开日志查看器：语言一致（`language.json` 两 exe 共读）
- [ ] 旧版 0.1.x 的 `settings.json` 放进目录再启动：自动拆成三份，原键值不丢（含 APK 选项、上次路径、列宽、窗口几何）
- [ ] 日志查看器点「设备操作」拉起工具箱；工具箱已开时再点，已有窗体被前置（前置失败时任务栏闪烁）
- [ ] 工具箱二次启动不出现第二个窗体，已有实例被前置
- [ ] 两边各自拖动/最大化主窗体后退出重启：各自几何恢复，互不干扰
- [ ] 两 exe 同时开着各改各的设置，退出后 `settings.json` 与 `andtools.json` 互不覆盖
- [ ] 两个 exe 在任务栏与标题栏显示互不相同的图标（此前固定过工具箱的按钮需取消固定后重新固定才刷新）

## 两包的取舍

| | 自包含 | 框架依赖 |
|---|---|---|
| 体积 | 120 MB（zip 约 48 MB） | 2.0 MB（zip 约 2 MB，多出的 1.2 MB 是 README 演示图） |
| 目标机 | 只需 Windows | 须预装 **.NET 10 Desktop Runtime** |
| 适用 | 大多数用户，双击即用 | 已装运行时的机器 / 内网分发 / 带宽敏感场景 |

装运行时要注意：**必须是 Desktop Runtime**——只装 .NET Runtime 或
ASP.NET Core Runtime 都起不来。

⚠️ **`SelfContained=true` 绝不能写进 csproj**，只能由发布命令的 `-p:` 参数打开。
它会沿 ProjectReference 传染：测试工程（框架依赖）报
`NETSDK1151 自包含的可执行文件不能由非自包含的可执行文件引用`，直接打断 CI。
用 `Condition` 判断 Configuration 也不行（实测 build 时泄漏、publish 时不生效）。

## 踩坑速查

| 现象 | 处理 |
|---|---|
| 打完的 zip 里有 `coverlet.collector.dll` 等测试产物 | 目标目录没删干净，重新删再 publish |
| `NETSDK1151 自包含的可执行文件不能由非自包含的可执行文件引用` | `SelfContained=true` 写进了 csproj，移出 |
| 发出去的 zip 是旧版 | 版本号没同步（`Directory.Build.props` 的 `<Version>` + 两个 README 的 badge 与当前版本行） |
| 发出去的 zip 里没有 `sample/fileproxy/` | csproj 里指向 `..\sample\**` 的 `<None Include>` 被删或改坏，恢复该 ItemGroup 后重打（**恢复时必须带 `Link="sample\…"`**，否则包内 `sample/` 层级被拍平而构建不报错） |
| 解压后 README 里的演示图裂图 | csproj 里指向 `..\docs\images\main.gif` 的 `<None Include>` 被删或改坏，恢复后重打（**恢复时必须带 `Link="docs\images\main.gif"`**，且路径必须与 README 内相对链接一致） |
| 两个包内容一样大 | 框架依赖那条命令漏了 `-p:SelfContained` 的对比检查，确认 runtimeconfig 是否声明了 frameworks |
| 包里没有 `logcat-andtools.exe` | 第二条 publish 命令（logcat.AndTools 工程）漏执行；或 `-p:PublishDir` 用了相对路径（产物落进 `logcat-android-tools\publish\`），改用绝对路径 |
| 包里混进 `logcat.Tests.*` | 用了 `dotnet publish logcat.slnx -o`（会连测试工程一起发），改用两条 publish 命令 |
| 包里出现 `logcat.UiCore.pdb` 等本仓库工程 pdb | publish 命令漏了 `-p:DebugType=none -p:DebugSymbols=false`（只管本仓库工程的 pdb；第三方包的 pdb 默认不随 publish 复制） |

## 五、MCP 服务端部署

MCP 服务端（`mcp/`）不是发布包，按「测试版 / 发布版」直接部署到本机部署目录。
部署目录以 `package.json` 所在目录为准（本机为 `<部署目录>`，换机器按实际路径替换）。

**本节只写通用流程**；每次部署的具体来源 worktree 由执行人当场指定。

### 1. 前置核对：来源 worktree 已同步 master

部署副本落后于 master 时不会有任何提示——工具照常起来，只是行为是旧版。故部署前必须核对：

```powershell
git -C <worktree 路径> status --short                        # 应为空（无未提交改动）
git -C <worktree 路径> merge-base --is-ancestor master HEAD   # 退出码应为 0
```

第二条不通过（worktree 落后 master）时，先把 master 的改动同步进 worktree 再部署；
若本次改动已合入 master，则以 master 为来源重新构建。

### 2. 同批构建：JS 产物与引擎动态库来自同一 worktree 的同一次构建

两者必须来自同一 worktree 的同一次构建，**不得跨来源混用**（拿别处的 JS 产物配别处的
动态库，宿主解码器与引擎产物可能不同代，数据访问会直接失败且难以定位）：

```powershell
npm --prefix <worktree 路径>\mcp ci
npm --prefix <worktree 路径>\mcp run build
cargo build --manifest-path <worktree 路径>\Cargo.toml -p logcore
```

引擎动态库取自 `<worktree 路径>\logcore\target\<档位>\logcore.dll`（档位按既有部署约定，
与 JS 产物取自同一次构建）。

### 3. 备份 → 同步 → 冒烟

顺序沿用既有惯例，三步同批做完；备份不覆盖（同名备份追加时间后缀）：

```powershell
# ① 备份
Copy-Item -Recurse <部署目录>\dist <部署目录>\dist.bak-<YYYYMMDD>
# ② 同步 JS 产物
Copy-Item -Recurse -Force <worktree 路径>\mcp\dist\* <部署目录>\dist\
# ③ 同步引擎动态库
Copy-Item -Force <worktree 路径>\logcore\target\<档位>\logcore.dll <部署目录>\vendor\logcore.dll
```

**④ 配置文件不参与部署**：`search.json`（rgsearch 策略配置）只在部署根由用户维护，
部署与升级**不得**删除、覆盖或落位模板——仓库与分发包都已不带该文件，缺失时服务端
在首次装载搜索策略时写出一份内置缺省（允许根为空，仍为禁用态）。因此按目录拷贝升级
不会覆盖用户已填写的 `allowRoots`。

### 4. 部署冒烟清单

在**部署副本自身**上逐项确认（不测工作树——工作树绿不代表部署到位）：

```powershell
cd <部署目录>
$env:LOGCAT_LOGCORE_DLL='<部署目录>\vendor\logcore.dll'
node --test "dist/test/*.test.js"

# 工具集两种形态各冒烟一次（同一份 dist、两个环境变量取值）
node <仓库根>\mcp\dev\smoke-deploy.mjs <部署目录>
node <仓库根>\mcp\dev\smoke-deploy.mjs <部署目录> --toolset search
```

- [ ] 工具清单齐全：全量实例十二个都在（`info` / `list` / `search` / `rows` / `context` / `export` / `marks` / `crashes` / `summarize` / `close` / `rgsearch` / `dirscan`）；仅检索实例为 `info` + `rgsearch`
- [ ] 工具集生效：仅检索实例的启动诊断含 `toolset search`，调用任一日志数据工具返回 `TOOL_NOT_FOUND`
- [ ] 配置文件不被覆盖：升级前后部署根 `search.json` 的内容与修改时间不变；另把 `dist/` 复制到无该文件的临时部署根启动一次，确认自动生成且 `allowRoots` 为空
- [ ] 关键描述文案在位：`tools/list` 的描述含各自的失败码与口径关键句
- [ ] 出参模式在位：`tools/list` 每项都带 `outputSchema`
- [ ] 入参属性描述在位：`tools/list` 的 `inputSchema` 带属性级 `description`
- [ ] 未知键被拒：调用带未知入参的工具返回 `TOOL_FAILED`
- [ ] 引擎产物与 JS 产物同代：**跑一次真实数据访问**（打开一个日志文件并取行）成功——
      这一项只能靠真实数据访问验证，前几项全绿仍可能是不同代

## 六、Next 客户端本地可执行构建

仅用于本机运行 / 联调，不进入发布包（发布包仍是第五节的两条命令）。

```powershell
dotnet publish logcat-next\Next.App\Next.App.csproj -c Release -r win-x64 `
  --self-contained false `
  -p:PublishDir=<仓库根>\publish\Release\next\ `
  -p:DebugType=none
Copy-Item <仓库根>\logcore\target\release\logcore.dll `
  <仓库根>\publish\Release\next\logcore.dll -Force
```

- 产物目录 `publish/Release/next/`：`Next.App.exe` + 依赖 dll + `logcore.dll` + `Strings\Strings.en.json` / `Strings.zh-CN.json`。
- **`logcore.dll` 要手工复制**：csproj 的 `CopyLogcoreDll` 只挂 `AfterTargets="Build"`，`dotnet publish` 不会把它带进发布目录（构建输出 `bin\Release\net10.0\win-x64\` 里有）。
- 目标机需 **.NET 10 Runtime**（框架依赖）；自包含口径未验证，不要照搬第五节的自包含参数。
- 冒烟：直接双击 `Next.App.exe` 能出主窗口；输出目录内 `logcore.dll` 与 `logcore/target/release/logcore.dll` 哈希一致。
