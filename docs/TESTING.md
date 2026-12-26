# 单元测试与覆盖率实操指南

> 最后更新：2026-12-19
> 本文是「怎么把测试跑起来、覆盖率怎么出」的**唯一操作入口**，只写当前口径。
> 有效性审计（变异测试）见 [`UT-AUDIT.md`](UT-AUDIT.md)。

## 0. 当前基线（2026-12-25）

| 面 | 命令 | 用例数 | 前置与备注 |
| -- | ---- | ------ | ---------- |
| cs | `dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release`（en-US，见 §3.4） | **954** | 普通终端 954/954；AI 沙箱内失败条数随会话策略浮动（9~10 条），全部为目录删除 / spool / 维护清理伪失败类（§3.5/§3.7），判定按类不看总数 |
| rust | `cargo test --workspace -- --test-threads=1` | **core 1211 + cabi 78 = 1289 过**（另 2 条 `#[ignore]` 不计） | **必须串行**（§6）；C# IT 需先 `cargo build` 产 debug dll；构建前置同级 ripgrep clone（`docs/BUILDING.md`，change rg-kernel-search） |
| next | `dotnet test logcat-next/Next.Tests/Next.Tests.csproj -c Release` | **1147** | 前置同上（装载层探测 debug dll，独立 worktree 可用 `LOGCORE_DLL` 指主仓 debug dll）；沙箱内须把 TMP/TEMP 指到仓库内目录，否则 testhost 写 `%TEMP%` 被拒会出现伪失败 |
| mcp | `npm --prefix mcp test`（`LOGCAT_LOGCORE_DLL` 指 debug dll） | **559** | 引擎 e2e 启用时零跳过；无 dll 口径下 abi-info 与 dll 门控用例按既有规则跳过（条数未单独记录）。并跑用例多时用 `node --test --test-concurrency=6`（默认并发下单个服务端握手 5 秒超时易被机器负载挤红，属运行器排队而非用例失败） |

覆盖率（独立采样口径，随用例增长不自动刷新）：

- C#：行 **94.26%**（2,677 / 2,840）、分支 88.64%、方法 92.77%（2026-11-08 采样；统计范围见 §4）；
- Rust：库本体行 **94.66%**（2026-12-02 采样，串行；采集命令见 §6）。

数字联动（AGENTS §3.4）：改用例或跑出新数字时，**同批**更新双 README 的徽章 / 状态行 / 结构段与上表，不等打 tag。

### 0.1 「通过」的口径

- **「全过」= 受影响类全过 + 全量无新增失败**，不是「跑了没红」。
- 用 tstrun 报告结果必须带口径声明：**tstrun 口径 N 条**，并声明已知跳过类别——
  `MemberData` / `ClassData` 驱动的 Theory 会被 runner **静默跳过**（§3.2），汇总行里看不到。
- tstrun 口径条数应与上表基线一致；不一致先怀疑 runner 漏扫，**不要改数字迁就 runner**。
- 完全跑不了时（如沙箱故障）如实写「**未验证**」——禁止声称「通过」。
- 沙箱内的结果按「失败用例是否属于已知伪失败类（§3.5/§3.7）」判断，不看总数；
  push / 发版口径以本机普通终端为准（§10）。

---

## 1. C# 测试的两条路径

|          | 路径 A：`dotnet test`（**首选**）          | 路径 B：tstrun 反射 runner              |
| -------- | --------------------------------------- | --------------------------------------- |
| 跑测试   | `dotnet test`                           | `dotnet .tmp-test/tstrun/bin/Debug/net10.0-windows/tstrun.dll` |
| 出覆盖率 | `dotnet test --collect`（§2.1）         | `coverlet.console` 驱动 tstrun（§2.2）  |
| 适合谁   | 人终端 + 智能体沙箱                     | 覆盖率采集兜底 / 类名过滤 / 干净控制台输出 |

**优先用路径 A**：`dotnet test` 会真正 `await` async 用例，而 tstrun 反射调用不 `await`——
仓库既有 `async Task` 用例在 tstrun 下从未真正跑过（假绿）。tstrun 保留三个价值：
覆盖率采集兜底、`tstrun <类名子串>` 快速单类、控制台输出更干净。

> ⚠️ tstrun 口径与 `dotnet test` 口径**可能不一致**：不支持 `MemberData`/`ClassData`
> Theory（静默跳过），也不 `await` async 用例。**报告结果时务必声明用的是哪条路径**（§0.1）。

---

## 2. 出覆盖率（C#）

### 2.1 路径 A：终端 collector 模式

```powershell
$env:TMP = $env:TEMP = "<仓库根>\.tmp-test\covtemp"   # 必须指仓库内目录：hits 文件写不进 AppData\Temp 会产出空报告；目录需先建
dotnet test tests/logcat.Tests/logcat.Tests.csproj `
  --collect:"XPlat Code Coverage" `
  --settings tests/logcat.Tests/coverlet.runsettings
python tests/coverage-report.py
```

