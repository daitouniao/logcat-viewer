# Design

## Context

目录级时间覆盖扫描的引擎能力已存在并落地：`crates/cabi` 导出 `logcore_begin_dir_scan` / `logcore_poll_dir_scan_events` / `logcore_cancel_dir_scan` / `logcore_free_dir_scan`，行为契约见 `logcore/directory-scan`；界面宿主（`logcat-next`）已完整接入该能力（含入口能力守卫与事件解析）。MCP 侧现状是零绑定：`mcp/src/logcore/binding.ts` 未绑任何一个目录扫描符号，工具面也没有对应工具。

MCP 的调用模型与界面不同：界面可以轮询事件边扫边画，MCP 是**一次调用返回一个结果**。因此本设计的核心是把「渐进上报」压平成「限时扫描 + 部分结果」。

事实约束（以代码为准）：

- 引擎先做**纯路径递归枚举**（不读内容），把文件按**体积升序**排队，然后逐个分类并计算时间范围；`file` 事件在分类完成时到达，`range` 事件随后到达（容器 entry 逐个补，最后补容器聚合）。
- 事件类型为 `file` / `range` / `itemError` / 终态（`done` / `cancelled` / `error`）；终态恰为最后一条。
- 取消是异步置位；释放作业会等待扫描线程结束。
- 事件队列按批取走（空数组表示暂无事件），字符串出参由引擎分配、经 `logcore_free_string` 释放。
- MCP 的全部 FFI 调用都在引擎 worker 线程同步执行（最近失败记录是线程本地存储），主线程只认槽位号。

## Goals / Non-Goals

**Goals:**

- 用一次工具调用回答「这个目录覆盖什么时间、每个文件/容器 entry 对应什么时间」。
- 大目录或慢盘上不挂死调用方：超时即返回可用信息（已完成项 + 候选文件清单）。
- 与引擎既有契约零偏差：不改 Rust、不新增能力面假设，缺失能力时显式拒绝。

**Non-Goals:**

- 不做渐进通知、不做 jobId 双调用模型、不缓存扫描结果。
- 不做跨文件聚合搜索或目录索引。
- 不改 `mcp/log-access` 的过滤语义（跨列交集已是引擎行为，本 change 只把契约写明确、补描述示例与断言）。

## Decisions

### D1 工具名、入参与出参形状

工具名 `dirscan`；入参 `path`（必填，目录）与 `timeoutMs`（可选，缺省 15000，上限 120000）；出参为扁平对象：

```
{ root, scannedFiles, files: [...], range?, pending?: [{ path }],
  timedOut, cancelled?, truncated, elapsedMs }
```

`root` 原样回显调用方传入的 `path`（不解析、不规范化，不引入第二套路径形态）；文件项一律用相对路径，路径判断以入参串为准。

`files` 每项：`path`（相对根、`/` 分隔）、`size`、`category`（`text` / `dlt` / `gzip` / `tarGz` / `zip` / `sevenZ` / `unsupported`，与引擎 `FileClass::category` 逐串一致）、`listing`（容器形态 `directory` / `stream`，非容器省略）、`first` / `last`（源内原样时间串，不换算时区）、`timeAvailable`（布尔）、`entries`（容器 entry 清单，逐项含 `name` / `size` / `encrypted` / `supported` / `first` / `last`；流式列举的 entry 由 range 事件现场建档，size/encrypted/supported 缺省不下发）、`error`（项级错误码与描述）。顶层另设 `errors` 数组承载「路径不是已分类文件项」的项级错误（不可读子目录），不给目录项编造类别；文件项自身的错误（如容器损坏）随该项 `error` 下发。

理由：字段命名与既有工具（`rows` 的行记录、`list` 的元信息）保持 camelCase 一致；时间原样透出与 `timeRange` 过滤口径一致，避免「显示时间」与「过滤时间」两套语义。备选：把整体范围单独做成 `mode:"range"` 形态——否决，单次调用即可给出全部信息更有用。

### D2 绑定与线程分层

四个符号全部按**可选符号**绑定（与 `context` / `aggregate` / `export_with_options` 同模式），任一缺失即 `SupportsDirScan = false`，工具以 `TOOL_ENGINE_UNAVAILABLE` 拒绝并点明「目录扫描能力」；不做逐文件打开的降级。

FFI 仍只在引擎 worker 线程执行：worker 新增 op（`beginDirScan` / `pollDirScan` / `cancelDirScan` / `freeDirScan` / `dirScanCapability`），作业句柄进既有 slot 表，新增 kind `dirScan`（与 `source` / `query` / `export` 平级），主线程只见槽位号。

