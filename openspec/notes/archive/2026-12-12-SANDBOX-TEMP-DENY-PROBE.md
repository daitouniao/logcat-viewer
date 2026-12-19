# 沙箱临时目录拦截探针取证（2026-12-12）

> 背景：AI 工具链沙箱对本仓库测试有两类历史记录（2026-12-03 挂账）：① 工作区内 exe
> 向工作区外写文件被拦；② 子进程删除工作区目录树内目录被拦。Rust 侧
> `descriptor_readable_after_failure` 的间歇失败（删除文件报 os error 5）此前疑为
> 「引擎渐进装载与测试删除动作的竞态」，本笔记用探针定性并给出今天的完整策略矩阵。

## 结论（先说死）

1. **`descriptor_readable_after_failure` 是沙箱问题，不是引擎竞态，也不是测试 bug。**
   测试不用修，引擎不用修。
2. 沙箱拦截的**触发面**（2026-12-12 本会话实测）：
   - 删工作区内**目录** → 拦（对直接派生进程也拦，确定性复现）；
   - 删工作区内**文件** → 仅拦 **cargo 派生的子进程**（`cargo test` 链路 10/10 失败），
     直接运行测试 exe 或独立探针进程则放行；
   - 写/读工作区外 → 放行（与 2026-12-03 记录的「写区外被拦」相反，策略随会话漂移）；
   - **工作区外**写/读/删文件/建删目录 → 全部放行（2×2 矩阵 + rust 测试 10/10 绿）。
3. 拦截存在**会话级间歇性**：同日同树，上午全绿、晚间连挂（已有三次独立印证）。
   判定口径维持：沙箱结果按「失败用例是否属于已知伪失败类」判断，不看总数。

## 证据链

### E1. 测试代码顺序证伪竞态

`crates/cabi/src/lib.rs:1465` `descriptor_readable_after_failure` 的顺序是
`text_file`（写夹具）→ `plan(&req)`（引擎 plan）→ `remove_file(&file)`（L1470）→
`logcore_commit`。删除发生在 commit **之前**，引擎渐进装载根本未启动；plan 阶段只同步读
文件，且 Rust std 的 `File::open` 固定携带 `FILE_SHARE_DELETE`，也不存在 mmap（全库无
`memmap`/`Mmap` 引用）。引擎锁文件的假设无立足点。

### E2. 唯一变量是 TMP 指向（cargo 链路）

| TMP/TEMP | 结果 |
| --- | --- |
| `.tmp-test-temp`（工作区内，ci-check 配方） | **0/10 通过**（错误钉在 L1470 `remove_file`，os error 5 PermissionDenied） |
| 系统临时目录（工作区外） | **10/10 通过** |

### E3. 绕过 cargo 父进程后拦截消失

直接运行测试 exe（`logcore-*.exe descriptor_readable_after_failure`，TMP 指工作区内）
→ 通过。说明「删区内文件」的拦截只作用于沙箱代理链派生的 cargo 子进程。

### E4. C# 探针 2×2 矩阵（工作区内 exe）

| 操作 | 工作区外 | 工作区内 |
| --- | --- | --- |
| 写文件 | OK | OK |
| 删文件 | OK | OK（含「写后读再删」复刻） |
| 建目录 | OK | OK |
| 删目录 | OK | **FAIL**（`Access denied`，含空目录；报错路径形态
  `\\?\D:\...` 与 C#/Next 伪失败逐字一致） |

### E5. 伪失败名单与拦截面吻合

- C# 10 条（2026-12-12 并行 run）：全部源目录为
  `tests\logcat.Tests\tmp\...`（`TempRoot` 硬编码回溯仓库根，无视 TMP）；
- Next 9 条：全部为 `.tmp-test-temp\next-export-tests\<guid>`（`Path.GetTempPath()`
  派生，跟随 TMP）；
- 两者错误栈同为 `RemoveDirectoryInternal` → 「删工作区内目录」拦截面。

## 对修复方向的指导（探测阶段的边界内事实）