产物在 `tests/logcat.Tests/TestResults/<guid>/coverage.cobertura.xml`，
`coverage-report.py` 自动取**最新** xml，输出 `tests/coverage-report.html`。

> 这里的 `TMP`/`TEMP` 只影响 **coverlet 写 hits 文件**（testhost 进程级）；
> 测试自身的临时文件走 `TempRoot`（`tests/logcat.Tests/tmp`，可被
> `LOGCAT_TEST_TEMP_ROOT` 覆盖，见 §3.7），与环境变量无关。

### 2.2 路径 B：coverlet console 驱动 tstrun（绕开 testhost）

用 `coverlet.console` 全局工具，把 tstrun 当 runner 注入 Profiler：

```bash
dotnet tool install -g coverlet.console        # 需 ≥ 10.1.0，见 §5.3
```

```bash
cd .tmp-test/tstrun/bin/Debug/net10.0-windows
coverlet logcat.Tests.dll \
  --target tstrun.exe --targetargs "" \
  --include "[logcat]*" \
  --exclude "[logcat]logcat.ApplicationConfiguration" \
  --exclude "[logcat]logcat.Forms.*" \
  --exclude "[logcat]logcat.Controls.*" \
  --exclude "[logcat]logcat.frmMain" \
  --exclude "[logcat]logcat.frmMain.*" \
  --exclude "[logcat]logcat.Program" \
  --exclude "[logcat]logcat.Services.AdbManager" \
  --exclude "[logcat]logcat.Services.AdbManager.*" \
  --exclude "[logcat]logcat.Services.LogcatStream" \
  --exclude "[logcat]logcat.Services.LogcatStream.*" \
  --exclude "[logcat]logcat.Services.ClipboardHelper" \
  --exclude "[logcat]logcat.Services.StartupLog" \
  --exclude "[logcat]logcat.Services.DpiFix" \
  --exclude "[logcat]logcat.Services.DpiDiag" \
  --exclude "[logcat]logcat.Services.Loc" \
  --exclude-byfile "**/Forms/*.cs" \
  --exclude-byfile "**/Controls/*.cs" \
  --exclude-byfile "**/frmMain.cs" \
  --exclude-byfile "**/frmMain.Designer.cs" \
  --exclude-byfile "**/Program.cs" \
  --exclude-byfile "**/Services/DpiFix.cs" \
  --exclude-byfile "**/Services/DpiDiag.cs" \
  --exclude-byfile "**/Services/Loc.cs" \
  --format cobertura \
  --output <仓库>/tests/logcat.Tests/TestResults/coverlet-tstrun/coverage.cobertura.xml
```

然后同样跑 `python tests/coverage-report.py` 出 HTML（按 mtime 取最新 xml，不关心哪个 collector 产的）。

> ⚠️ **`--exclude` 不接受逗号分隔**（§5.1）——上面 15 个 `--exclude` + 8 个
> `--exclude-byfile` 是**必须**的写法，不是啰嗦。

---

## 3. 智能体沙箱：tstrun 反射 runner 与已知伪失败类

`.tmp-test/tstrun` 是仓库内的 runner 工程（`.tmp-test/` 已被 `.gitignore` 忽略；`%TEMP%` 会被清、且被沙箱盯防，故不放那里）。
它通过 `ProjectReference` 引用 `logcat.Tests.csproj`，反射扫出所有 `[Fact]` / `[Theory]` 方法直接调用，绕开 testhost。

### 3.1 重建方法

`tstrun.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <Nullable>disable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseWindowsForms>true</UseWindowsForms>
    <AssemblyName>tstrun</AssemblyName>
    <NoWarn>$(NoWarn);CS8600;CS8602;CS8604;CS8625;CS0618;xUnit1004</NoWarn>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Runner.cs" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="<仓库绝对路径>/tests/logcat.Tests/logcat.Tests.csproj" />
  </ItemGroup>
</Project>
```

`Runner.cs`（顶栏语句文件，**不要**写 `static int Main`）：