理由：`logcore_take_last_error` 是线程本地存储，跨线程调用会丢错误详情；既有 export 作业已用「slot + kind」模式，沿用即可，不发明新机制。备选：主线程直接调 koffi——否决。

### D3 超时、取消与部分结果

工具在宿主侧轮询事件（间隔 150 ms），维护 `path → 文件项` 映射：

- 收到 `file`：建档（路径、大小、类别、容器形态、entry 清单）。
- 收到 `range`：按 `entry` 是否有值写入文件项或 entry 项；`aggregate` 为真时写容器聚合范围。
- 收到 `itemError`：记为该项错误，继续。
- 收到终态：结束轮询。

到达 `timeoutMs` 或调用方取消时：**先 `cancel`，再继续轮询至多 1.5 s 等终态（`cancelled`）**，随后 `free`；按部分结果返回，置 `timedOut` / `cancelled`，不返回错误码。

候选路径补齐（D3.1–D3.5）：

**D3.1 为什么需要。** 引擎的事件时序是：先做一次纯路径递归枚举，把全部文件按体积升序排队，再逐个做分类与时间计算，**`file` 事件在分类完成时才发出**。因此超时较早时（例如目录里有几个几百 MB 的容器），调用方可能只拿到一两个文件项，无法选择「先看哪个」。

**D3.2 触发条件。** 仅在「超时或取消」且「引擎已枚举但尚未上报的文件非空」时执行；正常完成不执行，失败终结（根目录不可访问）也不执行。

**D3.3 算法。** 对根目录做一次只读递归 `readdir`（`withFileTypes`）：目录递归、常规文件收集、符号链接与连接点一律跳过；单条路径失败只跳过该项；结果按相对路径与已上报文件项去重，剩余项以 `{ path }` 形式进 `pending`，按路径排序。

**D3.4 成本（本机实测）。** 用同一算法探针在 1365 个文件的目录上取三次：88.8 / 93.4 / 99.4 ms；37 个文件的目录上 5.3 / 5.8 ms——即每文件约 60–70 µs 的纯元数据开销，与「读内容算时间范围」不在同一量级。SMB 上成本由目录往返主导，数百文件量级仍在百毫秒到秒级，远低于逐个文件装载扫描。

**D3.5 口径差异与规避。** 与引擎一致处：都不跟随符号链接、都不看扩展名做预筛。不一致处：不可读子目录引擎会发错误项、宿主枚举直接跳过；容器内的 entry 宿主枚举不展开。因此 `pending` 项**只给路径**，不给类别、不给时间，调用方据此选择文件后用文档打开能力取准确元信息——差异不会变成错误结论。

备选与否决理由：给引擎加「只列文件」模式——需改 Rust core，超出本 change 范围；不补候选清单——不满足「超时后仍可挑选文件」的诉求；让调用方自己用 `rgsearch` 列目录——该工具是内容搜索、不做目录列举，且默认跳过隐藏文件与忽略规则，列不全。

### D4 释放顺序与 worker 阻塞

取消后先等终态再 `free`：`free` 会等待扫描线程结束，若在扫描线程仍处于长耗时解压时调用，会把引擎 worker 线程整体卡住（其他工具全部排队）。等终态后 `free` 通常立即返回；若 1.5 s 内未见终态，仍执行 `free` 并写诊断日志，如实记录可能的短暂阻塞。

### D5 排序、上限与截断

`files` 按 `first` 升序（时间不可用者置末并按 `path` 排序），`pending` 按 `path` 排序；`files` 上限缺省 1000、`pending` 上限 500，超出置 `truncated`。

理由：排序在服务端做，结果可复现；引擎的产出顺序是「体积升序」，对调用方没有语义价值。

### D6 跨列联合过滤显式化（全部列，logcat 与 DLT）

只动契约、描述与测试，不动实现。

**事实依据（读 `crates/core/src/filter.rs` 得）：** 编译后的过滤器按固定顺序逐列判定（级别 → 标记 → 崩溃类别 → PID → TID → 分钟 → 标签 → DLT 头部各列 → 正文……），任一列不满足即短路返回 `false`——**这就是天然的「列间取交集」**，不需要额外组合语法。DLT 专有列用「有 DLT 元信息且该列有取值」做命中判定，因此非 DLT 行对这类正条件恒不命中、对 `exclude` 恒保留；反过来 logcat 行在 DLT 文档里不存在。`msg` 与 `levels` / `minutes` / `tags` 对两种源走同一套判定。

**可组合的列（描述里要写全）：**

- 两格式共用：`levels`、`minutes`、`tags`、`msg`、`timeRange`、`markedOnly`。
- logcat 侧：`pids`、`tids`、`crashKinds`。
- DLT 侧：`ecus`、`apids`、`ctids`、`types`、`subtypes`、`sessions`、`messageCounters`、`noars`。

