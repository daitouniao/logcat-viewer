# MCP 崩溃面与统计聚合面：探针实测

- 状态：**已归档**（探索与取证产物；对应 change `mcp-crash-stats` 已于 2026-12-06 归档，实施路径最终改为绑定引擎分析原语，宿主侧扫描方案未采用）
- 日期：2026-12-03
- 关联：change `mcp-crash-stats`（已归档，2026-12-06）；探索稿 `openspec/notes/archive/2026-11-28-MCP-FUNCTIONALITY.md`（`summarize` / `crashes` 两工具的原始规划）
- 验收结论：不适用（本文只做探索取证，不实施）

> 本文记录的是**实测事实**（探针脚本见 `.tmp-test/mcp-agg-probe.mjs` 与 `.tmp-test/mcp-agg-probe2.mjs`），不是推测。探针只用现有 C ABI 原语，不修改任何代码或 Rust 侧。

## 1 探索起因

MCP 服务端当前 7 个工具（`info` / `list` / `search` / `rows` / `context` / `export` / `marks`）全是「取原文」形态。缺口有二：

1. 崩溃信息不可发现——引擎随页下发崩溃类别 / 异常类型 / 包名，MCP 侧已透传，但类别是裸数字、字段不在正式模式、工具描述一字未提，AI 客户端无从消费。
2. 统计面缺失——「87 次崩溃里 80 次来自同一个包」「哪个 tag 刷屏最多」这类问题无法回答。2026-11-28 探索稿已规划 `summarize` / `crashes`，至今未落地。

## 2 探针环境

| 项 | 值 |
| --- | --- |
| dll | `logcore/target/debug/logcore.dll` |
| 样本 | `testdata/m_test.log`（38MB，646845 行） |
| 样本 2 | `testdata/crash_badges_test.log`（6675 字节，含崩溃徽标） |
| 宿主 | `mcp/dist`（`npm run build` 产物），Node 直接调用 `LogcoreBinding` |
| 装载 | `plan` → `commit` → 轮询 `row_count`，实测装载 619ms–6829ms（首次含索引构建） |

## 3 实测结论

### 3.1 引擎 `filter` 无 crash 列（探针 C）

`open_query` 携带 `{"crash":[1]}` → 被拒：`engine code 6 InvalidArg`。

`crates/core/src/filter.rs` 支持的列键实测为 `levels` / `minutes` / `pids` / `tids` / `tags` / `msg` / `markedOnly`——无 crash。

**推论**：崩溃条件无法下推引擎，「只筛崩溃行」只能扫描后过滤。

### 3.2 引擎无聚合原语

`crates/core/src/` 全库检索无 `histogram` / `distribution` / `aggregate`；`crates/cabi/src/lib.rs` 的 40 个导出函数无统计入口。列式索引 `crates/core/src/segment.rs` 中 `lvls` / `pids` / `tids` / `minutes` / `tag_ids` 数据齐备，但无对外出口。

### 3.3 宿主侧扫描可完成聚合（探针 A）

全量取页扫描 + 宿主侧计数，646845 行耗时 **3.5–3.8 秒**：

```
级别分布: 3→238955, 2→128255, 0→72435, 5→68613, 4→61961, 1→43813, 6→21861, 7→10952
tag  top5: ViewRootImpl 12933, SurfaceFlinger 12878, CameraService 12799, OpenGLRenderer 12791, libc 12789
pid  top5: -1 78399, 29001 27345, 5231 27327, 7899 27254, 6620 27244
崩溃行数: 27（含 kind / exception / pkg）
```

**推论**：一次扫描同时产出崩溃清单与各维度分布，是当前条件下唯一既准确又划算的路径。

### 3.4 逐条件计数只解决级别维度（探针 B）

8 次 `query_row_count`（`{"levels":[1..7]}`）耗时 **754ms**，拿到 8 个级别计数。

但 **tag / pid 分布拿不到**：引擎无聚合原语，且 tag / pid 的取值集合事先未知，无法逐一枚举去计数。（注：`levels:[0]` 被引擎拒绝——`filter.rs` 明确 levels 不接受 0，探针首跑因此报错。）

### 3.5 msg 正则近似筛崩溃不准（探针 D / E）

正则 `FATAL EXCEPTION|signal \d+ \(SIG|ANR in |\*\*\* \*\*\*`：

| 项 | 值 |
| --- | --- |
| 正则命中 | 28 行，耗时 1476ms |
| 其中引擎判定为崩溃头 | 27 行 |
| **漏掉的真崩溃行** | **0** |
| **误命中** | **1**（`ANR in com.example.video/.ui.MainActivit…`，引擎不判为崩溃头） |

**推论**：正则只能作近似参考，不能作事实来源；权威判定在引擎随页下发的崩溃标记上。

### 3.6 descriptor 不含列字典

`get_descriptor` 顶层键：`appendMode` / `channel` / `columns` / `displayPath` / `docSize` / `encoding` / `format` / `identity` / `leaseId` / `leaseKind` / `loadMode` / `rowCount` / `sourcePath` / `timeSemantics`。

`columns` 仅为列 id + labelKey + width（`time` / `level` / `pid` / `tid` / `tag` / `message`），**无 tag 字典**——印证 §3.4 的「tag 取值集合只能靠扫描获得」。

## 4 由此得出的三条硬约束

「不改 core」这一决策的直接后果，已固化进 change 的 proposal 与 design：

1. **聚合是 O(文档总行数) 的全量扫描**。实测 646845 行 / 38MB 耗时 3.5s；`testdata/big_test.log` 为 1GB，线性外推约 **90–100 秒**。故聚合必须带进度通知与取消通道，并支持过滤条件收敛范围。
2. **每次聚合重新扫描，无跨调用缓存**。同一文档反复聚合即反复扫描。
3. **崩溃条件无法下推引擎**，只能扫描后过滤，代价与全量聚合同级。

> 上述三条是**约束而非缺陷清单**：core 若日后提供聚合原语，应优先替换宿主侧扫描，届时行为契约不变（契约写在 `mcp/analysis`，实现细节归 design.md）。

## 5 决策（已由用户拍板）

| 决策 | 取值 |
| --- | --- |
| 聚合实现位置 | **MCP 宿主侧扫描**，不改 core；core 落地聚合原语后另立 change 替换实现 |
| 工具面 | **新增 `crashes` + `summarize` 两个工具** |
| 崩溃类别表示 | **`crash` 改命名枚举 + 新增 `crashKind` 数字兼容字段** |

## 6 遗留的待办

- core 聚合原语落地后，另立 change 替换宿主侧扫描（行为契约不变）。
- `dlt-log-format` change 归档后，DLT 的列声明差异需复核本 change 的四维度（DLT 无 pid/tid）。