```csharp
using System.Reflection;
using System.Text;

// 用反射直接跑 xUnit 测试方法，绕开 testhost 加载 hostfxr.dll 失败（0x80070005）的问题。
// 同时处理 [Fact]（无参）与 [Theory] + [InlineData]（按数据行展开）。
// 用法：tstrun [类名过滤子串，可逗号分隔多个，任一命中即入选]   不带参数则跑全部测试类。
// 环境变量 TSTRUN_FAIL_FAST=1：首个失败用例后立即停止（变异测试 KILLED 快速判定用）。

var asm = typeof(logcat.Tests.FilterEngineTests).Assembly;
var filter = args.Length > 0 ? args[0] : null;
var filters = filter?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
bool failFast = Environment.GetEnvironmentVariable("TSTRUN_FAIL_FAST") == "1";

int pass = 0, fail = 0, skipped = 0;
var failures = new List<string>();
bool aborted = false;

foreach (var type in asm.GetTypes().Where(t => t.IsClass && !t.IsAbstract).OrderBy(t => t.Name))
{
    if (aborted) break;
    if (filters != null && !filters.Any(f => type.Name.Contains(f, StringComparison.OrdinalIgnoreCase))) continue;

    var tests = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .Where(m => m.GetCustomAttributes().Any(a =>
               a.GetType().Name is "FactAttribute" or "TheoryAttribute"))
        .OrderBy(m => m.Name).ToList();
    if (tests.Count == 0) continue;

    foreach (var m in tests)
    {
        if (aborted) break;
        bool isTheory = m.GetCustomAttributes().Any(a => a.GetType().Name == "TheoryAttribute");

        // InlineData 展开
        var datas = new List<object[]>();
        foreach (var a in m.GetCustomAttributes())
        {
            if (a.GetType().Name != "InlineDataAttribute") continue;
            if (a.GetType().GetMethod("GetData")?.Invoke(a, new object[] { m }) is IEnumerable<object[]> rows)
                datas.AddRange(rows);
        }
        if (datas.Count == 0)
        {
            if (isTheory) { skipped++; continue; }   // MemberData/ClassData 等未支持的情形
            datas.Add(Array.Empty<object>());
        }

        foreach (var data in datas)
        {
            if (aborted) break;
            var argText = string.Join(", ", (object[])data);          // 坑②：先提到变量
            string label = $"{type.Name}.{m.Name}({argText})";
            object inst = null;
            try
            {
                inst = Activator.CreateInstance(type);
                m.Invoke(inst, (object[])data);
                pass++;
            }
            catch (Exception ex)
            {
                var real = ex is TargetInvocationException tie ? tie.InnerException : ex;
                fail++;
                var msg = real is Xunit.Sdk.XunitException xe
                    ? xe.Message
                    : real.GetType().Name + ": " + real.Message;
                failures.Add(label + "\n    " + msg.Replace("\r\n", "\n    "));
                if (failFast) aborted = true;
            }
            finally
            {
                (inst as IDisposable)?.Dispose();
            }
        }
    }
}

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine($"passed: {pass}   failed: {fail}   skipped(theory w/o InlineData): {skipped}");
if (fail > 0)
{
    Console.WriteLine("\n================ FAILURES ================");
    foreach (var f in failures) Console.WriteLine("  " + f);
    Environment.Exit(1);
}
```

跑法：

```bash
cd .tmp-test/tstrun
dotnet run                 # 全量
dotnet run FilterEngine    # 只跑类名含 FilterEngine 的
dotnet run "LogDocument,FilterEngine"   # 逗号分隔多个子串
TSTRUN_FAIL_FAST=1 dotnet run           # 首败即停（变异测试脚本用；日常勿开）
```

### 3.2 tstrun 三个必须知道的坑（改 runner 后必读）

1. **顶栏语句文件里不能写 `static int Main`** —— 报 CS7022，Main 被忽略，程序**静默什么都不跑**（假绿）。
2. **插值表达式里内嵌字符串字面量会被提前闭合**：`string.Join` 的结果要**先提到变量**再插值。
3. **只匹配 `FactAttribute` 会漏掉全部 Theory** —— 必须同时匹配 `TheoryAttribute` 并按 `[InlineData]` 展开，
   且每次改 runner 后用「用例总数 vs §0 基线」交叉验证没漏。

### 3.3 本地化相关的两个特殊坑

**① 源码扫描类测试必须先断言「扫到了东西」**——扫描器解析写错会返回 0 条，「没有漏翻」照样成立（假绿）。
`LocTableTests` 类扫描必须配硬断言（如 `Assert.True(scanned > 300, ...)`）；改扫描逻辑后用独立脚本交叉验证条数。
仓库路径用 csproj 的 `AssemblyMetadata("RepoRoot")` 编译期注入，不要靠 bin 目录往上猜。

**② `LocTableTests` 只扫 `Loc.*` 调用点，不扫所有字面量**——诊断日志与异常消息按约定保持中文不翻译。

### 3.4 CI 语言环境：本地全绿、推送就红 ⚠️

**机制**：界面语言由 `logcat-uicore/Services/Loc.cs` 的**静态构造期**按 `CultureInfo.CurrentUICulture`
探测；仓库根没有 `settings.json` 时完全由系统区域决定——本地 zh-CN、GitHub runner en-US。
于是**被测输出走 `Loc.T`/`Loc.F` 的用例，若把期望值硬编码成中文，本地全绿、CI 必红**，
且本地复现不出（本机就是中文）。

**三道防线（写用例时全部遵守）**：

1. **锁语言**（治本）：用 `LangScope.InZh` / `LangScope.InEn` **双语各「生成 + 断言」一遍**——
   生成必须在语言作用域内（消息是抛出那一刻算的）；用到语言 helper 的测试类必须打
   `[Collection(LangCollection.Name)]`（`Loc._lang` 是进程级静态，默认并行会互抢）。

   ```csharp
   LangScope.InZh(() => Assert.Contains("越界", ex.Message));
   LangScope.InEn(() => Assert.Contains("out-of-range", ex.Message));
   ```

2. **扫描器防线**（已入库）：`CiLocaleAssertionTests` 扫测试源码，拦「硬编码中文断言 +
   字面量恰好是本地化资源键 + 未锁语言」的高危组合；豁免清单在 `KnownLocaleSensitiveAssertions`，
   每条要写理由。