**描述改造（`search` / `rows` / `summarize` / `export`）：**

- 把末段一句「columns intersect」扩成「示例 + 列清单 + 缺失语义」：给两个组合示例（logcat：`levels` + `tags` + `msg`；DLT：`ecus` + `apids` + `msg`），并明说「同一行必须同时满足全部列条件」。
- 保留并强化既有提醒：`msg` 只匹配消息体，tag 名要放 `tags`；DLT 行的标签列是 `APID/CTID` 复合串，按应用名筛选用 `apids`。
- 明说缺失语义：某行没有该列取值时，正条件不命中、`exclude` 保留；因此跨格式组合不报错、只是结果为空集。
- `export` 的过滤条件与 `search` 的 query 同形状同口径，一并补示例；但 `export` 空条件 = 全量导出（与 `search` 的空条件拒绝不同），措辞按其既有语义区分，不照抄。

**契约版本：** 项目先例是新工具上线即递增 `CONTRACT_VERSION`（close 工具 0.4.0 → 0.5.0，rgsearch 配置化 0.8.0 → 0.9.0）。`dirscan` 上线随同把 `0.10.0` 递增到 `0.11.0`，`info` 冒烟断言新版本号。

**断言矩阵（端到端，logcat 与 DLT 各一组文档）：**

| 组合 | 断言 |
| --- | --- |
| logcat：`levels` + `tags` + `msg` | 联合命中数 = 三个条件各自命中行集的交集大小，且联合命中行三项都满足 |
| DLT：`ecus` + `apids` + `msg` | 同上，且不因源为 DLT 被忽略 |
| 跨格式列组合（logcat 行 + `ecus` 正条件） | 返回 0 而不是错误 |
| 正条件 + `exclude`（标签正条件 + 正文排除） | 只计标签命中且正文不含该词的行 |
| 与 `timeRange` + `markedOnly` 组合 | 只计时间在区间内且已标记的命中行 |

备选：新增分组 OR（`(tag=A 且 msg=X) 或 (tag=B 且 msg=Y)`）——需改引擎过滤契约，超出本 change，否决。


### D7 描述面与部署同步

- 新工具标题与描述进 `tools/list`，出参模式覆盖成功与错误信封（沿 `mcp/server-shell` 契约）。
- `info` 不枚举工具（只回吐版本、协议能力、引擎运行时与缓存占用），无需改动；「工具数与列举一致」由 server.test.ts 的清单断言承载。
- README.md 与 README.zh-CN.md 的功能清单同步新增；`docs/TESTING.md` 用例数按实测更新。
- 描述断言测试同步：工具清单含 `dirscan`、关键句（超时部分结果、候选路径、容器 entry）在位。
- 部署按项目既有 MCP 部署约定：从 change 的独立 worktree 构建产物同步到部署位，先备份，再冒烟（工具清单 + 关键文案断言 + 目录扫描实测），冒烟通过方可归档。

## Risks / Trade-offs

- **SMB / 超大目录下超时是常态** → 已按「小文件优先」的引擎产出顺序给结果，配合候选清单与「缩小 `path` 重试」路径；文档中明确该用法。
- **候选清单与引擎判定口径可能不一致**（连接点、循环引用） → 候选只给路径、不给类别与时间；枚举不跟随符号链接。
- **超时路径多走一遍目录遍历**（引擎已经走过一次） → 只在超时/取消时执行、不读内容、实测每文件 60–70 µs；SMB 上按目录往返放大，仍远低于内容扫描；对正常完成无影响。
- **`free` 阻塞引擎 worker** → 先取消、等终态、再释放；超时未终态时写诊断日志，如实披露。
- **出参体积大**（大目录逐文件 + 容器 entry） → `files` / `pending` 双上限 + `truncated`；容器 entry 只在容器项内下发展开。
- **描述与行为漂移** → 描述断言测试与工具清单断言随实现同批更新；`docs/TESTING.md` 数字按实测同步。
- **超时期间调用方已取消，但终态尚未到达** → 仍按部分结果返回并置取消标记，不抛错；槽位在 `free` 后回收。

## Migration Plan

无数据迁移。上线顺序：绑定与守卫 → 工具实现 → 描述与断言 → worktree 构建 → 部署位备份与同步 → 冒烟（工具清单、关键文案、真实目录扫描）→ 合入目标分支 → 归档。回滚：恢复部署位 `dist.bak-<日期>` 备份并重启 MCP 宿主进程；代码侧回滚该分支合入即可，无持久化状态需要清理。