- **Rust 面**：零代码改动——`temp_dir` 走 `std::env::temp_dir()`，TMP/TEMP 指区外即修
  （E2 已实证）。
- **Next 面**：零代码改动——测试全部经 `Path.GetTempPath()`。
- **C# 面**：唯一硬编码点是 `TempRoot`（`tests/logcat.Tests/TestHelpers.cs`，有意回溯
  仓库根以绕旧的 dotnet 运行器沙箱，注释在位）；加环境变量覆盖（有 env 用 env、无 env
  走现逻辑）即可。此前怀疑的 `SpoolPaths.DefaultRoot`（`AppContext.BaseDirectory\temp
  \logcat-proxy`）**不在任何失败测试的路径上**（失败测试均显式传 `TempRoot` 派生根），
  产品代码不需要动。
- **脚本面**：`ci-check.sh` 现把 TMP/TEMP 指向工作区内（绕 2026-12-03 的写区外拦截），
  该前提今天已不成立（E4 区外写放行）；脚本需要一个可选开关把临时根整体切到区外，
  默认行为不变。

## 风险声明

沙箱策略随会话/时段漂移（写区外的拦截今天就未激活）。env 化方案在任何策略下都不劣于
现状：区外操作在两次已知策略版本下都全绿，区内操作在任何版本下都有至少一类拦截。

## 补充 E6（2026-12-12 晚，实施期发现）：区外放行区仅限系统临时目录

`test-temp-root-env` 实施时把专用临时根定在 `D:/logcat-test-tmp`（D 盘新建目录），
C# 全量 296 条失败——失败形态从「删被拒」变成**写被拒**
（`File.WriteAllBytes` → `UnauthorizedAccessException`）。探针复核：

| 目标位置 | 写文件 |
| --- | --- |
| `D:/logcat-test-tmp`（D 盘新建目录） | **FAIL**（UnauthorizedAccessException） |
| `%TEMP%\logcat-test-tmp`（系统临时目录子目录） | OK（写/读/删文件/建删目录全通） |

结论修正：2026-12-03 的「工作区 exe 向工作区外写被拦」与今日「区外全绿」都应精确为
**按目标位置区分——系统临时目录（`%TEMP%`）下始终放行，工作区外的其他新建位置
（如 D 盘根下新目录）会被拦**。专用临时根必须在 `%TEMP%` 下取。修复配方与 change
产物已按此修正。

## 补充 E7（2026-12-12 晚，实施期）：拦截规则最终矩阵与修复边界

把 E6 与后续实验合并，得到链子进程（cargo/dotnet testhost 派生）的完整规则：

| 操作 | 工作区内 | 区外·预存目录 | 区外·测试进程自建目录 |
| --- | --- | --- | --- |
| 建子目录 | OK | OK | OK |
| 建/写文件 | OK | **拒** | OK |
| 删文件 | OK（直接进程）/ 拒（cargo 链，间歇） | OK | OK |
| 删目录 | **拒** | **拒** | **拒**（引擎 syscall 形态；C# `Directory.Delete` 区外放行） |
| MSVC link.exe 直写 TMP 根 | OK | **拒**（LNK1104） | — |

由此锁定的修复边界：
1. **cargo build/test 的 TMP 必须留在工作区内**（链接器约束），Rust 偶发删除失败不可
   经环境变量修复；
2. **Next 面不可换区**：有直接写 TMP 根级文件的用例（区外预存目录拦建文件），换区是
   净负收益，9 条维持伪失败类判定；
3. **C# 面修复 8/10**：`TempRoot` 切区外自建目录后，`SourceAcquireStartupMaintainIT`
   2 条仍失败——它们断言**引擎（进程内 dll）删目录**，该 syscall 形态区内区外都拦
   （与同一进程内 C# `Directory.Delete` 区外放行形成对照），只能依赖无沙箱环境；
4. 实施期教训：cargo 与 dotnet test **不得并行**——rust 重链期间 dll 是半成品，cs IT
   报「不是有效的 x64 DLL」（57 条假失败），引擎 dll 是四面共用的串行资源。