3. **en-US 兜底复现**：

   ```bash
   bash scripts/run-tests-en-us.sh
   ```

   脚本设 `LOGCAT_FORCE_UI_CULTURE=en-US`，由测试程序集 `TestCultureBootstrap`
   （`[ModuleInitializer]`）在**测试进程内**把区域钉成 en-US。

> ⚠️ **不要靠 `LANG` / `LC_ALL` / `DOTNET_CLI_UI_LANGUAGE`**：Windows 上这三个变量
> **都不改变** `CultureInfo.CurrentUICulture`，只在 Unix 生效。硬断言
> `CiLocaleAssertionTests.强制界面语言已生效` 会在初始化失效时立即红，不静默退回中文。

### 3.5 沙箱伪失败类：目录/文件删除被拦

在 AI 工具链沙箱里，子进程对**工作区内目录**的删除会被拦（报 `Access to the path ... is denied`，
路径呈 `\\?\D:\...` 形态；空目录也拦），且拦截**有间歇性**（同日同树可能上午全绿、晚间逐条撞上）。
规则矩阵与取证全文见 `openspec/notes/2026-12-12-SANDBOX-TEMP-DENY-PROBE.md`。当前已知伪失败类：

| 面 | 条数（沙箱内） | 用例 | 不可环境修复的原因 |
| -- | ---- | ---- | ---- |
| cs | 9~10 | `SourceAcquireStartupMaintainIT`、`LogDocumentProxiedTests.Close_*`、`SpoolCleanupTests`、`SpoolLivenessTests`、`FileProxyLoopbackTests` | 断言引擎或宿主删目录（进程内 dll / 引擎进程），该 syscall 形态区内区外都拦 |
| next | 9~10 | 导出清理 / 维护类、`WindowGeometrySettingsTests.ConcurrentSavesNeverLeaveHalfWrittenSettingsFile`（偶发，仅在 `finally` 删区内自建临时目录时被拦；默认 `%TEMP%` 单跑可过） | TMP 根必须区内（MSVC 链接器直写 TMP 根 + 存在直写 TMP 根级文件的用例，换区净负收益） |
| rust | 1–2 | `proxy_spawn_uses_derived_pipe_name`（稳定）、`descriptor_readable_after_failure`（偶发） | proxy 用例子进程 argv 记录直写 `%TEMP%` 根（TMP 区内可过）；后者为删除拦截间歇性；cargo 的 TMP 亦不可外迁（链接器约束） |

**判定口径**：沙箱结果按「失败用例是否属于上表已知类」判断，不看总数；普通终端与 CI 无沙箱，必然全绿。
**不要据沙箱现象改测试代码。**

> 附：沙箱也会拦 shell 的 `rm -rf`（一步删除中途截断）。清理 `.tmp-test-temp` 这类大目录的
> 两步配方：先 `find . -mindepth 1 -type f -delete` 删光文件，再
> `find . -mindepth 1 -depth -type d -empty -delete` 删空目录。

### 3.6 `dotnet test` 跑完不退出（trx 已写出）

**症状**：Next.Tests 全量跑完、摘要与 trx 已写出，但 `dotnet test` 长时间不退出；`cargo` 偶报
`failed to remove ... logcore-test-proxy.exe（os error 5）`。

**根因**：`FileProxyIntegrationTests` 派生的 `logcore-test-proxy.exe` 监听端设计上永不自行退出
（`test_proxy` 起监听后 `join` 阻塞），生命周期原依赖 testhost 的 job 清理；该清理在某些环境
（沙箱 / 非交互会话）不生效，代理即成为孤儿——锁住 exe，并让调用方收不到进程流收尾。

**已修（用例侧收尾）**：`StartProxyAsync` 返回 `ProxyHandle`，`Dispose` 时
`Kill(entireProcessTree: true)`，不再依赖 job 清理。跑完用 `Get-Process logcore-test-proxy`
确认应为 0。

**残留处理**：若用例在 Dispose 之前崩溃留下孤儿，手动 `Stop-Process` 清掉，并强杀
`dotnet` / `testhost` 残留。判「卡死」先看 trx 的 `<Counters>` total 与 executed 是否一致，
一致即结果有效，不必重跑。

### 3.7 沙箱降噪配方：`CI_CHECK_TEMP_ROOT`

沙箱对文件系统操作的拦截按「目标位置 × 操作类型 × 进程来源」三维变化（要点：删工作区内目录恒拦；
区外**预存目录**拦建文件、**测试进程自建目录**放行；MSVC 链接器必须直写 TMP 根）。
对 cs 面有效的降噪开关：

```bash
CI_CHECK_TEMP_ROOT="$TEMP/logcat-test-tmp" bash scripts/ci-check.sh
```

- 作用：为 cs 面透传 `LOGCAT_TEST_TEMP_ROOT=<base>\cs-<运行戳>`（路径故意不存在，由测试进程自建），
  `TempRoot` 切到工作区外，cs 面伪失败 **10 → 2**（余 2 条见 §3.5，不可修）；
- 只影响 cs 面。rust / next 的已知伪失败类不经环境修复（上表原因）；未置位时脚本行为与历史口径完全一致；
- 专用目录满了手动清（区外清理不受拦截）。

> 附：引擎 dll（`logcore/target/debug/logcore.dll`）是四面共用的产物。**消费者不直接读它**：
> 预检脚本先把 `cargo build` 的产物连同 `logcore-test-proxy.exe` 复制成本次运行的快照
> （`.tmp-test/ci-native/<运行戳>/`），cs / next / mcp 经环境变量读快照（`LOGCAT_LOGCORE_DLL` /
> `LOGCORE_DLL`），rust 面才独占 target 目录重链，因此四面可以并行。手动跑 `dotnet test`
> 不必设这两个变量（未置位时回落 `logcore/target/debug`，与历史口径一致）。
>
> 附：后台跑 ci-check **不要接管道**（如 `| tail`）——脚本经 `tee` 落日志，偶发的子进程泄漏
> 会继承管道写端导致 tee 不退出、管道消费方在脚本正常结束后仍挂住。后台跑用文件重定向，
> 进度看 `.tmp-test/ci-check/` 下的日志文件。

---

## 4. C# 覆盖率统计口径（为什么不是 100%）

覆盖率**只统计可单测的业务逻辑层**，规则集中定义在 `tests/logcat.Tests/coverlet.runsettings`，排除两类：

| 排除类别 | 成员 | 理由 |
| --- | --- | --- |
| **UI 层** | `Forms.*` / `Controls.*` / `frmMain` / `Program` / `DpiFix` / `DpiDiag` / `Loc` / `ApplicationConfiguration` | WinForms 依赖消息泵与 STA 线程，单测成本极高收益极低；DPI 与字体测量需真实窗口。交给 UI 自动化或人工验收。 |
| **系统 / 设备集成层** | `AdbManager` / `LogcatStream` / `ClipboardHelper` / `StartupLog` | 需要真实 adb+设备、设备流、Windows 剪贴板、固定写用户目录。 |

> `LocTable.*`（纯数据译文表）**刻意留在口径内**——无控件依赖，且是 i18n 的核心验证面。
> 判断标准是「**这条代码能不能在无窗体条件下被有意义地验证**」，不是「这个文件新不新」。
> `frmMain` 在排除范围内，但其中的纯函数已改为 `internal static` 并由测试直接覆盖——
> 能在无窗体条件下验证的就不该靠排除项蒙混。

报告里的 ~100% 指「**该测的都测到了**」。看覆盖率变化要**按类对比**，别只看总数字——
总数字持平完全可能掩盖某个类的塌方。当前未覆盖集中在「需要真实子进程/网络态失败」的
拉起与连接错误路径，构造代价与风险不匹配，不硬凑；具体清单以 `coverage-report.html` 实时为准。

覆盖率是「代码被执行过」的证明，**不等于**「断言咬得住」——本项目做过两轮变异测试审计，
累计发现 13 处「覆盖率统计覆盖、却一个用例都抓不到」的代码，详见 [`UT-AUDIT.md`](UT-AUDIT.md)。

---

## 5. 覆盖率工具踩坑清单

### 5.1 coverlet console 的 `--exclude` 不接受逗号分隔 ⚠️

把 runsettings 的逗号串塞进单个 `--exclude`，覆盖率从 ~98% 掉到 **23.85%** 且**无任何报错**：
console 命令行的 `--exclude` / `--exclude-byfile` 每个参数只吃**一个**表达式，逗号串被当成
单个无效表达式、全部静默失效。**正解**：拆开写（§2.2）。自查：出报告后先确认分母，
`lines-valid` 应 ~1700 量级；若是几千说明排除没生效。

### 5.2 cobertura XML 里同一行号会输出两次（行数与分支数都会翻倍）

按类直接累加行数/分支数都会翻倍（百分比恰好不变，极具迷惑性）。`coverage-report.py`
已按行号去重，**直接用它的输出**；自己解析 xml 时务必按行号去重（`line_hits[num] = max(...)`）。

### 5.3 coverlet 必须 ≥ 10.1.0

6.0.4 在 .NET 10 上覆盖率**全 0**（测试全过但覆盖率 0%）。当前 csproj 引用 10.1.0。

### 5.4 跑 `scripts/mutation-test.py` 前先确认工作区干净 ⚠️

脚本按「内存保存变异前内容 → 跑完原地写回」恢复文件（不用 `git checkout`），但仍要求
工作区干净：并发编辑会污染编译与判定。细节见 [`UT-AUDIT.md`](UT-AUDIT.md)。

---

## 6. Rust core（`logcore`）

测试分两层，**口径与 §0 的 C# 数字互不相加**：

| 层 | 入口 | 说明 |
| --- | --- | --- |
| UT | `cargo test --workspace -- --test-threads=1` | crate 内 `#[cfg(test)]` 模块：路由九格、嗅探边界、sidecar 键与命中/降级、缓存维护、描述符、事件不变量、推入/排空/关闭、状态矩阵、FFI 导出 |
| IT | `dotnet test` 中的 `SourceAcquire*IT`（归 cs 面） | xUnit 经 C ABI 打真实 core：本地直读、sidecar、FakeProxy / `logcore-test-proxy.exe` spool、失败路径、取消、多源、启动维护、吞吐 |

- **必须串行**（`--test-threads=1`）：代理实例注册表与 `shutdown` 是进程全局状态，
  默认并行会出现互踩的伪失败。报告时写明「串行口径 N 条」。
- **当前基线**：core **1211** + cabi **78** = **1289 过 / 2 ignored**（2026-12-26 实测；
  ignored 用例为双进程活性验证与真实样本探针，`--ignored` 单跑）。
- **前置**：C# IT 要求先 `cargo build`（产出 `logcore/target/debug/logcore.dll` 与
  `logcore-test-proxy.exe`，探测顺序见 [`BUILDING.md`](BUILDING.md)）。缺 dll 时 IT 以
  `LogcoreUnavailableException` 明确失败，不静默跳过。
- **覆盖率**（独立口径）：`cargo llvm-cov -- --test-threads=1`（需 `cargo install cargo-llvm-cov`
  + `rustup component add llvm-tools-preview`）。插桩构建把测试代理建在 cargo 的 target 目录，
  `test_proxy_exe()` 找不到时按 `cargo metadata` 的 `target_directory` 回退。
  剔除 0% 的测试代理入口与 CLI 入口后，库本体行覆盖 **94.66%**；库内最低是 `winserver.rs`
  （监听线程的异常分支多由代理子进程侧触发，进程内测不到）。

---

## 7. MCP 服务端（Node，`mcp/`）

独立 Node 进程，用例数与覆盖率**不并入** C# / Rust 合计口径：

| 入口 | 说明 |
| --- | --- |
| `npm --prefix mcp ci` | 按锁文件安装依赖（Node ≥ 22.6） |
| `npm --prefix mcp run build` | TypeScript 编译，产出在 `mcp/dist/`（已忽略，不入库） |
| `npm --prefix mcp test` | 编译后跑 `node --test "dist/test/*.test.js"`（Node 内置测试运行器） |
| `npm --prefix mcp run test:coverage` | 同上并输出 Node 内置覆盖率 |
| `npm --prefix mcp run harness` | 手工验收台：网页把 stdio 服务端桥成 HTTP（需先 build） |

- **当前基线**（引擎 e2e 启用，`LOGCAT_LOGCORE_DLL` 指 debug dll）：全量 **559/559 零跳过**（2026-12-26 实测）；
  发现链回退 run（清空变量走 devtree，CI 同款步骤）**1/1**——探针断言命中 devtree 后，
  只跑一条真实数据访问用例（`--test-name-pattern` 定点），其余业务断言由主 run 覆盖。
- **并发与握手超时**：全量并跑用例较多时，单个服务端 5 秒握手超时会被机器负载挤红
  （表现为 `Timed out waiting for response id=1`，属运行器排队而非用例失败）；机时紧张可用
  `node --test --test-concurrency=6 "dist/test/*.test.js"` 复跑确认。
- **引擎 e2e 门控**：端到端用例需要真实 dll，找不到时跳过并计数——CI 与 ci-check.sh
  先构建引擎再注入环境变量；无 dll 口径下 abi-info 套件级与 dll 门控用例按既有规则跳过
  （条数随用例增长，不在此固定）。
- **慢用例独立文件**：`log-access-slow.test.ts` 承载两条墙钟用例（大样本打开取消 / 进度通知）
  与 200 万行夹具；node --test 的并行在文件级、文件内恒串行，拆分后它们与 export e2e 重叠。
  回退 run 只定点一条用例，天然不含这两条（避免回退验证重复支付墙钟用例）。
- **沙箱内并发收紧**：默认并发会同时拉起多个服务端子进程并各自装载引擎，在 AI 工具链沙箱里
  表现为大量 `Timed out waiting for response id=1` 的 initialize 超时（单文件单跑全过）。
  判定按此口径：沙箱内改用 `node --test --test-concurrency=2 "dist/test/*.test.js"`，
  普通终端与 CI 用默认并发。
- **端到端形态**：子进程拉起服务端，观测真实 stdout / stderr / 退出码，不做进程内替换；
  标准输出逐行断言为合法协议消息。Windows 上父进程无法给子进程投递可被 JS 处理的信号，
  信号类终态只测收尾逻辑 + stdin 断开退出，不留永久跳过项。

**Node 版本口径**：`--test` 参数用 glob（`dist/test/*.test.js`）而非目录——Node 22 不接受目录参数，
glob 支持自 22.6.0 起，故 `engines` 要求 `>=22.6.0`。CI 的 mcp 作业用矩阵跑
**Node 26（当前 Active LTS）+ Node 22（最老维护版，支持下限）**，防「本地全绿、推送就红」的版本漂移。

---

## 8. 新 UI 宿主（`logcat-next/`）

独立测试工程 `Next.Tests`，数字与 §0 cs 面互不相加：

| 入口 | 说明 |
| --- | --- |
| `dotnet test logcat-next/Next.Tests/Next.Tests.csproj` | 互操作绑定（页布局解码/查询句柄/标记/导出作业/能力自省）、真实 core 端到端、视口与选择集、命中视图供给、过滤状态与高级条件、采集控制器与跟随、装载进度与状态栏、文件代理、存储根、最近文件、双语目录键与占位符、语义 token、输入法护栏、源码接线守卫 |

- **当前基线**：**1125**（2026-12-22，dir-timeline change 增 26 条：目录扫描互操作、时间轴弹窗寿命、列表面板、双语断言、工作区存储 / 切换器 / 跨会话恢复、跳转到时间）。
- **前置**：同样要求先 `cargo build`（装载层按旧查看器同一探测顺序回退到
  `logcore/target/debug/logcore.dll`，另支持 `LOGCORE_DLL` 与应用目录显式定位）。
- 双语目录以 JSON 文件随输出复制（`Strings\`），不用 EmbeddedResource——Avalonia
  构建任务会把 EmbeddedResource 吸进 `!AvaloniaResources`，清单不可见。
- 与旧 viewer 完全并存（`logcat.slnx` 全量互不引用）。

---

## 9. 一句话速查

- 发版 / push 前一次过 CI → §10，`bash scripts/ci-check.sh`。
- 跑 C# 测试 → §1 路径 A；出覆盖率 → §2。
- 沙箱里测试跑完不退出 → §3.6，先查 trx 是否已写出再决定重跑。
- 沙箱里一片红 → §3.5 已知伪失败类 + §3.7 降噪配方，按失败集判定。
- 本地绿推送红 → §3.4，双语断言 + en-US 复跑。
- Rust / MCP / Next 专项 → §6 / §7 / §8。
- 数字看着不对 → §5 先查分母；数字好看但心里没底 → [`UT-AUDIT.md`](UT-AUDIT.md) 变异测试。

---

## 10. 一键 CI 预检（发版 / push 前）

`scripts/ci-check.sh` 把 GitHub CI 的四个作业面在本地一次跑齐，环境变量按 CI 口径自动设好：

| 面 | 对应 CI 作业 | 实际执行 |
| -- | ------------ | -------- |
| rust | `rust` 作业 | `cargo build` + `cargo test --workspace -- --test-threads=1`（串行；2 条 `#[ignore]` 不跑，同 CI） |
| cs | `test` 作业前半 | `dotnet build/test tests/logcat.Tests`（Release + `LOGCAT_FORCE_UI_CULTURE=en-US`） |
| next | `test` 作业后半 | `dotnet build/test logcat-next/Next.Tests`（Release） |
| mcp | `mcp` 作业 | `npm ci`（缺 node_modules 时）+ `npm run build` + 主 run `node --test`（引擎 e2e 启用）+ 发现链回退验证（清空变量走 devtree：探针 + 定点一条真实读取，CI 同款步骤） |

```bash
bash scripts/ci-check.sh              # 全量（默认：四面同时跑）
bash scripts/ci-check.sh --serial     # 面间串行（rust→cs→next→mcp），逐面看日志用
bash scripts/ci-check.sh rust mcp     # 只跑指定面（可多个）
bash scripts/ci-check.sh --fail-fast  # 任一面失败即停（默认跑完全部再汇总；仅串行模式生效）
bash scripts/ci-check.sh mcp --fresh  # mcp 面强制 npm ci
CI_CHECK_TIMEOUT=900 bash scripts/ci-check.sh   # 单面超时秒数（默认 1800，0 = 不超时）
MCP_TEST_CONCURRENCY=4 bash scripts/ci-check.sh # mcp 面文件级并发（默认 8）
CI_CHECK_TEMP_ROOT="$TEMP/logcat-test-tmp" bash scripts/ci-check.sh   # AI 沙箱降噪（§3.7）
```

脚本行为：

- **步骤 0 串行三件事**：`cargo build`（debug）→ 原生库快照（把 `logcore.dll` 与
  `logcore-test-proxy.exe` 复制到 `.tmp-test/ci-native/<运行戳>/`）→ mcp 的 `npm ci` /
  `npm run build` 与**发现链回退验证**。回退验证必须抢在 rust 面重链之前：它就是要经
  开发树解析到 `logcore/target/debug` 的真实 dll 并读一次（实测约 1s）；
- **四面同时跑**：cs / next / mcp 经环境变量读快照（`LOGCAT_LOGCORE_DLL` / `LOGCORE_DLL`），
  rust 面独占 `logcore/target/debug` 自由重链。原因是 `cargo test` 会把 dev profile 的 dll
  重链成 test profile 版本（`test-support` 特性经 dev-dependencies 打开，两份不是同一份
  文件），任何读原件的面都会撞 `LNK1104` —— 消费者改读快照即可彻底避开；
- **防重入**：`.tmp-test/ci-check.lock`（`mkdir` 原子锁 + PID 存活校验）。已有运行在跑时
  拒绝启动并打印存活 PID；陈旧锁（PID 已消失）自动清理，异常退出由 `trap` 收尾；
- **单面超时**：`CI_CHECK_TIMEOUT`（默认 1800s）。超时记 `TIMEOUT`、打印该面日志尾部、
  退出码 1；超时只终止该面的直接进程，孙进程（`testhost` / `node`）可能残留，脚本会打印清理提示；
- **mcp 文件级并发上限**：`MCP_TEST_CONCURRENCY`（默认 8）。不限并发时近核数个 node 进程会与
  rust 面的落盘用例抢 I/O，实测把 rust 面从 59s 拖到 82s、整轮从 82s 涨到 105s；限到 8 后
  mcp 面自身仍由最慢文件决定（约 73s），整轮回到最慢面 + 准备段；
- **环境自动设好**：`LOGCAT_FORCE_UI_CULTURE=en-US`、`TMP/TEMP` 指向仓库内
  `.tmp-test-temp`（普通终端无害，沙箱必要）、`LOGCAT_LOGCORE_DLL` / `LOGCORE_DLL` 指向快照；
- **跑完汇总再退出**：任一面失败不中断其余面（除非串行 + `--fail-fast`），末尾打印各面
  PASS/FAIL、耗时与总墙钟；有失败即退出码 1，并提示 AGENTS.md §一.7 的 push 门禁；
- **完整输出落盘**：`.tmp-test/ci-check/ci-check-<运行戳>.log`（并行模式下各面还有
  独立的 `<运行戳>.<面>.log`，主日志只有准备段、心跳与汇总，失败面自动打印日志末尾 40 行）；
- **结构化结果 JSON**：跑完写 `.tmp-test/ci-check/latest-result.json`（固定路径，另存带运行戳
  副本 `ci-check-<运行戳>.result.json`），内容为各面 `status`（PASS / FAIL / TIMEOUT / NOT_RUN）、
  `duration_s`、独立日志路径、总墙钟与退出码——agent / 外部工具直接读它取结果，不必解析文本；
  提前退出（缺命令 / cargo build 失败）同样落 JSON（未跑面记 NOT_RUN），锁被拒时不写
  （避免覆盖并发运行的最新结果）；`latest.log` 为主日志的固定路径副本；
- **默认并行**：面关心跳每 20s 报一次进度，墙钟 ≈ 准备段（约 6s）+ 四面中的最慢者
  （本机 mcp 面约 73s，由单文件的两条 25s 级大样本用例钉住）。

与 CI 的唯一差异：CI 的 mcp 用 Node 26/22 双版本矩阵，本地只跑当前 Node 版本
（`--fresh` 可复核锁文件安装）；本地 mcp 主 run 额外带 `--test-concurrency`（CI 用 `npm test`，
不设该参数——限并发只为压本地四面并发的 I/O 争用，不影响用例本身）。

**实跑记录**（2026-12-12，本机；沙箱口径，`CI_CHECK_TEMP_ROOT` 置位）：

- 默认全量 **四面全 PASS**：准备段约 6s，随后 rust 59s / cs 61s / next 31s / mcp 73s 同时跑，
  **总墙钟 82s**（改造前 2 分 24 秒 = rust 64s 独占 + 其余三面并发；再之前串行约 4 分 50 秒）；
- `--serial` 全量四面全 PASS（rust 53s / cs 46s / next 20s / mcp 60s，总墙钟 189s），逐面日志用；
- 不限 mcp 并发时对照：rust 95~96s、cs 58~66s、mcp 59~74s，总墙钟 **105~107s**
  （I/O 争用把 rust 面拖慢，故默认加并发上限）；
- `rust cs` 两面（不含 mcp）：rust 59s / cs 46s，总墙钟 62s——说明 mcp 的大样本夹具是主要争用源；
- mcp 面单独跑：主 run **340/340 零跳过**、回退验证 **1/1**（探针命中 devtree + 定点用例）；
- 稳定性探针：并发起第二份运行被锁拒绝（退出码 2）；陈旧锁（PID 已消失）自动清理后正常跑；
  `CI_CHECK_TIMEOUT=1` 时该面记 `TIMEOUT` 且退出码 1；环境变量注入经负向探针确认
  （把 `LOGCAT_LOGCORE_DLL` / `LOGCORE_DLL` 指向不存在的路径，C# IT 与 Next e2e 分别报「缺少 …」）；
- 夹具缩容实测（沿上轮）：`open progress cancel` 27.5s、`open cancel e2e` 24.8s、
  `export` 取消用例 33.6s。

> **push 门禁（AGENTS §一.7）**：脚本在本机**普通终端**跑才是 CI 真口径；沙箱结果不作为
> push 依据。全绿才可 push；只跑部分面不算验证。
>
> 已知坑：报「failed to remove ... logcore-test-proxy.exe / os error 5」是上一轮残留的
> proxy 进程锁 exe，`tasklist | findstr logcore-test-proxy` 找到后 taskkill 再重跑；
> 后台跑不要接管道（§3.7 附注）。
